using System.Text.Encodings.Web;
using System.Text.Json;
using RagEval.Judges;
using RagEval.Prompts;

namespace RagEval.Metrics;

/// <summary>Shared judge calls for claim-based metrics: claim extraction and batched claim verification.</summary>
internal static class ClaimClassifier
{
    private static readonly JsonSerializerOptions ArrayOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static async Task<(List<string>? Claims, string? Error)> ExtractAsync(
        ILlmJudge judge, string promptTemplate, string text, CancellationToken ct)
    {
        JudgeJsonResult<ClaimsResponse> extraction = await judge.CompleteJsonAsync<ClaimsResponse>(
            string.Format(promptTemplate, text), ct).ConfigureAwait(false);

        return extraction.Success
            ? ((extraction.Value!.Claims ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).ToList(), null)
            : (null, $"Failed to parse claim extraction response: {extraction.Error}");
    }

    /// <summary>
    /// Asks, in a single judge call, which of <paramref name="claims"/> the reference supports.
    /// Returns one flag per claim, in order, or an error when the judge's verdicts do not line up.
    /// </summary>
    public static async Task<(List<ClaimVerdict>? Verdicts, string? Error)> ClassifyAsync(
        ILlmJudge judge, IReadOnlyList<string> claims, string reference, CancellationToken ct)
    {
        if (claims.Count == 0)
        {
            return ([], null);
        }

        string prompt = string.Format(MetricPrompts.ClaimsSupportedByReference, ToJsonArray(claims), reference);
        JudgeJsonResult<VerdictsResponse> response = await judge.CompleteJsonAsync<VerdictsResponse>(prompt, ct).ConfigureAwait(false);
        if (!response.Success)
        {
            return (null, $"Failed to parse claim verdicts: {response.Error}");
        }

        List<VerdictItem> items = response.Value!.Verdicts ?? [];
        if (items.Count != claims.Count)
        {
            return (null, $"The judge returned {items.Count} verdict(s) for {claims.Count} claim(s).");
        }

        return (claims.Select((claim, i) => new ClaimVerdict(claim, items[i].Supported, items[i].Reason)).ToList(), null);
    }

    public static string ToJsonArray(IReadOnlyList<string> values) => JsonSerializer.Serialize(values, ArrayOptions);

    internal sealed record ClaimVerdict(string Claim, bool Supported, string? Reason);

    private sealed record ClaimsResponse(List<string>? Claims);

    private sealed record VerdictsResponse(List<VerdictItem>? Verdicts);

    private sealed record VerdictItem(string? Claim, bool Supported, string? Reason);
}
