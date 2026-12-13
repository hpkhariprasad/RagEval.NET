using RagEval.Datasets;
using RagEval.Judges;
using RagEval.Prompts;

namespace RagEval.Generation;

/// <summary>Options for <see cref="RagTestsetGenerator"/>.</summary>
public sealed class RagTestsetGeneratorOptions
{
    /// <summary>Question/answer pairs to request per chunk. Defaults to 2.</summary>
    public int QuestionsPerChunk { get; init; } = 2;

    /// <summary>How many chunks are processed at once. Defaults to 3.</summary>
    public int MaxConcurrency { get; init; } = 3;

    /// <summary>Chunks shorter than this many characters are skipped. Defaults to 200.</summary>
    public int MinChunkLength { get; init; } = 200;

    /// <summary>Target chunk size in characters when splitting whole documents. Defaults to 2000.</summary>
    public int ChunkSize { get; init; } = 2000;

    /// <summary>Characters of overlap between consecutive chunks when splitting documents. Defaults to 200.</summary>
    public int ChunkOverlap { get; init; } = 200;

    /// <summary>Stop once this many test cases exist, or null for no limit.</summary>
    public int? MaxTestCases { get; init; }
}

/// <summary>
/// Generates a starter evaluation dataset from your own documents: an LLM writes questions that
/// each passage answers, with reference answers, so ground-truth metrics can be used without
/// hand-labelling. Review the output before relying on it; generated questions are a starting
/// point, not a substitute for real user questions.
/// </summary>
public sealed class RagTestsetGenerator
{
    private readonly ILlmJudge _llm;
    private readonly RagTestsetGeneratorOptions _options;

    /// <summary>Creates a generator.</summary>
    /// <param name="llm">
    /// The model that writes the questions. <see cref="RagEvaluator.Judge"/> reuses an evaluator's judge
    /// with its retries and cache; otherwise wrap the judge in <see cref="RetryingJudge"/>.
    /// </param>
    /// <param name="options">Generation options.</param>
    public RagTestsetGenerator(ILlmJudge llm, RagTestsetGeneratorOptions? options = null)
    {
        _llm = llm ?? throw new ArgumentNullException(nameof(llm));
        _options = options ?? new RagTestsetGeneratorOptions();

        if (_options.QuestionsPerChunk < 1 || _options.MaxConcurrency < 1 || _options.ChunkSize < 1 || _options.ChunkOverlap < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "QuestionsPerChunk, MaxConcurrency and ChunkSize must be at least 1, and ChunkOverlap cannot be negative.");
        }
    }

    /// <summary>
    /// Writes questions for each chunk. Each test case gets the chunk as its
    /// <see cref="RagTestCase.ReferenceContexts"/> and metadata <c>chunkIndex</c>. Chunks whose
    /// response cannot be parsed are skipped. Duplicate questions are dropped.
    /// </summary>
    public async Task<IReadOnlyList<RagTestCase>> GenerateAsync(IEnumerable<string> chunks, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        List<(string Chunk, int Index)> eligible = chunks
            .Select((chunk, index) => (Chunk: chunk?.Trim() ?? string.Empty, Index: index))
            .Where(c => c.Chunk.Length >= _options.MinChunkLength)
            .ToList();

        using SemaphoreSlim limiter = new(_options.MaxConcurrency, _options.MaxConcurrency);
        List<RagTestCase>[] perChunk = await Task.WhenAll(eligible.Select(async c =>
        {
            await limiter.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await GenerateForChunkAsync(c.Chunk, c.Index, ct).ConfigureAwait(false);
            }
            finally
            {
                limiter.Release();
            }
        })).ConfigureAwait(false);

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<RagTestCase> cases = [];
        foreach (RagTestCase testCase in perChunk.SelectMany(c => c))
        {
            if (_options.MaxTestCases is int max && cases.Count >= max)
            {
                break;
            }

            if (seen.Add(testCase.Question.Trim()))
            {
                cases.Add(testCase);
            }
        }

        return cases;
    }

    /// <summary>Splits whole documents into chunks (see <see cref="SplitIntoChunks"/>) and generates questions for them.</summary>
    /// <param name="documents">Document texts, optionally keyed by a source name recorded in each case's metadata.</param>
    /// <param name="ct">Token used to cancel generation.</param>
    public async Task<IReadOnlyList<RagTestCase>> GenerateFromDocumentsAsync(
        IEnumerable<KeyValuePair<string, string>> documents, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(documents);

        List<(string Source, string Chunk)> chunks = documents
            .SelectMany(d => SplitIntoChunks(d.Value, _options.ChunkSize, _options.ChunkOverlap).Select(chunk => (d.Key, chunk)))
            .ToList();

        IReadOnlyList<RagTestCase> cases = await GenerateAsync(chunks.Select(c => c.Chunk), ct).ConfigureAwait(false);

        return cases.Select(c =>
        {
            int index = int.Parse(c.Metadata!["chunkIndex"], System.Globalization.CultureInfo.InvariantCulture);
            Dictionary<string, string> metadata = new(c.Metadata) { ["source"] = chunks[index].Source };
            return new RagTestCase
            {
                Question = c.Question,
                GroundTruth = c.GroundTruth,
                ReferenceContexts = c.ReferenceContexts,
                Metadata = metadata
            };
        }).ToList();
    }

    /// <summary>
    /// Splits text into chunks of about <paramref name="chunkSize"/> characters, preferring paragraph
    /// and then sentence boundaries, with <paramref name="overlap"/> characters carried into the next chunk.
    /// </summary>
    public static IReadOnlyList<string> SplitIntoChunks(string text, int chunkSize = 2000, int overlap = 200)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (chunkSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize), chunkSize, "Chunk size must be at least 1.");
        }

        overlap = Math.Clamp(overlap, 0, chunkSize / 2);
        string normalized = text.Replace("\r\n", "\n").Trim();
        List<string> chunks = [];
        int start = 0;

        while (start < normalized.Length)
        {
            int end = Math.Min(start + chunkSize, normalized.Length);
            if (end < normalized.Length)
            {
                int window = end - start;
                int paragraph = normalized.LastIndexOf("\n\n", end - 1, window, StringComparison.Ordinal);
                int sentence = LastSentenceEnd(normalized, start, end);
                if (paragraph > start + chunkSize / 2)
                {
                    end = paragraph;
                }
                else if (sentence > start + chunkSize / 2)
                {
                    end = sentence;
                }
            }

            string chunk = normalized[start..end].Trim();
            if (chunk.Length > 0)
            {
                chunks.Add(chunk);
            }

            if (end >= normalized.Length)
            {
                break;
            }

            start = Math.Max(end - overlap, start + 1);
        }

        return chunks;
    }

    private static int LastSentenceEnd(string text, int start, int end)
    {
        for (int i = end - 1; i > start; i--)
        {
            if ((text[i] == ' ' || text[i] == '\n') && (text[i - 1] == '.' || text[i - 1] == '?' || text[i - 1] == '!'))
            {
                return i;
            }
        }

        return -1;
    }

    private async Task<List<RagTestCase>> GenerateForChunkAsync(string chunk, int index, CancellationToken ct)
    {
        string prompt = string.Format(MetricPrompts.TestsetGeneration, _options.QuestionsPerChunk, chunk);
        JudgeJsonResult<PairsResponse> response = await _llm.CompleteJsonAsync<PairsResponse>(prompt, ct).ConfigureAwait(false);
        if (!response.Success)
        {
            return [];
        }

        return (response.Value!.Pairs ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p.Question) && !string.IsNullOrWhiteSpace(p.Answer))
            .Take(_options.QuestionsPerChunk)
            .Select(p => new RagTestCase
            {
                Question = p.Question!.Trim(),
                GroundTruth = p.Answer!.Trim(),
                ReferenceContexts = [chunk],
                Metadata = new Dictionary<string, string> { ["chunkIndex"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            })
            .ToList();
    }

    private sealed record PairsResponse(List<Pair>? Pairs);

    private sealed record Pair(string? Question, string? Answer);
}
