using RagEval.Export;
using RagEval.Models;

namespace RagEval.Comparison;

/// <summary>
/// Compares an evaluation run against a baseline run (typically the JSON export of the last
/// accepted run on your main branch), so CI can fail when quality drops relative to where it
/// was, rather than only when it crosses a fixed threshold.
/// </summary>
public static class RagEvalBaseline
{
    /// <summary>Loads a baseline from a JSON export file written by <see cref="JsonRagEvalExporter"/>.</summary>
    public static async Task<IReadOnlyList<RagEvaluationResult>> LoadAsync(string filePath, CancellationToken ct = default) =>
        (await RagEvalJsonExport.LoadAsync(filePath, ct).ConfigureAwait(false)).Results;

    /// <summary>
    /// Compares <paramref name="current"/> against <paramref name="baseline"/>. Metric averages are
    /// compared across the whole batch; individual results are matched by question text.
    /// </summary>
    public static RagEvalComparison Compare(
        IReadOnlyList<RagEvaluationResult> baseline,
        IReadOnlyList<RagEvaluationResult> current,
        RagEvalComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        options ??= new RagEvalComparisonOptions();

        RagEvaluationSummary baselineSummary = baseline.GetSummary();
        RagEvaluationSummary currentSummary = current.GetSummary();

        List<string> metricNames = baseline.MetricNamesInOrder()
            .Concat(current.MetricNamesInOrder())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        List<MetricComparison> metrics = metricNames
            .Select(name => new MetricComparison(
                name,
                baselineSummary.Average(name),
                currentSummary.Average(name),
                options.LowerIsBetterMetrics.Contains(name),
                options.MaxDropFor(name)))
            .ToList();

        Dictionary<string, RagEvaluationResult> baselineByQuestion = new(StringComparer.Ordinal);
        foreach (RagEvaluationResult result in baseline)
        {
            baselineByQuestion.TryAdd(result.Input.Question, result);
        }

        int matched = 0;
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<QuestionRegression> questionRegressions = [];
        foreach (RagEvaluationResult result in current)
        {
            if (!seen.Add(result.Input.Question) || !baselineByQuestion.TryGetValue(result.Input.Question, out RagEvaluationResult? before))
            {
                continue;
            }

            matched++;
            foreach (string metric in metricNames)
            {
                double? was = before.Score(metric);
                if (was is null)
                {
                    continue;
                }

                double? now = result.Score(metric);
                bool lowerIsBetter = options.LowerIsBetterMetrics.Contains(metric);
                bool worse = now is null || (lowerIsBetter
                    ? now - was > options.QuestionMaxDrop + RagEvalComparison.Epsilon
                    : was - now > options.QuestionMaxDrop + RagEvalComparison.Epsilon);

                if (worse && (now is not null || result.Scores.ContainsKey(metric)))
                {
                    questionRegressions.Add(new QuestionRegression(result.Input.Question, metric, was.Value, now));
                }
            }
        }

        return new RagEvalComparison(metrics, questionRegressions, matched, baseline.Count, current.Count, options);
    }

    /// <summary>Compares these results against the JSON export at <paramref name="baselinePath"/>.</summary>
    public static async Task<RagEvalComparison> CompareToBaselineAsync(
        this IReadOnlyList<RagEvaluationResult> current,
        string baselinePath,
        RagEvalComparisonOptions? options = null,
        CancellationToken ct = default)
    {
        IReadOnlyList<RagEvaluationResult> baseline = await LoadAsync(baselinePath, ct).ConfigureAwait(false);
        return Compare(baseline, current, options);
    }

    /// <summary>
    /// Fails (throws <see cref="Exceptions.RagEvalRegressionException"/>) when any metric's batch
    /// average dropped by more than <paramref name="maxDrop"/> compared with the baseline export at
    /// <paramref name="baselinePath"/>.
    /// </summary>
    /// <param name="current">The results of this run.</param>
    /// <param name="baselinePath">The JSON export of the baseline run.</param>
    /// <param name="maxDrop">The tolerated drop per metric. Defaults to 0.05.</param>
    /// <param name="ct">Token used to cancel loading the baseline.</param>
    public static async Task<RagEvalComparison> AssertNoRegressionAsync(
        this IReadOnlyList<RagEvaluationResult> current,
        string baselinePath,
        double maxDrop = 0.05,
        CancellationToken ct = default)
    {
        RagEvalComparison comparison = await current.CompareToBaselineAsync(
            baselinePath, new RagEvalComparisonOptions { MaxDrop = maxDrop }, ct).ConfigureAwait(false);
        return comparison.AssertNoRegression();
    }
}
