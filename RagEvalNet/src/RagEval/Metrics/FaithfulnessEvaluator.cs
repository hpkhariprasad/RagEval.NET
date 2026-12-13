using RagEval.Judges;
using RagEval.Models;
using RagEval.Prompts;

namespace RagEval.Metrics;

/// <summary>
/// Scores the fraction of factual claims in the answer that are supported by the retrieved
/// contexts, catching hallucinated content.
/// </summary>
public sealed class FaithfulnessEvaluator : IMetricEvaluator
{
    /// <inheritdoc />
    public string MetricName => MetricNames.Faithfulness;

    /// <inheritdoc />
    public async Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(judge);

        JudgeJsonResult<ClaimsResponse> extraction = await judge.CompleteJsonAsync<ClaimsResponse>(
            string.Format(MetricPrompts.FaithfulnessClaimExtraction, input.Answer), ct).ConfigureAwait(false);
        if (!extraction.Success)
        {
            return new MetricEvaluationOutcome(null, $"Failed to parse claim extraction response: {extraction.Error}");
        }

        List<string> claims = extraction.Value!.Claims ?? [];
        if (claims.Count == 0)
        {
            return new MetricEvaluationOutcome(null, "No factual claims were extracted from the answer.");
        }

        string context = string.Join(MetricPrompts.ContextSeparator, input.Contexts);
        int supportedCount = 0;
        List<string> unsupportedClaims = [];

        foreach (string claim in claims)
        {
            ct.ThrowIfCancellationRequested();

            JudgeJsonResult<ClaimVerificationResponse> verification = await judge.CompleteJsonAsync<ClaimVerificationResponse>(
                string.Format(MetricPrompts.FaithfulnessClaimVerification, claim, context), ct).ConfigureAwait(false);
            if (!verification.Success)
            {
                return new MetricEvaluationOutcome(null, $"Failed to parse claim verification response for claim \"{claim}\": {verification.Error}");
            }

            if (verification.Value!.Supported)
            {
                supportedCount++;
            }
            else
            {
                unsupportedClaims.Add($"\"{claim}\" ({verification.Value.Reason})");
            }
        }

        double score = Math.Clamp((double)supportedCount / claims.Count, 0.0, 1.0);
        string reasoning = unsupportedClaims.Count == 0
            ? $"All {claims.Count} claim(s) extracted from the answer were supported by the retrieved context."
            : $"{unsupportedClaims.Count} of {claims.Count} claim(s) were not supported: {string.Join("; ", unsupportedClaims)}";

        return new MetricEvaluationOutcome(score, reasoning);
    }

    private sealed record ClaimsResponse(List<string>? Claims);

    private sealed record ClaimVerificationResponse(bool Supported, string? Reason);
}
