using System.Globalization;
using RagEval.Models;

namespace RagEval.Exceptions;

/// <summary>
/// Thrown by <see cref="RagEval.RagEvaluator.EvaluateAndAssertAsync"/> when one or more metric
/// scores for a result fall below the configured <see cref="EvaluationThresholds"/>.
/// </summary>
public class EvaluationThresholdException : Exception
{
    /// <summary>The evaluation result that failed one or more thresholds.</summary>
    public RagEvaluationResult Result { get; }

    /// <summary>The thresholds the result was checked against.</summary>
    public EvaluationThresholds Thresholds { get; }

    /// <summary>
    /// The metrics that failed, keyed by metric name, with the required and actual score for each.
    /// A null (unparseable) actual score is represented as <see cref="double.NaN"/>.
    /// </summary>
    public Dictionary<string, (double Required, double Actual)> Failures { get; }

    /// <summary>
    /// Metrics in <see cref="Failures"/> whose threshold is a maximum (lower is better), so
    /// <c>Required</c> is the highest acceptable score rather than the lowest.
    /// </summary>
    public IReadOnlySet<string> MaximumThresholdMetrics { get; }

    /// <summary>
    /// Creates an exception describing the given threshold failures.
    /// </summary>
    public EvaluationThresholdException(
        RagEvaluationResult result,
        EvaluationThresholds thresholds,
        Dictionary<string, (double Required, double Actual)> failures)
        : this(result, thresholds, failures, null)
    {
    }

    /// <summary>
    /// Creates an exception describing the given threshold failures, where the metrics in
    /// <paramref name="maximumThresholdMetrics"/> failed by exceeding a maximum.
    /// </summary>
    public EvaluationThresholdException(
        RagEvaluationResult result,
        EvaluationThresholds thresholds,
        Dictionary<string, (double Required, double Actual)> failures,
        IReadOnlySet<string>? maximumThresholdMetrics)
        : base(BuildMessage(failures, maximumThresholdMetrics ?? new HashSet<string>(), result))
    {
        Result = result;
        Thresholds = thresholds;
        Failures = failures;
        MaximumThresholdMetrics = maximumThresholdMetrics ?? new HashSet<string>();
    }

    private static string BuildMessage(
        Dictionary<string, (double Required, double Actual)> failures,
        IReadOnlySet<string> maximumThresholdMetrics,
        RagEvaluationResult result)
    {
        IEnumerable<string> lines = failures.Select(failure =>
        {
            string required = failure.Value.Required.ToString("F2", CultureInfo.InvariantCulture);
            string actual = double.IsNaN(failure.Value.Actual)
                ? "N/A (no score)"
                : failure.Value.Actual.ToString("F2", CultureInfo.InvariantCulture);

            string line = maximumThresholdMetrics.Contains(failure.Key)
                ? $"{failure.Key} above threshold: maximum {required}, actual {actual}"
                : $"{failure.Key} below threshold: required {required}, actual {actual}";

            return result.Errors.TryGetValue(failure.Key, out string? error)
                ? $"{line} (judge error: {error})"
                : line;
        });

        return string.Join(Environment.NewLine, lines);
    }
}
