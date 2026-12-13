using RagEval.Judges;
using RagEval.Models;
using RagEval.Prompts;

namespace RagEval.Metrics;

/// <summary>
/// Scores the fraction of named entities in <see cref="RagEvaluationInput.GroundTruth"/> (names,
/// dates, amounts, identifiers...) that appear in the retrieved context. Useful for fact-heavy
/// domains where retrieving the right specifics matters more than retrieving the right prose.
/// Opt-in via <see cref="RagEvaluatorBuilder.WithMetrics"/>; skipped (null) when there is no ground truth.
/// </summary>
public sealed class ContextEntityRecallEvaluator : IMetricEvaluator
{
    /// <inheritdoc />
    public string MetricName => MetricNames.ContextEntityRecall;

    /// <inheritdoc />
    public async Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(judge);

        if (string.IsNullOrWhiteSpace(input.GroundTruth))
        {
            return new MetricEvaluationOutcome(null, "GroundTruth was not provided; context entity recall was not evaluated.");
        }

        JudgeJsonResult<EntitiesResponse> extraction = await judge.CompleteJsonAsync<EntitiesResponse>(
            string.Format(MetricPrompts.EntityExtraction, input.GroundTruth), ct).ConfigureAwait(false);
        if (!extraction.Success)
        {
            return new MetricEvaluationOutcome(null, $"Failed to parse entity extraction response: {extraction.Error}");
        }

        List<string> entities = (extraction.Value!.Entities ?? [])
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (entities.Count == 0)
        {
            return new MetricEvaluationOutcome(null, "No entities were extracted from the ground truth.");
        }

        if (input.Contexts.Count == 0)
        {
            return new MetricEvaluationOutcome(0.0, $"No context was retrieved; none of the {entities.Count} ground-truth entities are covered.");
        }

        string context = string.Join(MetricPrompts.ContextSeparator, input.Contexts);
        JudgeJsonResult<CoverageResponse> coverage = await judge.CompleteJsonAsync<CoverageResponse>(
            string.Format(MetricPrompts.EntityCoverage, ClaimClassifier.ToJsonArray(entities), context), ct).ConfigureAwait(false);
        if (!coverage.Success)
        {
            return new MetricEvaluationOutcome(null, $"Failed to parse entity coverage response: {coverage.Error}");
        }

        List<CoverageItem> verdicts = coverage.Value!.Verdicts ?? [];
        if (verdicts.Count != entities.Count)
        {
            return new MetricEvaluationOutcome(null, $"The judge returned {verdicts.Count} verdict(s) for {entities.Count} entities.");
        }

        List<string> missing = entities.Where((_, i) => !verdicts[i].Present).ToList();
        double score = (double)(entities.Count - missing.Count) / entities.Count;
        string reasoning = missing.Count == 0
            ? $"All {entities.Count} ground-truth entities appear in the retrieved context."
            : $"{missing.Count} of {entities.Count} ground-truth entities are missing from the context: {string.Join(", ", missing.Select(m => $"\"{m}\""))}";

        return new MetricEvaluationOutcome(score, reasoning);
    }

    private sealed record EntitiesResponse(List<string>? Entities);

    private sealed record CoverageResponse(List<CoverageItem>? Verdicts);

    private sealed record CoverageItem(string? Entity, bool Present);
}
