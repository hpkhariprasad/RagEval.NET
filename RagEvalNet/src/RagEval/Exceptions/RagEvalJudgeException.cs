namespace RagEval.Exceptions;

/// <summary>
/// Thrown when a judge request still fails after every attempt allowed by the configured
/// <see cref="Judges.RetryPolicy"/>. <see cref="Exception.InnerException"/> holds the last error.
/// During evaluation it is caught and recorded in <see cref="Models.RagEvaluationResult.Errors"/>,
/// so a judge outage is reported as an error rather than as a low score.
/// </summary>
public class RagEvalJudgeException : Exception
{
    /// <summary>How many attempts were made before giving up.</summary>
    public int Attempts { get; }

    /// <summary>Creates the exception.</summary>
    public RagEvalJudgeException(string message, int attempts, Exception innerException)
        : base(message, innerException)
    {
        Attempts = attempts;
    }
}
