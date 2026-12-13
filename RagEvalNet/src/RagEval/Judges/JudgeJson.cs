using System.Text.Json;
using RagEval.Prompts;

namespace RagEval.Judges;

/// <summary>
/// Tolerant parsing of judge responses. Models are told to reply with bare JSON, but many still
/// wrap it in a markdown code fence or add a sentence before or after it. <see cref="ExtractJson"/>
/// recovers the JSON payload from such responses so a formatting quirk does not turn into a
/// missing score.
/// </summary>
public static class JudgeJson
{
    /// <summary>The serializer options used to read judge responses: case-insensitive, lenient about trailing commas and numbers sent as strings.</summary>
    public static JsonSerializerOptions SerializerOptions { get; } = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
    };

    /// <summary>
    /// Returns the JSON object or array contained in <paramref name="response"/>: markdown code
    /// fences are removed and any text before the first <c>{</c>/<c>[</c> or after its matching
    /// closing bracket is dropped. Returns the trimmed input unchanged when no bracketed value is found.
    /// </summary>
    public static string ExtractJson(string? response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            return string.Empty;
        }

        string text = StripCodeFence(response.Trim());

        int start = text.IndexOfAny(['{', '[']);
        if (start < 0)
        {
            return text;
        }

        int end = FindMatchingBracket(text, start);
        return end < 0 ? text[start..] : text[start..(end + 1)];
    }

    /// <summary>
    /// Parses a judge response into <typeparamref name="T"/>, after <see cref="ExtractJson"/>.
    /// Returns false (and an error message) instead of throwing when the response is not valid JSON
    /// for the requested shape.
    /// </summary>
    public static bool TryDeserialize<T>(string? response, out T? value, out string? error)
        where T : class
    {
        string json = ExtractJson(response);
        if (json.Length == 0)
        {
            value = null;
            error = "The judge returned an empty response.";
            return false;
        }

        try
        {
            value = JsonSerializer.Deserialize<T>(json, SerializerOptions);
            error = value is null ? "The judge returned JSON null." : null;
            return value is not null;
        }
        catch (JsonException ex)
        {
            value = null;
            error = ex.Message;
            return false;
        }
        catch (NotSupportedException ex)
        {
            value = null;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>True when <paramref name="response"/> contains a parseable JSON value.</summary>
    public static bool ContainsValidJson(string? response)
    {
        string json = ExtractJson(response);
        if (json.Length == 0)
        {
            return false;
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string StripCodeFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            int fence = text.IndexOf("```", StringComparison.Ordinal);
            if (fence < 0)
            {
                return text;
            }

            text = text[fence..];
        }

        int firstNewline = text.IndexOf('\n');
        if (firstNewline < 0)
        {
            return text.Trim('`').Trim();
        }

        string body = text[(firstNewline + 1)..];
        int closing = body.IndexOf("```", StringComparison.Ordinal);
        return (closing < 0 ? body : body[..closing]).Trim();
    }

    private static int FindMatchingBracket(string text, int start)
    {
        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];

            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                case '[':
                    depth++;
                    break;
                case '}':
                case ']':
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }

                    break;
            }
        }

        return -1;
    }
}

/// <summary>Helpers for metric evaluators that ask the judge for a JSON answer.</summary>
public static class LlmJudgeExtensions
{
    /// <summary>
    /// Sends <paramref name="userPrompt"/> with the standard JSON-only system prompt and parses the
    /// response into <typeparamref name="T"/>. Parse failures are reported through
    /// <see cref="JudgeJsonResult{T}"/>; exceptions from the judge itself (network errors, rate
    /// limits after retries, cancellation) propagate to the caller.
    /// </summary>
    public static Task<JudgeJsonResult<T>> CompleteJsonAsync<T>(this ILlmJudge judge, string userPrompt, CancellationToken ct = default)
        where T : class =>
        judge.CompleteJsonAsync<T>(MetricPrompts.JsonOnlySystemPrompt, userPrompt, ct);

    /// <summary>As <see cref="CompleteJsonAsync{T}(ILlmJudge, string, CancellationToken)"/>, with a custom system prompt.</summary>
    public static async Task<JudgeJsonResult<T>> CompleteJsonAsync<T>(this ILlmJudge judge, string systemPrompt, string userPrompt, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(judge);

        string response = await judge.CompleteAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false);
        return JudgeJson.TryDeserialize(response, out T? value, out string? error)
            ? new JudgeJsonResult<T>(value, null, response)
            : new JudgeJsonResult<T>(null, error, response);
    }
}

/// <summary>The parsed result of a JSON judge call.</summary>
/// <param name="Value">The parsed value, or null when parsing failed.</param>
/// <param name="Error">Why parsing failed, or null on success.</param>
/// <param name="RawResponse">The raw text the judge returned.</param>
public sealed record JudgeJsonResult<T>(T? Value, string? Error, string RawResponse)
    where T : class
{
    /// <summary>True when the response was parsed successfully.</summary>
    public bool Success => Value is not null;
}
