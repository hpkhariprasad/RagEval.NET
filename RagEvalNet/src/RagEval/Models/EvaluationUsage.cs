using System.Text.Json.Serialization;

namespace RagEval.Models;

/// <summary>
/// Judge usage and timing recorded while evaluating one input (on <see cref="RagEvaluationResult.Usage"/>)
/// or a whole batch (on <see cref="RagEvaluationSummary.Usage"/>).
/// </summary>
public sealed class EvaluationUsage
{
    /// <summary>Judge requests sent to the model, retries included. Cache hits are not counted here.</summary>
    public int JudgeCalls { get; set; }

    /// <summary>Judge requests answered from the cache configured with <c>WithCache</c>, at no cost.</summary>
    public int CachedJudgeCalls { get; set; }

    /// <summary>Judge requests that failed (a retried request that eventually succeeded counts its failed attempts).</summary>
    public int FailedJudgeCalls { get; set; }

    /// <summary>Prompt tokens reported by the judge, or null when the judge does not report token usage.</summary>
    public long? InputTokens { get; set; }

    /// <summary>Completion tokens reported by the judge, or null when the judge does not report token usage.</summary>
    public long? OutputTokens { get; set; }

    /// <summary>Total tokens (input plus output), or null when the judge does not report token usage.</summary>
    [JsonIgnore]
    public long? TotalTokens => InputTokens is null && OutputTokens is null ? null : (InputTokens ?? 0) + (OutputTokens ?? 0);

    /// <summary>Wall-clock time spent evaluating, in milliseconds. For a batch, the sum over its results.</summary>
    public double DurationMs { get; set; }

    /// <summary>
    /// Estimates the judge cost from the token counts and the model's prices, given per million
    /// tokens in any currency. Returns null when the judge did not report token usage.
    /// </summary>
    /// <param name="inputPricePerMillionTokens">Price of one million input (prompt) tokens.</param>
    /// <param name="outputPricePerMillionTokens">Price of one million output (completion) tokens.</param>
    public decimal? EstimateCost(decimal inputPricePerMillionTokens, decimal outputPricePerMillionTokens)
    {
        if (InputTokens is null && OutputTokens is null)
        {
            return null;
        }

        return ((InputTokens ?? 0) * inputPricePerMillionTokens + (OutputTokens ?? 0) * outputPricePerMillionTokens) / 1_000_000m;
    }

    /// <summary>Adds the counts of several usage records together.</summary>
    public static EvaluationUsage Sum(IEnumerable<EvaluationUsage?> usages)
    {
        ArgumentNullException.ThrowIfNull(usages);

        var total = new EvaluationUsage();
        foreach (EvaluationUsage? usage in usages)
        {
            if (usage is null)
            {
                continue;
            }

            total.JudgeCalls += usage.JudgeCalls;
            total.CachedJudgeCalls += usage.CachedJudgeCalls;
            total.FailedJudgeCalls += usage.FailedJudgeCalls;
            total.DurationMs += usage.DurationMs;

            if (usage.InputTokens is not null)
            {
                total.InputTokens = (total.InputTokens ?? 0) + usage.InputTokens;
            }

            if (usage.OutputTokens is not null)
            {
                total.OutputTokens = (total.OutputTokens ?? 0) + usage.OutputTokens;
            }
        }

        return total;
    }
}
