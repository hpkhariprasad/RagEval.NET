using RagEval.Judges;
using RagEval.Models;
using RagEval.Prompts;

namespace RagEval.Metrics;

/// <summary>
/// Measures how often irrelevant or misleading retrieved context leads the answer astray: the
/// fraction of the answer's claims that are wrong (not supported by
/// <see cref="RagEvaluationInput.GroundTruth"/>) yet supported by one of the retrieved chunks.
/// <b>Lower is better</b>: 0.0 means no incorrect claim came from the context. A threshold for this
/// metric is a maximum. Opt-in via <see cref="RagEvaluatorBuilder.WithMetrics"/>; skipped (null) when
/// there is no ground truth.
/// </summary>
public sealed class NoiseSensitivityEvaluator : IMetricEvaluator
{
    /// <inheritdoc />
    public string MetricName => MetricNames.NoiseSensitivity;

    /// <inheritdoc />
    public bool HigherIsBetter => false;

    /// <inheritdoc />
    public async Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(judge);

        if (string.IsNullOrWhiteSpace(input.GroundTruth))
        {
            return new MetricEvaluationOutcome(null, "GroundTruth was not provided; noise sensitivity was not evaluated.");
        }

        (List<string>? claims, string? error) = await ClaimClassifier.ExtractAsync(
            judge, MetricPrompts.FaithfulnessClaimExtraction, input.Answer, ct).ConfigureAwait(false);
        if (claims is null)
        {
            return new MetricEvaluationOutcome(null, error!);
        }

        if (claims.Count == 0)
        {
            return new MetricEvaluationOutcome(null, "No factual claims were extracted from the answer.");
        }

        var (truthVerdicts, truthError) = await ClaimClassifier.ClassifyAsync(judge, claims, input.GroundTruth, ct).ConfigureAwait(false);
        if (truthVerdicts is null)
        {
            return new MetricEvaluationOutcome(null, truthError!);
        }

        List<string> incorrect = truthVerdicts.Where(v => !v.Supported).Select(v => v.Claim).ToList();
        if (incorrect.Count == 0)
        {
            return new MetricEvaluationOutcome(0.0, $"All {claims.Count} claim(s) in the answer are supported by the ground truth.");
        }

        List<string> misled = [];
        foreach (string chunk in input.Contexts)
        {
            List<string> remaining = incorrect.Except(misled, StringComparer.Ordinal).ToList();
            if (remaining.Count == 0)
            {
                break;
            }

            var (chunkVerdicts, chunkError) = await ClaimClassifier.ClassifyAsync(judge, remaining, chunk, ct).ConfigureAwait(false);
            if (chunkVerdicts is null)
            {
                return new MetricEvaluationOutcome(null, chunkError!);
            }

            misled.AddRange(chunkVerdicts.Where(v => v.Supported).Select(v => v.Claim));
        }

        double score = (double)misled.Count / claims.Count;
        string reasoning = misled.Count == 0
            ? $"{incorrect.Count} of {claims.Count} claim(s) are incorrect, but none of them came from the retrieved context."
            : $"{misled.Count} of {claims.Count} claim(s) are incorrect and were taken from the retrieved context: {string.Join("; ", misled.Select(m => $"\"{m}\""))}";

        return new MetricEvaluationOutcome(score, reasoning);
    }
}
