using RagEval.Exceptions;

namespace RagEval.Judges;

/// <summary>
/// Decorates an <see cref="ILlmJudge"/> with a <see cref="RetryPolicy"/>. The evaluator built by
/// <see cref="RagEvaluatorBuilder"/> applies one automatically; use this class directly to add
/// retries to a judge you call yourself (for example with <see cref="Generation.RagTestsetGenerator"/>).
/// </summary>
public sealed class RetryingJudge : IUsageReportingJudge
{
    private readonly ILlmJudge _inner;
    private readonly RetryPolicy _policy;

    /// <summary>Wraps <paramref name="inner"/> so failed requests are retried according to <paramref name="policy"/>.</summary>
    public RetryingJudge(ILlmJudge inner, RetryPolicy? policy = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _policy = policy ?? RetryPolicy.Default;
        _policy.Validate();
    }

    /// <inheritdoc />
    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default) =>
        (await CompleteWithUsageAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false)).Text;

    /// <inheritdoc />
    /// <exception cref="RagEvalJudgeException">Every attempt failed with a retryable error.</exception>
    public async Task<JudgeCompletion> CompleteWithUsageAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return _inner is IUsageReportingJudge usageJudge
                    ? await usageJudge.CompleteWithUsageAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false)
                    : new JudgeCompletion(await _inner.CompleteAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && _policy.ShouldRetry(ex))
            {
                if (attempt >= _policy.MaxAttempts)
                {
                    if (_policy.MaxAttempts == 1)
                    {
                        throw;
                    }

                    throw new RagEvalJudgeException(
                        $"The judge request failed after {attempt} attempt(s): {ex.Message}", attempt, ex);
                }

                TimeSpan delay = _policy.GetDelay(attempt, ex);
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
            }
        }
    }
}
