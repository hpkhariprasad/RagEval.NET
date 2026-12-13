using RagEval.Comparison;

namespace RagEval.Exceptions;

/// <summary>
/// Thrown by <see cref="RagEvalComparison.AssertNoRegression"/> when quality dropped compared
/// with the baseline. The message lists every metric's movement, so the CI log explains the failure.
/// </summary>
public class RagEvalRegressionException : Exception
{
    /// <summary>The comparison that failed.</summary>
    public RagEvalComparison Comparison { get; }

    /// <summary>Creates the exception from a failed comparison.</summary>
    public RagEvalRegressionException(RagEvalComparison comparison)
        : base(comparison?.ToText())
    {
        Comparison = comparison ?? throw new ArgumentNullException(nameof(comparison));
    }
}
