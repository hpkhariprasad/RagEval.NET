using System.Text.Json.Serialization;
using RagEval.Metrics;

namespace RagEval.Models;

/// <summary>
/// The scored output of evaluating a single <see cref="RagEvaluationInput"/>.
/// </summary>
public sealed class RagEvaluationResult
{
    /// <summary>
    /// Fraction of factual claims in the answer that are supported by the retrieved contexts (0.0-1.0).
    /// Null when the score could not be computed or the metric was not evaluated.
    /// </summary>
    public double? Faithfulness
    {
        get => Score(MetricNames.Faithfulness);
        set => SetTypedScore(MetricNames.Faithfulness, value);
    }

    /// <summary>
    /// Average semantic similarity between the question and questions reverse-engineered from the answer (0.0-1.0).
    /// Null when the score could not be computed or the metric was not evaluated.
    /// </summary>
    public double? AnswerRelevance
    {
        get => Score(MetricNames.AnswerRelevance);
        set => SetTypedScore(MetricNames.AnswerRelevance, value);
    }

    /// <summary>
    /// Fraction of retrieved context chunks that contributed to the answer (0.0-1.0).
    /// Null when the score could not be computed or the metric was not evaluated.
    /// </summary>
    public double? ContextPrecision
    {
        get => Score(MetricNames.ContextPrecision);
        set => SetTypedScore(MetricNames.ContextPrecision, value);
    }

    /// <summary>
    /// Fraction of ground-truth claims that are covered by the retrieved contexts (0.0-1.0).
    /// Null when <see cref="Models.RagEvaluationInput.GroundTruth"/> was not provided, the score could not be computed,
    /// or the metric was not evaluated.
    /// </summary>
    public double? ContextRecall
    {
        get => Score(MetricNames.ContextRecall);
        set => SetTypedScore(MetricNames.ContextRecall, value);
    }

    /// <summary>
    /// Human-readable explanations for each metric score, keyed by metric name
    /// (e.g. "Faithfulness", "AnswerRelevance", "ContextPrecision", "ContextRecall").
    /// </summary>
    public Dictionary<string, string> Reasoning { get; set; } = new();

    /// <summary>The input that was evaluated to produce this result.</summary>
    public required RagEvaluationInput Input { get; set; }

    /// <summary>
    /// Every evaluated metric's score keyed by metric name, built-in and custom alike. A metric that
    /// was evaluated but could not be scored has a null value; a metric that was not evaluated has no key.
    /// </summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Dictionary<string, double?> Scores { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Metrics whose judge requests failed (after retries), keyed by metric name, with the error.
    /// A metric listed here has a null score because the judge was unavailable, not because the
    /// answer was poor. Empty when every judge request succeeded.
    /// </summary>
    public Dictionary<string, string> Errors { get; set; } = new();

    /// <summary>Judge calls, tokens and time spent evaluating this input. Null on results not produced by <see cref="RagEvaluator"/>.</summary>
    public EvaluationUsage? Usage { get; set; }

    /// <summary>
    /// Returns the score of <paramref name="metricName"/>, or null when it was not evaluated or could
    /// not be scored. Usable in fluent assertions, e.g. <c>m =&gt; m.Score("AnswerCorrectness") &gt;= 0.8</c>.
    /// </summary>
    public double? Score(string metricName) =>
        Scores.TryGetValue(metricName, out double? value) ? value : null;

    // Setting a typed property to null on a metric that was never evaluated leaves it absent, so
    // "not evaluated" stays distinguishable from "evaluated but unscored".
    private void SetTypedScore(string metricName, double? value)
    {
        if (value is null && !Scores.ContainsKey(metricName))
        {
            return;
        }

        Scores[metricName] = value;
    }
}
