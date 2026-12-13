using RagEval.Judges;
using RagEval.Models;
using RagEval.Prompts;

namespace RagEval.Metrics;

/// <summary>
/// Scores how factually correct the answer is against <see cref="RagEvaluationInput.GroundTruth"/>,
/// as an F1 score over claims: answer claims supported by the ground truth are true positives,
/// unsupported answer claims are false positives, and ground-truth claims missing from the answer
/// are false negatives. 1.0 means the answer states everything in the ground truth and nothing else.
/// Opt-in via <see cref="RagEvaluatorBuilder.WithMetrics"/>; skipped (null) when there is no ground truth.
/// </summary>
public sealed class AnswerCorrectnessEvaluator : IMetricEvaluator
{
    /// <inheritdoc />
    public string MetricName => MetricNames.AnswerCorrectness;

    /// <inheritdoc />
    public async Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(judge);

        if (string.IsNullOrWhiteSpace(input.GroundTruth))
        {
            return new MetricEvaluationOutcome(null, "GroundTruth was not provided; answer correctness was not evaluated.");
        }

        (List<string>? answerClaims, string? error) = await ClaimClassifier.ExtractAsync(
            judge, MetricPrompts.FaithfulnessClaimExtraction, input.Answer, ct).ConfigureAwait(false);
        if (answerClaims is null)
        {
            return new MetricEvaluationOutcome(null, error!);
        }

        (List<string>? truthClaims, error) = await ClaimClassifier.ExtractAsync(
            judge, MetricPrompts.ContextRecallClaimExtraction, input.GroundTruth, ct).ConfigureAwait(false);
        if (truthClaims is null)
        {
            return new MetricEvaluationOutcome(null, error!);
        }

        if (truthClaims.Count == 0)
        {
            return new MetricEvaluationOutcome(null, "No factual claims were extracted from the ground truth.");
        }

        if (answerClaims.Count == 0)
        {
            return new MetricEvaluationOutcome(0.0, $"The answer makes no factual claims; all {truthClaims.Count} ground-truth claim(s) are missing.");
        }

        var (answerVerdicts, answerError) = await ClaimClassifier.ClassifyAsync(judge, answerClaims, input.GroundTruth, ct).ConfigureAwait(false);
        if (answerVerdicts is null)
        {
            return new MetricEvaluationOutcome(null, answerError!);
        }

        var (truthVerdicts, truthError) = await ClaimClassifier.ClassifyAsync(judge, truthClaims, input.Answer, ct).ConfigureAwait(false);
        if (truthVerdicts is null)
        {
            return new MetricEvaluationOutcome(null, truthError!);
        }

        int truePositives = answerVerdicts.Count(v => v.Supported);
        int falsePositives = answerVerdicts.Count - truePositives;
        int falseNegatives = truthVerdicts.Count(v => !v.Supported);

        double denominator = truePositives + 0.5 * (falsePositives + falseNegatives);
        double score = denominator == 0 ? 0.0 : Math.Clamp(truePositives / denominator, 0.0, 1.0);

        List<string> parts = [$"{truePositives} correct, {falsePositives} incorrect or unsupported, {falseNegatives} missing (F1 = {score:F2})."];
        if (falsePositives > 0)
        {
            parts.Add("Incorrect: " + string.Join("; ", answerVerdicts.Where(v => !v.Supported).Select(v => $"\"{v.Claim}\" ({v.Reason})")));
        }

        if (falseNegatives > 0)
        {
            parts.Add("Missing: " + string.Join("; ", truthVerdicts.Where(v => !v.Supported).Select(v => $"\"{v.Claim}\"")));
        }

        return new MetricEvaluationOutcome(score, string.Join(" ", parts));
    }
}
