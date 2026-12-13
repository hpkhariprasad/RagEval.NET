using System.Globalization;
using System.Text;
using RagEval.Exceptions;
using RagEval.Metrics;
using RagEval.Models;

namespace RagEval.Comparison;

/// <summary>Options for comparing a run against a baseline with <see cref="RagEvalBaseline"/>.</summary>
public sealed class RagEvalComparisonOptions
{
    /// <summary>
    /// The largest drop in a metric's batch average that is tolerated before it counts as a
    /// regression (an increase, for lower-is-better metrics). Defaults to 0.05.
    /// </summary>
    public double MaxDrop { get; init; } = 0.05;

    /// <summary>Per-metric overrides of <see cref="MaxDrop"/>, keyed by metric name.</summary>
    public IReadOnlyDictionary<string, double> MaxDropByMetric { get; init; } = new Dictionary<string, double>();

    /// <summary>
    /// Metrics where a lower score is better. Defaults to the built-in ones
    /// (<see cref="MetricNames.LowerIsBetter"/>); add custom lower-is-better metrics here.
    /// </summary>
    public IReadOnlySet<string> LowerIsBetterMetrics { get; init; } = MetricNames.LowerIsBetter;

    /// <summary>
    /// How far a single question's score must move the wrong way to be listed in
    /// <see cref="RagEvalComparison.QuestionRegressions"/>. Defaults to 0.2.
    /// </summary>
    public double QuestionMaxDrop { get; init; } = 0.2;

    /// <summary>
    /// When true, a per-question regression also fails <see cref="RagEvalComparison.AssertNoRegression"/>.
    /// Defaults to false: individual LLM-judged scores are noisy, so only batch averages gate by default.
    /// </summary>
    public bool FailOnQuestionRegression { get; init; }

    internal double MaxDropFor(string metric) =>
        MaxDropByMetric.TryGetValue(metric, out double drop) ? drop : MaxDrop;
}

/// <summary>How one metric's batch average moved between the baseline and the current run.</summary>
/// <param name="Metric">The metric name.</param>
/// <param name="Baseline">The baseline average, or null if the baseline did not score it.</param>
/// <param name="Current">The current average, or null if the current run did not score it.</param>
/// <param name="LowerIsBetter">True when a lower score is better for this metric.</param>
/// <param name="MaxDrop">The tolerated movement in the wrong direction.</param>
public sealed record MetricComparison(string Metric, double? Baseline, double? Current, bool LowerIsBetter, double MaxDrop)
{
    /// <summary>Current minus baseline, or null when either is missing.</summary>
    public double? Delta => Baseline is null || Current is null ? null : Current - Baseline;

    /// <summary>
    /// True when the metric got worse by more than <see cref="MaxDrop"/>, or the baseline scored
    /// it and the current run did not.
    /// </summary>
    public bool Regressed => Baseline is not null && (Current is null || (LowerIsBetter
        ? Delta > MaxDrop + RagEvalComparison.Epsilon
        : Delta < -MaxDrop - RagEvalComparison.Epsilon));

    /// <summary>True when the metric got better by more than <see cref="MaxDrop"/>.</summary>
    public bool Improved => Delta is double delta && (LowerIsBetter
        ? delta < -MaxDrop - RagEvalComparison.Epsilon
        : delta > MaxDrop + RagEvalComparison.Epsilon);
}

/// <summary>One question whose score for a metric moved the wrong way by more than <see cref="RagEvalComparisonOptions.QuestionMaxDrop"/>.</summary>
/// <param name="Question">The question, used to match results between runs.</param>
/// <param name="Metric">The metric name.</param>
/// <param name="Baseline">The baseline score.</param>
/// <param name="Current">The current score, or null if it could not be scored.</param>
public sealed record QuestionRegression(string Question, string Metric, double Baseline, double? Current);

/// <summary>
/// The result of comparing an evaluation run against a baseline run: per-metric movement of the
/// batch averages and the individual questions that got noticeably worse.
/// </summary>
public sealed class RagEvalComparison
{
    internal const double Epsilon = 1e-9;

    internal RagEvalComparison(
        IReadOnlyList<MetricComparison> metrics,
        IReadOnlyList<QuestionRegression> questionRegressions,
        int matchedQuestions,
        int baselineCount,
        int currentCount,
        RagEvalComparisonOptions options)
    {
        Metrics = metrics;
        QuestionRegressions = questionRegressions;
        MatchedQuestions = matchedQuestions;
        BaselineCount = baselineCount;
        CurrentCount = currentCount;
        Options = options;
    }

    /// <summary>Every metric present in either run, built-ins first.</summary>
    public IReadOnlyList<MetricComparison> Metrics { get; }

    /// <summary>Individual questions whose score moved the wrong way by more than <see cref="RagEvalComparisonOptions.QuestionMaxDrop"/>.</summary>
    public IReadOnlyList<QuestionRegression> QuestionRegressions { get; }

    /// <summary>How many questions appear in both runs.</summary>
    public int MatchedQuestions { get; }

    /// <summary>Number of results in the baseline.</summary>
    public int BaselineCount { get; }

    /// <summary>Number of results in the current run.</summary>
    public int CurrentCount { get; }

    /// <summary>The options the comparison was made with.</summary>
    public RagEvalComparisonOptions Options { get; }

    /// <summary>The metrics that regressed.</summary>
    public IReadOnlyList<MetricComparison> Regressions => Metrics.Where(m => m.Regressed).ToList();

    /// <summary>
    /// True when any metric regressed, or (with <see cref="RagEvalComparisonOptions.FailOnQuestionRegression"/>)
    /// any question did.
    /// </summary>
    public bool HasRegression =>
        Metrics.Any(m => m.Regressed) || (Options.FailOnQuestionRegression && QuestionRegressions.Count > 0);

    /// <summary>Throws <see cref="RagEvalRegressionException"/> when <see cref="HasRegression"/> is true.</summary>
    /// <returns>This comparison, for chaining.</returns>
    public RagEvalComparison AssertNoRegression()
    {
        if (HasRegression)
        {
            throw new RagEvalRegressionException(this);
        }

        return this;
    }

    /// <summary>A plain-text report suited to CI logs.</summary>
    public string ToText()
    {
        StringBuilder builder = new();
        int regressions = Regressions.Count;
        builder.AppendLine(regressions == 0
            ? $"No regression against the baseline ({CurrentCount} result(s), {MatchedQuestions} matched question(s))."
            : $"RAG quality regressed against the baseline: {regressions} metric(s) got worse by more than the allowed drop.");
        builder.AppendLine();

        foreach (MetricComparison metric in Metrics)
        {
            string status = metric.Regressed ? "REGRESSED" : metric.Improved ? "IMPROVED " : "OK       ";
            builder.AppendLine(CultureInfo.InvariantCulture,
                $"{status} {metric.Metric}: {Format(metric.Baseline)} -> {Format(metric.Current)} ({FormatDelta(metric.Delta)}, allowed {(metric.LowerIsBetter ? "+" : "-")}{metric.MaxDrop:F2})");
        }

        if (QuestionRegressions.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine($"{QuestionRegressions.Count} question score(s) dropped by more than {Options.QuestionMaxDrop:F2}:");
            foreach (QuestionRegression regression in QuestionRegressions.Take(20))
            {
                builder.AppendLine(CultureInfo.InvariantCulture,
                    $"- {regression.Metric}: {Format(regression.Baseline)} -> {Format(regression.Current)} | Q: \"{Truncate(regression.Question)}\"");
            }

            if (QuestionRegressions.Count > 20)
            {
                builder.AppendLine($"- ... and {QuestionRegressions.Count - 20} more");
            }
        }

        return builder.ToString().TrimEnd();
    }

    /// <summary>A Markdown report: a table of metric movements and the questions that regressed.</summary>
    public string ToMarkdown()
    {
        StringBuilder builder = new();
        builder.AppendLine("## Comparison with baseline");
        builder.AppendLine();
        builder.AppendLine(Regressions.Count == 0
            ? $"✅ No regression ({CurrentCount} result(s), {MatchedQuestions} question(s) matched to the baseline)."
            : $"❌ {Regressions.Count} metric(s) regressed by more than the allowed drop.");
        builder.AppendLine();
        builder.AppendLine("| Metric | Baseline | Current | Change | Status |");
        builder.AppendLine("|---|---:|---:|---:|---|");
        foreach (MetricComparison metric in Metrics)
        {
            string status = metric.Regressed ? "❌ regressed" : metric.Improved ? "⬆️ improved" : "✅ ok";
            builder.AppendLine(CultureInfo.InvariantCulture,
                $"| {metric.Metric}{(metric.LowerIsBetter ? " (lower is better)" : string.Empty)} | {Format(metric.Baseline)} | {Format(metric.Current)} | {FormatDelta(metric.Delta)} | {status} |");
        }

        if (QuestionRegressions.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine($"<details><summary>{QuestionRegressions.Count} question score(s) dropped by more than {Options.QuestionMaxDrop.ToString("F2", CultureInfo.InvariantCulture)}</summary>");
            builder.AppendLine();
            builder.AppendLine("| Metric | Baseline | Current | Question |");
            builder.AppendLine("|---|---:|---:|---|");
            foreach (QuestionRegression regression in QuestionRegressions)
            {
                builder.AppendLine($"| {regression.Metric} | {Format(regression.Baseline)} | {Format(regression.Current)} | {MarkdownCell(regression.Question)} |");
            }

            builder.AppendLine();
            builder.AppendLine("</details>");
        }

        return builder.ToString();
    }

    internal static string Format(double? value) =>
        value is null ? "N/A" : value.Value.ToString("F2", CultureInfo.InvariantCulture);

    private static string FormatDelta(double? delta) =>
        delta is null ? "N/A" : delta.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);

    private static string Truncate(string value) => value.Length <= 70 ? value : value[..70] + "...";

    internal static string MarkdownCell(string value) =>
        value.Replace("\\", "\\\\").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
