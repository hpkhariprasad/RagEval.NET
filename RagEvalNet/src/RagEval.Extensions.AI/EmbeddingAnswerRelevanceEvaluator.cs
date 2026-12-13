using Microsoft.Extensions.AI;
using RagEval.Judges;
using RagEval.Metrics;
using RagEval.Models;

namespace RagEval.Extensions.AI;

/// <summary>
/// Answer relevance scored with embeddings, as in RAGAS: the judge writes questions that the
/// answer would answer, then the score is the mean cosine similarity between the embedding of the
/// original question and each generated question (negative similarities count as 0). Compared with
/// the default LLM-judged similarity this needs one judge call instead of four and gives the same
/// score for the same text every time.
/// Register with <see cref="RagEvaluatorBuilderExtensions.UseEmbeddingAnswerRelevance"/>.
/// </summary>
public sealed class EmbeddingAnswerRelevanceEvaluator : IMetricEvaluator
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddings;

    /// <summary>Creates the evaluator.</summary>
    /// <param name="embeddingGenerator">Any Microsoft.Extensions.AI embedding generator, e.g. OpenAI text-embedding-3-small.</param>
    public EmbeddingAnswerRelevanceEvaluator(IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator)
    {
        _embeddings = embeddingGenerator ?? throw new ArgumentNullException(nameof(embeddingGenerator));
    }

    /// <inheritdoc />
    public string MetricName => MetricNames.AnswerRelevance;

    /// <inheritdoc />
    public async Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(judge);

        AnswerRelevanceEvaluator.ReverseQuestions reverse =
            await AnswerRelevanceEvaluator.GenerateReverseQuestionsAsync(input.Answer, judge, ct).ConfigureAwait(false);
        if (reverse.Error is not null)
        {
            return new MetricEvaluationOutcome(null, reverse.Error);
        }

        List<string> texts = [input.Question, .. reverse.Questions];
        GeneratedEmbeddings<Embedding<float>> embeddings = await _embeddings.GenerateAsync(texts, cancellationToken: ct).ConfigureAwait(false);
        if (embeddings.Count != texts.Count)
        {
            return new MetricEvaluationOutcome(null, $"The embedding generator returned {embeddings.Count} embedding(s) for {texts.Count} text(s).");
        }

        ReadOnlyMemory<float> question = embeddings[0].Vector;
        List<string> details = [];
        double total = 0;
        for (int i = 1; i < embeddings.Count; i++)
        {
            double similarity = Math.Clamp(CosineSimilarity(question.Span, embeddings[i].Vector.Span), 0.0, 1.0);
            total += similarity;
            details.Add($"\"{reverse.Questions[i - 1]}\" (cosine: {similarity:F2})");
        }

        double score = total / reverse.Questions.Count;
        return new MetricEvaluationOutcome(score, $"Generated reverse questions: {string.Join("; ", details)}");
    }

    internal static double CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length || a.Length == 0)
        {
            return 0;
        }

        double dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        return normA == 0 || normB == 0 ? 0 : dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
    }
}
