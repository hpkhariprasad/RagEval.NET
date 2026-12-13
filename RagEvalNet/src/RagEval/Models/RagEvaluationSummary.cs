using RagEval.Metrics;

namespace RagEval.Models;

/// <summary>
/// Aggregate metric averages computed across a batch of <see cref="RagEvaluationResult"/> instances.
/// </summary>
public sealed class RagEvaluationSummary
{
    /// <summary>Average <see cref="RagEvaluationResult.Faithfulness"/> across all results with a non-null score.</summary>
    public double? AvgFaithfulness { get; set; }

    /// <summary>Average <see cref="RagEvaluationResult.AnswerRelevance"/> across all results with a non-null score.</summary>
    public double? AvgAnswerRelevance { get; set; }

    /// <summary>Average <see cref="RagEvaluationResult.ContextPrecision"/> across all results with a non-null score.</summary>
    public double? AvgContextPrecision { get; set; }

    /// <summary>Average <see cref="RagEvaluationResult.ContextRecall"/> across all results with a non-null score.</summary>
    public double? AvgContextRecall { get; set; }

    /// <summary>The total number of results the summary was computed from.</summary>
    public int TotalEvaluated { get; set; }

    /// <summary>
    /// Average score of every metric that appears in the batch (built-in and custom), keyed by
    /// metric name, over results with a non-null score. Null when no result scored that metric.
    /// </summary>
    public Dictionary<string, double?> Averages { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Number of results with at least one judge error (see <see cref="RagEvaluationResult.Errors"/>).</summary>
    public int ResultsWithErrors { get; set; }

    /// <summary>Total judge usage across the batch, or null when no result carried usage data.</summary>
    public EvaluationUsage? Usage { get; set; }

    /// <summary>
    /// The average score of <paramref name="metricName"/>, or null if no result scored it. Usable in
    /// fluent assertions, e.g. <c>s =&gt; s.Average("AnswerCorrectness") &gt;= 0.8</c>.
    /// </summary>
    public double? Average(string metricName) =>
        Averages.TryGetValue(metricName, out double? value) ? value : null;
}

/// <summary>
/// Extension methods for summarizing batches of evaluation results.
/// </summary>
public static class RagEvaluationSummaryExtensions
{
    /// <summary>
    /// Computes per-metric averages across a batch of evaluation results, ignoring null scores.
    /// </summary>
    public static RagEvaluationSummary GetSummary(this IReadOnlyList<RagEvaluationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        Dictionary<string, double?> averages = new(StringComparer.Ordinal);
        foreach (string metric in results.MetricNamesInOrder())
        {
            averages[metric] = Average(results.Select(r => r.Score(metric)));
        }

        bool anyUsage = results.Any(r => r.Usage is not null);

        return new RagEvaluationSummary
        {
            AvgFaithfulness = Average(results.Select(r => r.Faithfulness)),
            AvgAnswerRelevance = Average(results.Select(r => r.AnswerRelevance)),
            AvgContextPrecision = Average(results.Select(r => r.ContextPrecision)),
            AvgContextRecall = Average(results.Select(r => r.ContextRecall)),
            TotalEvaluated = results.Count,
            Averages = averages,
            ResultsWithErrors = results.Count(r => r.Errors.Count > 0),
            Usage = anyUsage ? EvaluationUsage.Sum(results.Select(r => r.Usage)) : null
        };
    }

    /// <summary>
    /// The metric names that appear in the batch: the built-in metrics first, in their standard
    /// order, then any others in order of first appearance.
    /// </summary>
    public static IReadOnlyList<string> MetricNamesInOrder(this IReadOnlyList<RagEvaluationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        HashSet<string> present = new(StringComparer.Ordinal);
        List<string> extra = [];
        foreach (RagEvaluationResult result in results)
        {
            foreach (string name in result.Scores.Keys)
            {
                if (present.Add(name) && !MetricNames.All.Contains(name))
                {
                    extra.Add(name);
                }
            }
        }

        return MetricNames.All.Where(present.Contains).Concat(extra).ToList();
    }

    private static double? Average(IEnumerable<double?> values)
    {
        List<double> scored = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return scored.Count == 0 ? null : scored.Average();
    }
}
