namespace RagEval.Metrics;

/// <summary>
/// Names of the built-in metrics. Each is the key the metric's score uses in
/// <see cref="Models.RagEvaluationResult.Scores"/> and <see cref="Models.RagEvaluationResult.Reasoning"/>,
/// and the name to pass to <see cref="RagEvaluatorBuilder.WithMetrics"/>.
/// </summary>
public static class MetricNames
{
    /// <summary>Fraction of the answer's claims supported by the retrieved context. Default metric.</summary>
    public const string Faithfulness = "Faithfulness";

    /// <summary>How directly the answer addresses the question. Default metric.</summary>
    public const string AnswerRelevance = "AnswerRelevance";

    /// <summary>Fraction of retrieved chunks that were useful for answering. Default metric.</summary>
    public const string ContextPrecision = "ContextPrecision";

    /// <summary>Fraction of ground-truth claims covered by the retrieved context. Default metric; needs a ground truth.</summary>
    public const string ContextRecall = "ContextRecall";

    /// <summary>Factual F1 between the answer and the ground truth. Opt-in; needs a ground truth.</summary>
    public const string AnswerCorrectness = "AnswerCorrectness";

    /// <summary>Fraction of ground-truth entities present in the retrieved context. Opt-in; needs a ground truth.</summary>
    public const string ContextEntityRecall = "ContextEntityRecall";

    /// <summary>
    /// Fraction of the answer's claims that are wrong yet supported by a retrieved chunk, i.e. the
    /// answer was misled by noise. Lower is better. Opt-in; needs a ground truth.
    /// </summary>
    public const string NoiseSensitivity = "NoiseSensitivity";

    /// <summary>The metrics evaluated when <see cref="RagEvaluatorBuilder.WithMetrics"/> is not called.</summary>
    public static IReadOnlyList<string> Default { get; } = [Faithfulness, AnswerRelevance, ContextPrecision, ContextRecall];

    /// <summary>Every built-in metric.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Faithfulness, AnswerRelevance, ContextPrecision, ContextRecall, AnswerCorrectness, ContextEntityRecall, NoiseSensitivity];

    /// <summary>Built-in metrics where a lower score is better (their thresholds are maximums).</summary>
    public static IReadOnlySet<string> LowerIsBetter { get; } = new HashSet<string>(StringComparer.Ordinal) { NoiseSensitivity };
}
