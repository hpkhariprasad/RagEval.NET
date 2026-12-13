using System.ClientModel;
using OpenAI;
using OpenAI.Chat;

namespace RagEval.Judges;

/// <summary>
/// <see cref="ILlmJudge"/> implementation backed by the standard OpenAI API, or any server that
/// exposes an OpenAI-compatible chat completions endpoint (for example Ollama, vLLM or LM Studio).
/// </summary>
public sealed class OpenAIJudge : IUsageReportingJudge
{
    private readonly ChatClient _chatClient;

    /// <summary>
    /// Creates a judge that calls the OpenAI chat completions API.
    /// </summary>
    /// <param name="apiKey">The OpenAI API key.</param>
    /// <param name="model">The model to use as the judge, e.g. "gpt-4o".</param>
    public OpenAIJudge(string apiKey, string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        OpenAIClient client = new(apiKey);
        _chatClient = client.GetChatClient(model);
    }

    /// <summary>
    /// Creates a judge that calls an OpenAI-compatible chat completions endpoint.
    /// </summary>
    /// <param name="apiKey">The API key. Servers that need none (such as a local Ollama) accept any non-empty value.</param>
    /// <param name="model">The model to use as the judge.</param>
    /// <param name="endpoint">The base URL of the API, e.g. http://localhost:11434/v1.</param>
    public OpenAIJudge(string apiKey, string model, Uri endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(endpoint);

        OpenAIClient client = new(new ApiKeyCredential(apiKey), new OpenAIClientOptions { Endpoint = endpoint });
        _chatClient = client.GetChatClient(model);
    }

    /// <inheritdoc />
    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default) =>
        (await CompleteWithUsageAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false)).Text;

    /// <inheritdoc />
    public async Task<JudgeCompletion> CompleteWithUsageAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        List<ChatMessage> messages =
        [
            new SystemChatMessage(systemPrompt),
            new UserChatMessage(userPrompt)
        ];

        ChatCompletion completion = await _chatClient.CompleteChatAsync(messages, cancellationToken: ct).ConfigureAwait(false);
        return OpenAIChatHelper.ToJudgeCompletion(completion);
    }
}

internal static class OpenAIChatHelper
{
    public static JudgeCompletion ToJudgeCompletion(ChatCompletion completion)
    {
        string text = completion.Content.Count > 0 ? completion.Content[0].Text : string.Empty;
        ChatTokenUsage? usage = completion.Usage;
        return usage is null
            ? new JudgeCompletion(text)
            : new JudgeCompletion(text, usage.InputTokenCount, usage.OutputTokenCount);
    }
}
