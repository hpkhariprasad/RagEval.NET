using System.ClientModel;
using System.Net;
using System.Reflection;
using Azure;

namespace RagEval.Judges;

/// <summary>
/// How failed judge requests are retried. By default rate limits (HTTP 429), server errors
/// (5xx), request timeouts and network failures are retried with exponential backoff and jitter,
/// honouring a <c>Retry-After</c> header when the provider sends one. Other errors, such as an
/// invalid API key (401) or a bad request (400), fail immediately.
/// </summary>
public sealed class RetryPolicy
{
    /// <summary>3 attempts, starting at a 1 second delay and doubling up to 30 seconds, with jitter.</summary>
    public static RetryPolicy Default => new();

    /// <summary>A single attempt: failures are never retried.</summary>
    public static RetryPolicy None => new() { MaxAttempts = 1 };

    /// <summary>Total attempts per judge request, the first one included. Must be at least 1. Defaults to 3.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>Delay before the first retry. Defaults to 1 second.</summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound on the computed backoff delay. Defaults to 30 seconds.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Factor the delay grows by after each attempt. Defaults to 2.</summary>
    public double BackoffMultiplier { get; init; } = 2.0;

    /// <summary>Randomises each delay by up to ±25% so concurrent callers do not retry in lockstep. Defaults to true.</summary>
    public bool UseJitter { get; init; } = true;

    /// <summary>Longest <c>Retry-After</c> wait that is honoured; longer requests are capped at this. Defaults to 2 minutes.</summary>
    public TimeSpan MaxRetryAfter { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Decides whether an exception is worth retrying. Defaults to <see cref="IsTransient"/>.
    /// A timeout surfaced as <see cref="OperationCanceledException"/> is retried only when the
    /// caller's own cancellation token was not cancelled.
    /// </summary>
    public Func<Exception, bool> ShouldRetry { get; init; } = IsTransient;

    internal void Validate()
    {
        if (MaxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxAttempts), MaxAttempts, "MaxAttempts must be at least 1.");
        }

        if (InitialDelay < TimeSpan.Zero || MaxDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialDelay), "Retry delays cannot be negative.");
        }

        if (BackoffMultiplier < 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(BackoffMultiplier), BackoffMultiplier, "BackoffMultiplier must be at least 1.");
        }

        ArgumentNullException.ThrowIfNull(ShouldRetry);
    }

    internal TimeSpan GetDelay(int failedAttempt, Exception exception)
    {
        double baseMs = InitialDelay.TotalMilliseconds * Math.Pow(BackoffMultiplier, failedAttempt - 1);
        double delayMs = Math.Min(baseMs, MaxDelay.TotalMilliseconds);

        if (UseJitter && delayMs > 0)
        {
            delayMs *= 0.75 + Random.Shared.NextDouble() * 0.5;
        }

        TimeSpan? retryAfter = GetRetryAfter(exception);
        if (retryAfter is not null)
        {
            double retryAfterMs = Math.Min(retryAfter.Value.TotalMilliseconds, MaxRetryAfter.TotalMilliseconds);
            delayMs = Math.Max(delayMs, retryAfterMs);
        }

        return TimeSpan.FromMilliseconds(Math.Max(0, delayMs));
    }

    /// <summary>
    /// The default retry test: true for rate limits (429), request timeouts (408), server errors
    /// (5xx), network failures and timeouts, from the OpenAI and Azure SDKs, <see cref="HttpClient"/>,
    /// and any provider exception exposing an HTTP status code. Inner exceptions are inspected too.
    /// </summary>
    public static bool IsTransient(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case ClientResultException clientResult:
                    return IsTransientStatus(clientResult.Status);
                case RequestFailedException requestFailed:
                    return IsTransientStatus(requestFailed.Status);
                case HttpRequestException httpRequest:
                    return httpRequest.StatusCode is null || IsTransientStatus((int)httpRequest.StatusCode.Value);
                case TimeoutException:
                case IOException:
                case OperationCanceledException:
                    return true;
            }

            int? status = TryGetStatusCode(current);
            if (status is not null)
            {
                return IsTransientStatus(status.Value);
            }
        }

        return false;
    }

    private static bool IsTransientStatus(int status) =>
        status == 0 || status == 408 || status == 429 || status >= 500;

    /// <summary>Reads a StatusCode/Status property from provider-specific exception types (e.g. other LLM SDKs).</summary>
    private static int? TryGetStatusCode(Exception exception)
    {
        foreach (string name in new[] { "StatusCode", "Status" })
        {
            PropertyInfo? property = exception.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            object? value;
            try
            {
                value = property?.GetValue(exception);
            }
            catch (TargetInvocationException)
            {
                continue;
            }

            switch (value)
            {
                case int i:
                    return i;
                case HttpStatusCode code:
                    return (int)code;
            }
        }

        return null;
    }

    private static TimeSpan? GetRetryAfter(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            string? header = current switch
            {
                ClientResultException clientResult => ReadHeader(() =>
                    clientResult.GetRawResponse() is { } response && response.Headers.TryGetValue("Retry-After", out string? value) ? value : null),
                RequestFailedException requestFailed => ReadHeader(() =>
                    requestFailed.GetRawResponse() is { } response && response.Headers.TryGetValue("Retry-After", out string? value) ? value : null),
                _ => null
            };

            if (header is null)
            {
                continue;
            }

            if (double.TryParse(header, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double seconds))
            {
                return TimeSpan.FromSeconds(Math.Max(0, seconds));
            }

            if (DateTimeOffset.TryParse(header, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset date))
            {
                TimeSpan wait = date - DateTimeOffset.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }
        }

        return null;
    }

    private static string? ReadHeader(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
