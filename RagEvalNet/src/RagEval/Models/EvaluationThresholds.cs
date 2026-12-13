namespace RagEval.Models;

/// <summary>
/// Acceptable scores for each metric. Used by <see cref="RagEval.RagEvaluator.EvaluateAndAssertAsync"/>
/// and <see cref="RagEval.RagEvaluator.EvaluateBatchAndAssertAsync"/> to fail a CI pipeline when RAG output
/// quality regresses past an agreed bar. A metric with no threshold is not checked.
/// </summary>
/// <remarks>
/// Thresholds are minimums, except for metrics where lower is better (such as
/// <see cref="Metrics.MetricNames.NoiseSensitivity"/>), where they are maximums.
/// </remarks>
public sealed class EvaluationThresholds
{
    /// <summary>Minimum acceptable <see cref="RagEvaluationResult.Faithfulness"/> score, or null to skip this check.</summary>
    public double? Faithfulness { get; init; }

    /// <summary>Minimum acceptable <see cref="RagEvaluationResult.AnswerRelevance"/> score, or null to skip this check.</summary>
    public double? AnswerRelevance { get; init; }

    /// <summary>Minimum acceptable <see cref="RagEvaluationResult.ContextPrecision"/> score, or null to skip this check.</summary>
    public double? ContextPrecision { get; init; }

    /// <summary>Minimum acceptable <see cref="RagEvaluationResult.ContextRecall"/> score, or null to skip this check.</summary>
    public double? ContextRecall { get; init; }

    /// <summary>
    /// Thresholds for any other metric (opt-in built-ins and custom metrics), keyed by metric name.
    /// An entry here for one of the four metrics above overrides the typed property.
    /// </summary>
    public IReadOnlyDictionary<string, double> Metrics { get; init; } = new Dictionary<string, double>();

    /// <summary>Every configured threshold keyed by metric name, typed properties and <see cref="Metrics"/> combined.</summary>
    public IReadOnlyDictionary<string, double> ToDictionary()
    {
        Dictionary<string, double> all = new(StringComparer.Ordinal);
        Add(all, RagEval.Metrics.MetricNames.Faithfulness, Faithfulness);
        Add(all, RagEval.Metrics.MetricNames.AnswerRelevance, AnswerRelevance);
        Add(all, RagEval.Metrics.MetricNames.ContextPrecision, ContextPrecision);
        Add(all, RagEval.Metrics.MetricNames.ContextRecall, ContextRecall);

        foreach (KeyValuePair<string, double> entry in Metrics)
        {
            all[entry.Key] = entry.Value;
        }

        return all;
    }

    private static void Add(Dictionary<string, double> all, string name, double? value)
    {
        if (value is not null)
        {
            all[name] = value.Value;
        }
    }
}
