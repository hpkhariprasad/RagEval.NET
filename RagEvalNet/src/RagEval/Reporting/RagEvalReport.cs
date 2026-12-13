using System.Globalization;
using System.Net;
using System.Text;
using RagEval.Comparison;
using RagEval.Metrics;
using RagEval.Models;

namespace RagEval.Reporting;

/// <summary>Options for <see cref="RagEvalReport"/>.</summary>
public sealed class RagEvalReportOptions
{
    /// <summary>The report heading. Defaults to "RAG evaluation report".</summary>
    public string Title { get; init; } = "RAG evaluation report";

    /// <summary>How many of the lowest-scoring results to list with their reasoning. Defaults to 10; 0 hides the section.</summary>
    public int LowestScoringResults { get; init; } = 10;

    /// <summary>Whether to include a table of every result's scores. Defaults to true.</summary>
    public bool IncludeAllResults { get; init; } = true;

    /// <summary>A comparison with a baseline run to include, if any.</summary>
    public RagEvalComparison? Comparison { get; init; }

    /// <summary>Metrics where lower is better, used to rank the lowest-scoring results. Defaults to the built-in ones.</summary>
    public IReadOnlySet<string> LowerIsBetterMetrics { get; init; } = MetricNames.LowerIsBetter;

    /// <summary>Optional per-million-token prices used to show an estimated cost: (input, output).</summary>
    public (decimal Input, decimal Output)? TokenPricesPerMillion { get; init; }
}

/// <summary>Builds human-readable Markdown and HTML reports from evaluation results.</summary>
public static class RagEvalReport
{
    /// <summary>Builds a Markdown report: summary, usage, an optional baseline comparison, the weakest results and all scores.</summary>
    public static string ToMarkdown(IReadOnlyList<RagEvaluationResult> results, RagEvalReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        options ??= new RagEvalReportOptions();

        RagEvaluationSummary summary = results.GetSummary();
        IReadOnlyList<string> metrics = results.MetricNamesInOrder();
        StringBuilder md = new();

        md.AppendLine($"# {options.Title}");
        md.AppendLine();
        md.Append($"{results.Count} result(s) evaluated");
        if (summary.ResultsWithErrors > 0)
        {
            md.Append($" · ⚠️ {summary.ResultsWithErrors} with judge errors");
        }

        md.AppendLine(".");
        md.AppendLine();

        md.AppendLine("## Summary");
        md.AppendLine();
        md.AppendLine("| Metric | Average | Min | Max | Scored |");
        md.AppendLine("|---|---:|---:|---:|---:|");
        foreach (MetricStats stats in metrics.Select(m => MetricStats.Compute(m, results, options.LowerIsBetterMetrics)))
        {
            md.AppendLine($"| {stats.Name}{(stats.LowerIsBetter ? " ↓" : string.Empty)} | {F(stats.Average)} | {F(stats.Min)} | {F(stats.Max)} | {stats.Scored}/{results.Count} |");
        }

        if (options.LowerIsBetterMetrics.Overlaps(metrics))
        {
            md.AppendLine();
            md.AppendLine("↓ lower is better.");
        }

        AppendUsageMarkdown(md, summary.Usage, options);

        if (options.Comparison is not null)
        {
            md.AppendLine();
            md.Append(options.Comparison.ToMarkdown());
        }

        List<(int Index, RagEvaluationResult Result, double Quality)> weakest = RankWeakest(results, metrics, options);
        if (weakest.Count > 0)
        {
            md.AppendLine();
            md.AppendLine($"## Lowest-scoring results");
            md.AppendLine();
            foreach ((int index, RagEvaluationResult result, _) in weakest)
            {
                md.AppendLine($"<details><summary>#{index + 1}: {WebUtility.HtmlEncode(Truncate(result.Input.Question, 100))} — {ScoresInline(result, metrics)}</summary>");
                md.AppendLine();
                md.AppendLine($"**Question:** {Inline(result.Input.Question)}");
                md.AppendLine();
                md.AppendLine($"**Answer:** {Inline(result.Input.Answer)}");
                md.AppendLine();
                if (!string.IsNullOrWhiteSpace(result.Input.GroundTruth))
                {
                    md.AppendLine($"**Ground truth:** {Inline(result.Input.GroundTruth)}");
                    md.AppendLine();
                }

                foreach (string metric in metrics.Where(result.Scores.ContainsKey))
                {
                    string reasoning = result.Reasoning.TryGetValue(metric, out string? r) ? r : string.Empty;
                    string error = result.Errors.TryGetValue(metric, out string? e) ? $" ⚠️ judge error: {Inline(e)}" : string.Empty;
                    md.AppendLine($"- **{metric}** {F(result.Score(metric))}: {Inline(reasoning)}{error}");
                }

                md.AppendLine();
                md.AppendLine("</details>");
            }
        }

        if (options.IncludeAllResults && results.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## All results");
            md.AppendLine();
            md.AppendLine("| # | Question | " + string.Join(" | ", metrics) + " |");
            md.AppendLine("|---:|---|" + string.Concat(metrics.Select(_ => "---:|")));
            for (int i = 0; i < results.Count; i++)
            {
                RagEvaluationResult result = results[i];
                IEnumerable<string> cells = metrics.Select(m => result.Errors.ContainsKey(m) ? "⚠️" : F(result.Score(m)));
                md.AppendLine($"| {i + 1} | {RagEvalComparison.MarkdownCell(Truncate(result.Input.Question, 80))} | {string.Join(" | ", cells)} |");
            }
        }

        return md.ToString();
    }

    /// <summary>Builds a self-contained HTML report (inline styles, light and dark themes) with the same content as <see cref="ToMarkdown"/>.</summary>
    public static string ToHtml(IReadOnlyList<RagEvaluationResult> results, RagEvalReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        options ??= new RagEvalReportOptions();

        RagEvaluationSummary summary = results.GetSummary();
        IReadOnlyList<string> metrics = results.MetricNamesInOrder();
        StringBuilder html = new();

        html.AppendLine("<!doctype html>");
        html.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        html.AppendLine($"<title>{E(options.Title)}</title>");
        html.AppendLine("<style>");
        html.AppendLine(Css);
        html.AppendLine("</style></head><body><main>");
        html.AppendLine($"<h1>{E(options.Title)}</h1>");
        html.Append($"<p class=\"muted\">{results.Count} result(s) evaluated");
        if (summary.ResultsWithErrors > 0)
        {
            html.Append($" · <span class=\"warn\">{summary.ResultsWithErrors} with judge errors</span>");
        }

        html.AppendLine("</p>");

        html.AppendLine("<h2>Summary</h2><div class=\"cards\">");
        foreach (MetricStats stats in metrics.Select(m => MetricStats.Compute(m, results, options.LowerIsBetterMetrics)))
        {
            html.AppendLine($"<div class=\"card\"><div class=\"label\">{E(stats.Name)}{(stats.LowerIsBetter ? " <span class=\"muted\">(lower is better)</span>" : string.Empty)}</div>" +
                            $"<div class=\"value {Band(stats.Average, stats.LowerIsBetter)}\">{F(stats.Average)}</div>" +
                            $"<div class=\"muted\">min {F(stats.Min)} · max {F(stats.Max)} · {stats.Scored}/{results.Count} scored</div></div>");
        }

        html.AppendLine("</div>");

        if (summary.Usage is { } usage)
        {
            html.AppendLine("<h2>Judge usage</h2><table><tbody>");
            html.AppendLine($"<tr><th>Judge calls</th><td>{usage.JudgeCalls}</td></tr>");
            html.AppendLine($"<tr><th>Cache hits</th><td>{usage.CachedJudgeCalls}</td></tr>");
            html.AppendLine($"<tr><th>Failed calls</th><td>{usage.FailedJudgeCalls}</td></tr>");
            html.AppendLine($"<tr><th>Input tokens</th><td>{N(usage.InputTokens)}</td></tr>");
            html.AppendLine($"<tr><th>Output tokens</th><td>{N(usage.OutputTokens)}</td></tr>");
            if (options.TokenPricesPerMillion is { } prices && usage.EstimateCost(prices.Input, prices.Output) is decimal cost)
            {
                html.AppendLine($"<tr><th>Estimated cost</th><td>{cost.ToString("0.####", CultureInfo.InvariantCulture)}</td></tr>");
            }

            html.AppendLine("</tbody></table>");
        }

        if (options.Comparison is { } comparison)
        {
            html.AppendLine("<h2>Comparison with baseline</h2>");
            html.AppendLine(comparison.Regressions.Count == 0
                ? $"<p class=\"good\">No regression ({comparison.MatchedQuestions} question(s) matched to the baseline).</p>"
                : $"<p class=\"bad\">{comparison.Regressions.Count} metric(s) regressed by more than the allowed drop.</p>");
            html.AppendLine("<div class=\"scroll\"><table><thead><tr><th>Metric</th><th class=\"num\">Baseline</th><th class=\"num\">Current</th><th class=\"num\">Change</th><th>Status</th></tr></thead><tbody>");
            foreach (MetricComparison metric in comparison.Metrics)
            {
                string status = metric.Regressed ? "<span class=\"bad\">regressed</span>" : metric.Improved ? "<span class=\"good\">improved</span>" : "ok";
                string delta = metric.Delta is null ? "N/A" : metric.Delta.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
                html.AppendLine($"<tr><td>{E(metric.Metric)}</td><td class=\"num\">{F(metric.Baseline)}</td><td class=\"num\">{F(metric.Current)}</td><td class=\"num\">{delta}</td><td>{status}</td></tr>");
            }

            html.AppendLine("</tbody></table></div>");
        }

        List<(int Index, RagEvaluationResult Result, double Quality)> weakest = RankWeakest(results, metrics, options);
        if (weakest.Count > 0)
        {
            html.AppendLine("<h2>Lowest-scoring results</h2>");
            foreach ((int index, RagEvaluationResult result, _) in weakest)
            {
                html.AppendLine($"<details><summary><b>#{index + 1}</b> {E(Truncate(result.Input.Question, 120))}</summary><div class=\"detail\">");
                html.AppendLine($"<p><b>Answer</b><br>{E(result.Input.Answer)}</p>");
                if (!string.IsNullOrWhiteSpace(result.Input.GroundTruth))
                {
                    html.AppendLine($"<p><b>Ground truth</b><br>{E(result.Input.GroundTruth)}</p>");
                }

                html.AppendLine("<ul>");
                foreach (string metric in metrics.Where(result.Scores.ContainsKey))
                {
                    double? score = result.Score(metric);
                    string reasoning = result.Reasoning.TryGetValue(metric, out string? r) ? r : string.Empty;
                    string error = result.Errors.TryGetValue(metric, out string? e) ? $" <span class=\"warn\">judge error: {E(e)}</span>" : string.Empty;
                    html.AppendLine($"<li><b>{E(metric)}</b> <span class=\"{Band(score, options.LowerIsBetterMetrics.Contains(metric))}\">{F(score)}</span> — {E(reasoning)}{error}</li>");
                }

                html.AppendLine("</ul></div></details>");
            }
        }

        if (options.IncludeAllResults && results.Count > 0)
        {
            html.AppendLine("<h2>All results</h2><div class=\"scroll\"><table><thead><tr><th class=\"num\">#</th><th>Question</th>");
            foreach (string metric in metrics)
            {
                html.Append($"<th class=\"num\">{E(metric)}</th>");
            }

            html.AppendLine("</tr></thead><tbody>");
            for (int i = 0; i < results.Count; i++)
            {
                RagEvaluationResult result = results[i];
                html.Append($"<tr><td class=\"num\">{i + 1}</td><td>{E(Truncate(result.Input.Question, 100))}</td>");
                foreach (string metric in metrics)
                {
                    double? score = result.Score(metric);
                    html.Append(result.Errors.ContainsKey(metric)
                        ? "<td class=\"num warn\" title=\"judge error\">error</td>"
                        : $"<td class=\"num {Band(score, options.LowerIsBetterMetrics.Contains(metric))}\">{F(score)}</td>");
                }

                html.AppendLine("</tr>");
            }

            html.AppendLine("</tbody></table></div>");
        }

        html.AppendLine($"<p class=\"muted\">Generated {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC by RagEval.NET.</p>");
        html.AppendLine("</main></body></html>");
        return html.ToString();
    }

    private static void AppendUsageMarkdown(StringBuilder md, EvaluationUsage? usage, RagEvalReportOptions options)
    {
        if (usage is null)
        {
            return;
        }

        md.AppendLine();
        md.AppendLine("## Judge usage");
        md.AppendLine();
        md.AppendLine("| Judge calls | Cache hits | Failed calls | Input tokens | Output tokens |" +
                      (options.TokenPricesPerMillion is null ? string.Empty : " Estimated cost |"));
        md.AppendLine("|---:|---:|---:|---:|---:|" + (options.TokenPricesPerMillion is null ? string.Empty : "---:|"));
        string cost = string.Empty;
        if (options.TokenPricesPerMillion is { } prices)
        {
            decimal? estimate = usage.EstimateCost(prices.Input, prices.Output);
            cost = $" {(estimate is null ? "N/A" : estimate.Value.ToString("0.####", CultureInfo.InvariantCulture))} |";
        }

        md.AppendLine($"| {usage.JudgeCalls} | {usage.CachedJudgeCalls} | {usage.FailedJudgeCalls} | {N(usage.InputTokens)} | {N(usage.OutputTokens)} |{cost}");
    }

    private static List<(int Index, RagEvaluationResult Result, double Quality)> RankWeakest(
        IReadOnlyList<RagEvaluationResult> results, IReadOnlyList<string> metrics, RagEvalReportOptions options)
    {
        if (options.LowestScoringResults <= 0)
        {
            return [];
        }

        // Quality = mean of scores oriented so higher is better; unscored metrics and judge errors count as 0.
        return results
            .Select((result, index) =>
            {
                List<double> oriented = metrics
                    .Where(result.Scores.ContainsKey)
                    .Select(m => result.Score(m) is double s ? (options.LowerIsBetterMetrics.Contains(m) ? 1.0 - s : s) : 0.0)
                    .ToList();
                return (Index: index, Result: result, Quality: oriented.Count == 0 ? 1.0 : oriented.Average());
            })
            .Where(x => x.Quality < 1.0 - 1e-9 || x.Result.Errors.Count > 0)
            .OrderBy(x => x.Quality)
            .ThenBy(x => x.Index)
            .Take(options.LowestScoringResults)
            .ToList();
    }

    private static string ScoresInline(RagEvaluationResult result, IReadOnlyList<string> metrics) =>
        string.Join(", ", metrics.Where(result.Scores.ContainsKey).Select(m => $"{m} {F(result.Score(m))}"));

    private static string Band(double? score, bool lowerIsBetter)
    {
        if (score is null)
        {
            return "na";
        }

        double quality = lowerIsBetter ? 1.0 - score.Value : score.Value;
        return quality >= 0.8 ? "good" : quality >= 0.5 ? "mid" : "bad";
    }

    private static string F(double? value) => RagEvalComparison.Format(value);

    private static string N(long? value) => value?.ToString("N0", CultureInfo.InvariantCulture) ?? "N/A";

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static string Inline(string value) => RagEvalComparison.MarkdownCell(value);

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private sealed record MetricStats(string Name, double? Average, double? Min, double? Max, int Scored, bool LowerIsBetter)
    {
        public static MetricStats Compute(string name, IReadOnlyList<RagEvaluationResult> results, IReadOnlySet<string> lowerIsBetter)
        {
            List<double> scores = results.Select(r => r.Score(name)).Where(s => s.HasValue).Select(s => s!.Value).ToList();
            return scores.Count == 0
                ? new MetricStats(name, null, null, null, 0, lowerIsBetter.Contains(name))
                : new MetricStats(name, scores.Average(), scores.Min(), scores.Max(), scores.Count, lowerIsBetter.Contains(name));
        }
    }

    private const string Css = """
        :root { --bg: #ffffff; --fg: #1f2328; --muted: #656d76; --border: #d0d7de; --card: #f6f8fa;
                --good: #1a7f37; --mid: #9a6700; --bad: #cf222e; }
        @media (prefers-color-scheme: dark) {
          :root { --bg: #0d1117; --fg: #e6edf3; --muted: #8d96a0; --border: #30363d; --card: #161b22;
                  --good: #3fb950; --mid: #d29922; --bad: #f85149; }
        }
        * { box-sizing: border-box; }
        body { margin: 0; background: var(--bg); color: var(--fg);
               font: 15px/1.5 -apple-system, BlinkMacSystemFont, "Segoe UI", Helvetica, Arial, sans-serif; }
        main { max-width: 1100px; margin: 0 auto; padding: 24px 16px 48px; }
        h1 { font-size: 1.6rem; margin: 0 0 4px; } h2 { font-size: 1.15rem; margin: 32px 0 12px; }
        .muted { color: var(--muted); font-size: .85rem; }
        .cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); gap: 12px; }
        .card { background: var(--card); border: 1px solid var(--border); border-radius: 8px; padding: 12px 14px; }
        .card .label { font-weight: 600; } .card .value { font-size: 1.8rem; font-weight: 600; font-variant-numeric: tabular-nums; }
        table { border-collapse: collapse; width: 100%; font-variant-numeric: tabular-nums; }
        th, td { border-bottom: 1px solid var(--border); padding: 6px 8px; text-align: left; vertical-align: top; }
        th { font-weight: 600; } .num { text-align: right; white-space: nowrap; }
        .scroll { overflow-x: auto; }
        .good { color: var(--good); } .mid { color: var(--mid); } .bad { color: var(--bad); } .warn { color: var(--mid); } .na { color: var(--muted); }
        details { border: 1px solid var(--border); border-radius: 8px; padding: 8px 12px; margin: 8px 0; background: var(--card); }
        summary { cursor: pointer; } .detail { padding-top: 8px; overflow-wrap: anywhere; }
        """;
}
