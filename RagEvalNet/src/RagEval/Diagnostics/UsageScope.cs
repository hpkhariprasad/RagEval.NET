using RagEval.Models;

namespace RagEval.Diagnostics;

/// <summary>
/// Thread-safe running totals of judge usage for one evaluation. The current accumulator flows
/// through async calls via <see cref="AsyncLocal{T}"/>, so judge decorators can attribute each
/// call to the input being evaluated without changing the <see cref="Judges.ILlmJudge"/> contract.
/// </summary>
internal sealed class UsageAccumulator
{
    private static readonly AsyncLocal<UsageAccumulator?> CurrentAccumulator = new();

    private int _judgeCalls;
    private int _cachedJudgeCalls;
    private int _failedJudgeCalls;
    private long _inputTokens;
    private long _outputTokens;
    private int _tokensReported;

    public static UsageAccumulator? Current
    {
        get => CurrentAccumulator.Value;
        set => CurrentAccumulator.Value = value;
    }

    public void RecordCall(bool failed, long? inputTokens, long? outputTokens)
    {
        Interlocked.Increment(ref _judgeCalls);
        if (failed)
        {
            Interlocked.Increment(ref _failedJudgeCalls);
        }

        if (inputTokens is not null || outputTokens is not null)
        {
            Interlocked.Exchange(ref _tokensReported, 1);
            Interlocked.Add(ref _inputTokens, inputTokens ?? 0);
            Interlocked.Add(ref _outputTokens, outputTokens ?? 0);
        }
    }

    public void RecordCacheHit() => Interlocked.Increment(ref _cachedJudgeCalls);

    public EvaluationUsage ToUsage(TimeSpan duration)
    {
        bool tokensReported = Volatile.Read(ref _tokensReported) == 1;
        return new EvaluationUsage
        {
            JudgeCalls = Volatile.Read(ref _judgeCalls),
            CachedJudgeCalls = Volatile.Read(ref _cachedJudgeCalls),
            FailedJudgeCalls = Volatile.Read(ref _failedJudgeCalls),
            InputTokens = tokensReported ? Interlocked.Read(ref _inputTokens) : null,
            OutputTokens = tokensReported ? Interlocked.Read(ref _outputTokens) : null,
            DurationMs = duration.TotalMilliseconds
        };
    }
}
