namespace RagEval.Judges;

/// <summary>
/// Caps the number of judge requests in flight at once, across every input, metric and claim
/// being evaluated. This is what <see cref="RagEvaluatorBuilder.WithMaxConcurrency"/> configures.
/// A slot is held while a retry waits out its backoff, so rate-limited runs slow down as a whole.
/// </summary>
internal sealed class ConcurrencyLimitedJudge : IUsageReportingJudge
{
    private readonly ILlmJudge _inner;
    private readonly SemaphoreSlim _limiter;

    public ConcurrencyLimitedJudge(ILlmJudge inner, int maxConcurrency)
    {
        _inner = inner;
        _limiter = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default) =>
        (await CompleteWithUsageAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false)).Text;

    public async Task<JudgeCompletion> CompleteWithUsageAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        await _limiter.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return _inner is IUsageReportingJudge usageJudge
                ? await usageJudge.CompleteWithUsageAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false)
                : new JudgeCompletion(await _inner.CompleteAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false));
        }
        finally
        {
            _limiter.Release();
        }
    }
}
