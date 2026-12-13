using RagEval.Judges;
using RagEval.Models;
using RagEval.Prompts;

namespace RagEval.Metrics;

/// <summary>
/// A custom metric defined by plain-language criteria, such as "The answer is polite and never
/// promises a refund" or "The answer cites the clause number it relies on". The judge rates the
/// answer from 1 to 5 against the criteria; the score is normalised to 0.0-1.0 (1 → 0.0, 5 → 1.0).
/// Register with <see cref="RagEvaluatorBuilder.AddRubricMetric"/> or <see cref="RagEvaluatorBuilder.AddMetric"/>.
/// </summary>
public sealed class RubricMetricEvaluator : IMetricEvaluator
{
    private const string NotProvided = "(not provided)";

    private readonly string _criteria;
    private readonly bool _includeContexts;
    private readonly bool _includeGroundTruth;

    /// <summary>Creates a rubric metric.</summary>
    /// <param name="metricName">The metric's name, used as its key in results and thresholds.</param>
    /// <param name="criteria">What a good answer looks like, in plain language.</param>
    /// <param name="includeContexts">Whether the judge sees the retrieved context. Defaults to true.</param>
    /// <param name="includeGroundTruth">Whether the judge sees the ground truth, when one is supplied. Defaults to true.</param>
    public RubricMetricEvaluator(string metricName, string criteria, bool includeContexts = true, bool includeGroundTruth = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metricName);
        ArgumentException.ThrowIfNullOrWhiteSpace(criteria);

        MetricName = metricName;
        _criteria = criteria;
        _includeContexts = includeContexts;
        _includeGroundTruth = includeGroundTruth;
    }

    /// <inheritdoc />
    public string MetricName { get; }

    /// <inheritdoc />
    public async Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(judge);

        string contexts = _includeContexts && input.Contexts.Count > 0
            ? string.Join(MetricPrompts.ContextSeparator, input.Contexts)
            : NotProvided;
        string groundTruth = _includeGroundTruth && !string.IsNullOrWhiteSpace(input.GroundTruth)
            ? input.GroundTruth
            : NotProvided;

        string prompt = string.Format(MetricPrompts.RubricScoring, _criteria, input.Question, input.Answer, contexts, groundTruth);
        JudgeJsonResult<RubricResponse> response = await judge.CompleteJsonAsync<RubricResponse>(prompt, ct).ConfigureAwait(false);
        if (!response.Success)
        {
            return new MetricEvaluationOutcome(null, $"Failed to parse rubric score response: {response.Error}");
        }

        double rating = Math.Clamp(response.Value!.Score, 1.0, 5.0);
        double score = (rating - 1.0) / 4.0;
        return new MetricEvaluationOutcome(score, $"Rated {rating:0.#}/5: {response.Value.Reason}");
    }

    private sealed record RubricResponse(double Score, string? Reason);
}
