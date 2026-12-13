using RagEval.Judges;
using RagEval.Models;
using RagEval.Prompts;

namespace RagEval.Metrics;

/// <summary>
/// Scores the fraction of ground-truth claims that are covered by the retrieved contexts,
/// catching incomplete retrieval. Requires <see cref="RagEvaluationInput.GroundTruth"/> to be set.
/// </summary>
public sealed class ContextRecallEvaluator : IMetricEvaluator
{
    /// <inheritdoc />
    public string MetricName => MetricNames.ContextRecall;

    /// <inheritdoc />
    public async Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(judge);

        if (string.IsNullOrWhiteSpace(input.GroundTruth))
        {
            return new MetricEvaluationOutcome(null, "GroundTruth was not provided; context recall was not evaluated.");
        }

        JudgeJsonResult<ClaimsResponse> extraction = await judge.CompleteJsonAsync<ClaimsResponse>(
            string.Format(MetricPrompts.ContextRecallClaimExtraction, input.GroundTruth), ct).ConfigureAwait(false);
        if (!extraction.Success)
        {
            return new MetricEvaluationOutcome(null, $"Failed to parse claim extraction response: {extraction.Error}");
        }

        List<string> claims = extraction.Value!.Claims ?? [];
        if (claims.Count == 0)
        {
            return new MetricEvaluationOutcome(null, "No factual claims were extracted from the ground truth.");
        }

        string context = string.Join(MetricPrompts.ContextSeparator, input.Contexts);
        int coveredCount = 0;
        List<string> uncoveredClaims = [];

        foreach (string claim in claims)
        {
            ct.ThrowIfCancellationRequested();

            JudgeJsonResult<ClaimCoverageResponse> coverage = await judge.CompleteJsonAsync<ClaimCoverageResponse>(
                string.Format(MetricPrompts.ContextRecallClaimCoverage, claim, context), ct).ConfigureAwait(false);
            if (!coverage.Success)
            {
                return new MetricEvaluationOutcome(null, $"Failed to parse claim coverage response for claim \"{claim}\": {coverage.Error}");
            }

            if (coverage.Value!.Covered)
            {
                coveredCount++;
            }
            else
            {
                uncoveredClaims.Add($"\"{claim}\" ({coverage.Value.Reason})");
            }
        }

        double score = Math.Clamp((double)coveredCount / claims.Count, 0.0, 1.0);
        string reasoning = uncoveredClaims.Count == 0
            ? $"All {claims.Count} ground-truth claim(s) were covered by the retrieved context."
            : $"{uncoveredClaims.Count} of {claims.Count} ground-truth claim(s) were not covered: {string.Join("; ", uncoveredClaims)}";

        return new MetricEvaluationOutcome(score, reasoning);
    }

    private sealed record ClaimsResponse(List<string>? Claims);

    private sealed record ClaimCoverageResponse(bool Covered, string? Reason);
}
