using RagEval.Models;

namespace RagEval.Reporting;

/// <summary>Integration with GitHub Actions.</summary>
public static class RagEvalGitHub
{
    /// <summary>
    /// Appends a Markdown report to the job summary shown on the GitHub Actions run page (the file
    /// named by the <c>GITHUB_STEP_SUMMARY</c> environment variable). Does nothing and returns false
    /// when not running in GitHub Actions.
    /// </summary>
    /// <param name="results">The results to report.</param>
    /// <param name="options">Report options, for example a baseline comparison to include.</param>
    /// <param name="ct">Token used to cancel the write.</param>
    /// <returns>True when the summary was written.</returns>
    public static async Task<bool> WriteStepSummaryAsync(
        this IReadOnlyList<RagEvaluationResult> results,
        RagEvalReportOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(results);

        string? path = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        // Job summaries are capped at 1 MiB; keep the full-results table out of very large runs.
        options ??= new RagEvalReportOptions();
        if (results.Count > 200 && options.IncludeAllResults)
        {
            options = new RagEvalReportOptions
            {
                Title = options.Title,
                LowestScoringResults = options.LowestScoringResults,
                IncludeAllResults = false,
                Comparison = options.Comparison,
                LowerIsBetterMetrics = options.LowerIsBetterMetrics,
                TokenPricesPerMillion = options.TokenPricesPerMillion
            };
        }

        string markdown = RagEvalReport.ToMarkdown(results, options);
        await File.AppendAllTextAsync(path, markdown + Environment.NewLine, ct).ConfigureAwait(false);
        return true;
    }
}
