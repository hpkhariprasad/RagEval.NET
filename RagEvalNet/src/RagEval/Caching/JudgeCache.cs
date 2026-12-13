using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using RagEval.Diagnostics;
using RagEval.Judges;

namespace RagEval.Caching;

/// <summary>
/// Stores judge responses keyed by a hash of the prompts, so re-evaluating an unchanged input
/// costs nothing and returns the same scores. Configure with
/// <see cref="RagEvaluatorBuilder.WithCache(IJudgeCache)"/>.
/// </summary>
public interface IJudgeCache
{
    /// <summary>Returns the cached response for <paramref name="key"/>, or null on a miss.</summary>
    ValueTask<string?> GetAsync(string key, CancellationToken ct = default);

    /// <summary>Stores <paramref name="response"/> under <paramref name="key"/>.</summary>
    ValueTask SetAsync(string key, string response, CancellationToken ct = default);
}

/// <summary>A process-lifetime <see cref="IJudgeCache"/> held in memory.</summary>
public sealed class InMemoryJudgeCache : IJudgeCache
{
    private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

    /// <summary>The number of cached responses.</summary>
    public int Count => _entries.Count;

    /// <inheritdoc />
    public ValueTask<string?> GetAsync(string key, CancellationToken ct = default) =>
        ValueTask.FromResult(_entries.TryGetValue(key, out string? value) ? value : null);

    /// <inheritdoc />
    public ValueTask SetAsync(string key, string response, CancellationToken ct = default)
    {
        _entries[key] = response;
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes every cached response.</summary>
    public void Clear() => _entries.Clear();
}

/// <summary>
/// An <see cref="IJudgeCache"/> that persists each response as a small file in a directory, so the
/// cache survives across runs (for example, cached between CI jobs). Safe for concurrent use.
/// </summary>
public sealed class FileJudgeCache : IJudgeCache
{
    private readonly string _directory;

    /// <summary>Creates a cache stored in <paramref name="directory"/>, which is created if needed.</summary>
    public FileJudgeCache(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The full path of the cache directory.</summary>
    public string DirectoryPath => _directory;

    /// <inheritdoc />
    public async ValueTask<string?> GetAsync(string key, CancellationToken ct = default)
    {
        string path = GetPath(key);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return await File.ReadAllTextAsync(path, Encoding.UTF8, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(string key, string response, CancellationToken ct = default)
    {
        string path = GetPath(key);
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";

        await File.WriteAllTextAsync(temp, response, Encoding.UTF8, ct).ConfigureAwait(false);
        try
        {
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
            File.Delete(temp);
        }
    }

    private string GetPath(string key)
    {
        foreach (char c in key)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                throw new ArgumentException("Cache keys must be alphanumeric.", nameof(key));
            }
        }

        return Path.Combine(_directory, key + ".txt");
    }
}

/// <summary>
/// Judge decorator that answers from an <see cref="IJudgeCache"/> when it can. Only responses that
/// contain valid JSON are stored, so a malformed answer is retried on the next run rather than
/// cached forever.
/// </summary>
public sealed class CachingJudge : ILlmJudge
{
    private readonly ILlmJudge _inner;
    private readonly IJudgeCache _cache;
    private readonly string _partition;

    /// <summary>Wraps <paramref name="inner"/> with <paramref name="cache"/>.</summary>
    /// <param name="inner">The judge to call on a cache miss.</param>
    /// <param name="cache">Where responses are stored.</param>
    /// <param name="partition">
    /// Included in every key, so responses from different judge models never mix. Use the model name.
    /// </param>
    public CachingJudge(ILlmJudge inner, IJudgeCache cache, string? partition = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _partition = partition ?? string.Empty;
    }

    /// <inheritdoc />
    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        string key = ComputeKey(_partition, systemPrompt, userPrompt);

        string? cached = await _cache.GetAsync(key, ct).ConfigureAwait(false);
        if (cached is not null)
        {
            UsageAccumulator.Current?.RecordCacheHit();
            RagEvalTelemetry.JudgeCacheHits.Add(1);
            return cached;
        }

        string response = await _inner.CompleteAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false);
        if (JudgeJson.ContainsValidJson(response))
        {
            await _cache.SetAsync(key, response, ct).ConfigureAwait(false);
        }

        return response;
    }

    /// <summary>The cache key for a prompt pair: a hex SHA-256 of the partition and both prompts.</summary>
    public static string ComputeKey(string partition, string systemPrompt, string userPrompt)
    {
        string material = string.Join('\u001f', "rageval-judge-v1", partition, systemPrompt, userPrompt);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
