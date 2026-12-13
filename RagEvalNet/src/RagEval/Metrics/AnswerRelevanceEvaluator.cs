using RagEval.Judges;
using RagEval.Models;
using RagEval.Prompts;

namespace RagEval.Metrics;

/// <summary>
/// Scores how relevant the answer is to the question by generating reverse-engineered questions
/// from the answer and measuring their similarity to the original question, catching off-topic
/// or padded answers. Similarity is judged by the LLM; the RagEval.Extensions.AI package offers an
/// embedding-based variant.
/// </summary>
public sealed class AnswerRelevanceEvaluator : IMetricEvaluator
{
    /// <inheritdoc />
    public string MetricName => MetricNames.AnswerRelevance;

    /// <inheritdoc />
    public async Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(judge);

        ReverseQuestions reverse = await GenerateReverseQuestionsAsync(input.Answer, judge, ct).ConfigureAwait(false);
        if (reverse.Error is not null)
        {
            return new MetricEvaluationOutcome(null, reverse.Error);
        }

        List<double> similarities = [];
        List<string> details = [];

        foreach (string reverseQuestion in reverse.Questions)
        {
            ct.ThrowIfCancellationRequested();

            JudgeJsonResult<SimilarityResponse> similarity = await judge.CompleteJsonAsync<SimilarityResponse>(
                string.Format(MetricPrompts.AnswerRelevanceSimilarityScore, input.Question, reverseQuestion), ct).ConfigureAwait(false);
            if (!similarity.Success)
            {
                return new MetricEvaluationOutcome(null, $"Failed to parse similarity response for reverse question \"{reverseQuestion}\": {similarity.Error}");
            }

            double clamped = Math.Clamp(similarity.Value!.Similarity, 0.0, 1.0);
            similarities.Add(clamped);
            details.Add($"\"{reverseQuestion}\" (similarity: {clamped:F2})");
        }

        double score = Math.Clamp(similarities.Average(), 0.0, 1.0);
        string reasoning = $"Generated reverse questions: {string.Join("; ", details)}";

        return new MetricEvaluationOutcome(score, reasoning);
    }

    /// <summary>
    /// Asks the judge for questions that <paramref name="answer"/> would answer. Shared with
    /// alternative answer-relevance implementations that score similarity differently.
    /// </summary>
    public static async Task<ReverseQuestions> GenerateReverseQuestionsAsync(string answer, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(judge);

        JudgeJsonResult<ReverseQuestionsResponse> generation = await judge.CompleteJsonAsync<ReverseQuestionsResponse>(
            string.Format(MetricPrompts.AnswerRelevanceReverseQuestion, answer), ct).ConfigureAwait(false);
        if (!generation.Success)
        {
            return new ReverseQuestions([], $"Failed to parse reverse-question generation response: {generation.Error}");
        }

        List<string> questions = (generation.Value!.Questions ?? []).Where(q => !string.IsNullOrWhiteSpace(q)).ToList();
        return questions.Count == 0
            ? new ReverseQuestions([], "No reverse questions could be generated from the answer.")
            : new ReverseQuestions(questions, null);
    }

    /// <summary>Questions generated from an answer, or the reason none could be generated.</summary>
    /// <param name="Questions">The generated questions; empty on failure.</param>
    /// <param name="Error">Why generation failed, or null on success.</param>
    public sealed record ReverseQuestions(IReadOnlyList<string> Questions, string? Error);

    private sealed record ReverseQuestionsResponse(List<string>? Questions);

    private sealed record SimilarityResponse(double Similarity);
}
