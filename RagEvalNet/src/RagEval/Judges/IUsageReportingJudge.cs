namespace RagEval.Judges;

/// <summary>
/// Optional interface for an <see cref="ILlmJudge"/> that can report the token usage of each
/// request. When the configured judge implements it, evaluation results carry input and output
/// token counts (<see cref="Models.RagEvaluationResult.Usage"/>), which feed cost estimates.
/// The built-in OpenAI, Azure OpenAI and Microsoft.Extensions.AI judges implement it.
/// </summary>
public interface IUsageReportingJudge : ILlmJudge
{
    /// <summary>Sends a system/user prompt pair to the judge and returns the completion text with its token usage.</summary>
    Task<JudgeCompletion> CompleteWithUsageAsync(string systemPrompt, string userPrompt, CancellationToken ct = default);
}

/// <summary>A judge completion and the tokens it consumed.</summary>
/// <param name="Text">The raw completion text.</param>
/// <param name="InputTokens">Prompt tokens, or null if the provider did not report them.</param>
/// <param name="OutputTokens">Completion tokens, or null if the provider did not report them.</param>
public sealed record JudgeCompletion(string Text, long? InputTokens = null, long? OutputTokens = null);
