using System.Diagnostics;
using RagEval.Diagnostics;
using RagEval.Exceptions;
using RagEval.Judges;
using RagEval.Metrics;
using RagEval.Models;

namespace RagEval;

/// <summary>
/// Evaluates RAG pipeline output quality by scoring the configured metrics (by default
/// faithfulness, answer relevance, context precision and, when a ground truth is supplied,
/// context recall) using an LLM judge. Instances are created via <see cref="RagEvaluatorBuilder"/>
/// and are safe to share between threads.
/// </summary>
public sealed class RagEvaluator
{
    private const string NoThresholdsMessage =
        "No thresholds configured. Call WithThresholds() on the builder before using EvaluateAndAssertAsync.";

    private readonly ILlmJudge _judge;
    private readonly IReadOnlyList<IMetricEvaluator> _metricEvaluators;
    private readonly EvaluationThresholds? _thresholds;
    private readonly IReadOnlySet<string> _lowerIsBetter;

    /// <summary>The judge model name configured via <see cref="RagEvaluatorBuilder.WithJudgeModel"/>, if any.</summary>
    public string? JudgeModel { get; }

    /// <summary>The names of the metrics this evaluator scores, in evaluation order.</summary>
    public IReadOnlyList<string> Metrics { get; }

    /// <summary>The configured thresholds, or null when none were configured.</summary>
    public EvaluationThresholds? Thresholds => _thresholds;

    /// <summary>The configured metrics where lower is better (their thresholds are maximums).</summary>
    public IReadOnlySet<string> LowerIsBetterMetrics => _lowerIsBetter;

    /// <summary>
    /// The judge as configured on the builder, wrapped with retries, the concurrency limit and the
    /// cache. Useful for running other judge-based tools (such as test-set generation) with the same settings.
    /// </summary>
    public ILlmJudge Judge => _judge;

    internal RagEvaluator(
        ILlmJudge judge,
        IReadOnlyList<IMetricEvaluator> metricEvaluators,
        string? judgeModel,
        EvaluationThresholds? thresholds = null)
    {
        _judge = judge;
        _metricEvaluators = metricEvaluators;
        JudgeModel = judgeModel;
        _thresholds = thresholds;
        Metrics = metricEvaluators.Select(m => m.MetricName).ToList();
        _lowerIsBetter = metricEvaluators.Where(m => !m.HigherIsBetter).Select(m => m.MetricName).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Scores a single question/answer/context input across all configured metrics. A judge
    /// failure (after retries) does not throw: the affected metric gets a null score and an entry
    /// in <see cref="RagEvaluationResult.Errors"/>.
    /// </summary>
    public async Task<RagEvaluationResult> EvaluateAsync(RagEvaluationInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        using Activity? activity = RagEvalTelemetry.ActivitySource.StartActivity("rageval.evaluate");
        long started = Stopwatch.GetTimestamp();

        // Judge decorators attribute each call to this accumulator; the AsyncLocal change is
        // scoped to this method and the metric tasks it starts.
        var usage = new UsageAccumulator();
        UsageAccumulator.Current = usage;

        var result = new RagEvaluationResult { Input = input };

        var metricTasks = _metricEvaluators
            .Select(evaluator => EvaluateMetricAsync(evaluator, input, ct))
            .ToList();

        MetricRun[] runs = await Task.WhenAll(metricTasks).ConfigureAwait(false);

        foreach (MetricRun run in runs)
        {
            result.Scores[run.MetricName] = run.Outcome.Score;
            result.Reasoning[run.MetricName] = run.Outcome.Reasoning;
            if (run.Error is not null)
            {
                result.Errors[run.MetricName] = run.Error;
            }
        }

        result.Usage = usage.ToUsage(Stopwatch.GetElapsedTime(started));

        if (activity is not null)
        {
            activity.SetTag("rageval.judge_calls", result.Usage.JudgeCalls);
            activity.SetTag("rageval.errors", result.Errors.Count);
            if (result.Errors.Count > 0)
            {
                activity.SetStatus(ActivityStatusCode.Error, "One or more judge requests failed.");
            }
        }

        return result;
    }

    /// <summary>
    /// Scores a batch of inputs. Judge requests from every input share the limit set by
    /// <see cref="RagEvaluatorBuilder.WithMaxConcurrency"/>. Results are returned in input order.
    /// </summary>
    public async Task<IReadOnlyList<RagEvaluationResult>> EvaluateBatchAsync(IReadOnlyList<RagEvaluationInput> inputs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        RagEvaluationResult[] results = await Task.WhenAll(inputs.Select(input => EvaluateAsync(input, ct))).ConfigureAwait(false);
        return results;
    }

    /// <summary>
    /// Scores a single input and throws <see cref="EvaluationThresholdException"/> if any metric
    /// with a configured threshold fails it. Metrics without a configured threshold are not checked.
    /// </summary>
    /// <exception cref="InvalidOperationException">No thresholds were configured via <see cref="RagEvaluatorBuilder.WithThresholds(EvaluationThresholds)"/>.</exception>
    /// <exception cref="EvaluationThresholdException">One or more metric scores failed their configured threshold.</exception>
    public async Task<RagEvaluationResult> EvaluateAndAssertAsync(RagEvaluationInput input, CancellationToken ct = default)
    {
        if (_thresholds is null)
        {
            throw new InvalidOperationException(NoThresholdsMessage);
        }

        RagEvaluationResult result = await EvaluateAsync(input, ct).ConfigureAwait(false);

        Dictionary<string, (double Required, double Actual)> failures = CheckThresholds(result);
        if (failures.Count > 0)
        {
            throw new EvaluationThresholdException(result, _thresholds, failures, _lowerIsBetter);
        }

        return result;
    }

    /// <summary>
    /// Scores a batch of inputs and throws an <see cref="AggregateException"/> containing one
    /// <see cref="EvaluationThresholdException"/> for each result that failed a configured threshold.
    /// </summary>
    /// <exception cref="InvalidOperationException">No thresholds were configured via <see cref="RagEvaluatorBuilder.WithThresholds(EvaluationThresholds)"/>.</exception>
    /// <exception cref="AggregateException">One or more results failed their configured thresholds.</exception>
    public async Task<IReadOnlyList<RagEvaluationResult>> EvaluateBatchAndAssertAsync(IEnumerable<RagEvaluationInput> inputs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        if (_thresholds is null)
        {
            throw new InvalidOperationException(NoThresholdsMessage);
        }

        IReadOnlyList<RagEvaluationResult> results = await EvaluateBatchAsync(inputs.ToList(), ct).ConfigureAwait(false);

        List<EvaluationThresholdException> failures = [];
        foreach (RagEvaluationResult result in results)
        {
            Dictionary<string, (double Required, double Actual)> resultFailures = CheckThresholds(result);
            if (resultFailures.Count > 0)
            {
                failures.Add(new EvaluationThresholdException(result, _thresholds, resultFailures, _lowerIsBetter));
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(failures);
        }

        return results;
    }

    /// <summary>
    /// Checks <paramref name="result"/> against the configured thresholds without throwing. Returns
    /// the failed metrics with the threshold and the actual score (<see cref="double.NaN"/> when unscored);
    /// empty when everything passed or no thresholds are configured.
    /// </summary>
    public Dictionary<string, (double Required, double Actual)> CheckThresholds(RagEvaluationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        Dictionary<string, (double Required, double Actual)> failures = [];
        if (_thresholds is null)
        {
            return failures;
        }

        foreach ((string metricName, double required) in _thresholds.ToDictionary())
        {
            double? actual = result.Score(metricName);
            bool failed = actual is null || (_lowerIsBetter.Contains(metricName)
                ? actual.Value > required
                : actual.Value < required);

            if (failed)
            {
                failures[metricName] = (required, actual ?? double.NaN);
            }
        }

        return failures;
    }

    private async Task<MetricRun> EvaluateMetricAsync(IMetricEvaluator evaluator, RagEvaluationInput input, CancellationToken ct)
    {
        using Activity? activity = RagEvalTelemetry.ActivitySource.StartActivity("rageval.metric");
        activity?.SetTag("rageval.metric", evaluator.MetricName);

        try
        {
            MetricEvaluationOutcome outcome = await evaluator.EvaluateAsync(input, _judge, ct).ConfigureAwait(false);
            if (outcome.Score is double score)
            {
                RagEvalTelemetry.MetricScore.Record(score, new KeyValuePair<string, object?>("rageval.metric", evaluator.MetricName));
                activity?.SetTag("rageval.score", score);
            }

            return new MetricRun(evaluator.MetricName, outcome, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            string error = ex is RagEvalJudgeException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            activity?.SetStatus(ActivityStatusCode.Error, error);
            return new MetricRun(evaluator.MetricName, new MetricEvaluationOutcome(null, $"Judge request failed: {error}"), error);
        }
    }

    private sealed record MetricRun(string MetricName, MetricEvaluationOutcome Outcome, string? Error);
}
