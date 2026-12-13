using System.Globalization;
using System.Text;
using RagEval.Metrics;
using RagEval.Models;

namespace RagEval.Export;

/// <summary>
/// Exports batch evaluation results as CSV, with one row per result. Null metric scores are
/// exported as an empty field. The column set is versioned via
/// <see cref="RagEvalExportSchema.CsvSchemaVersion"/>: new columns are only ever appended after
/// the existing ones, so column positions are stable for downstream consumers.
/// </summary>
public sealed class CsvRagEvalExporter : IRagEvalExporter
{
    private const string FixedHeader =
        "Question,Answer,Faithfulness,AnswerRelevance,ContextPrecision,ContextRecall," +
        "FaithfulnessReasoning,AnswerRelevanceReasoning,ContextPrecisionReasoning,ContextRecallReasoning," +
        "Errors,JudgeCalls,InputTokens,OutputTokens,DurationMs";

    private static readonly HashSet<string> FixedMetrics = new(StringComparer.Ordinal)
    {
        MetricNames.Faithfulness, MetricNames.AnswerRelevance, MetricNames.ContextPrecision, MetricNames.ContextRecall
    };

    /// <inheritdoc />
    public async Task ExportAsync(IReadOnlyList<RagEvaluationResult> results, string filePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        RagEvalExportFileHelper.EnsureDirectoryExists(filePath);

        // Metrics beyond the fixed four (opt-in and custom) get a score and a reasoning column each,
        // appended after the fixed columns in a stable order.
        List<string> extraMetrics = results.MetricNamesInOrder().Where(m => !FixedMetrics.Contains(m)).ToList();

        StringBuilder builder = new();
        builder.Append(FixedHeader);
        foreach (string metric in extraMetrics)
        {
            builder.Append(',').Append(EscapeField(metric)).Append(',').Append(EscapeField(metric + "Reasoning"));
        }

        builder.Append('\r').Append('\n');

        foreach (RagEvaluationResult result in results)
        {
            ct.ThrowIfCancellationRequested();
            AppendRow(builder, result, extraMetrics);
        }

        await using StreamWriter writer = new(filePath, append: false);
        await writer.WriteAsync(builder.ToString().AsMemory(), ct).ConfigureAwait(false);
    }

    private static void AppendRow(StringBuilder builder, RagEvaluationResult result, List<string> extraMetrics)
    {
        List<string> fields =
        [
            EscapeField(result.Input.Question),
            EscapeField(result.Input.Answer),
            FormatScore(result.Faithfulness),
            FormatScore(result.AnswerRelevance),
            FormatScore(result.ContextPrecision),
            FormatScore(result.ContextRecall),
            EscapeField(GetReasoning(result, MetricNames.Faithfulness)),
            EscapeField(GetReasoning(result, MetricNames.AnswerRelevance)),
            EscapeField(GetReasoning(result, MetricNames.ContextPrecision)),
            EscapeField(GetReasoning(result, MetricNames.ContextRecall)),
            EscapeField(string.Join("; ", result.Errors.Select(e => $"{e.Key}: {e.Value}"))),
            result.Usage?.JudgeCalls.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            result.Usage?.InputTokens?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            result.Usage?.OutputTokens?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            result.Usage is null ? string.Empty : Math.Round(result.Usage.DurationMs).ToString(CultureInfo.InvariantCulture)
        ];

        foreach (string metric in extraMetrics)
        {
            fields.Add(FormatScore(result.Score(metric)));
            fields.Add(EscapeField(GetReasoning(result, metric)));
        }

        builder.Append(string.Join(',', fields)).Append('\r').Append('\n');
    }

    private static string FormatScore(double? score) =>
        score?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static string GetReasoning(RagEvaluationResult result, string metricName) =>
        result.Reasoning.TryGetValue(metricName, out string? reasoning) ? reasoning : string.Empty;

    private static string EscapeField(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return value;
        }

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
