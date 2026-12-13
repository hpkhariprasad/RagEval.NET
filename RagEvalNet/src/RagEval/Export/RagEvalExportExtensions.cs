using RagEval.Models;

namespace RagEval.Export;

/// <summary>Extension methods for exporting batches of evaluation results to a file.</summary>
public static class RagEvalExportExtensions
{
    /// <summary>
    /// Exports the given results to <paramref name="filePath"/> in the requested <paramref name="format"/>.
    /// </summary>
    /// <param name="results">The results to export.</param>
    /// <param name="filePath">The destination file path.</param>
    /// <param name="format">The export format. Defaults to <see cref="RagEvalExportFormat.Json"/>.</param>
    /// <param name="ct">Token used to cancel the export.</param>
    public static Task ExportAsync(
        this IReadOnlyList<RagEvaluationResult> results,
        string filePath,
        RagEvalExportFormat format = RagEvalExportFormat.Json,
        CancellationToken ct = default)
    {
        IRagEvalExporter exporter = format switch
        {
            RagEvalExportFormat.Json => new JsonRagEvalExporter(),
            RagEvalExportFormat.Csv => new CsvRagEvalExporter(),
            RagEvalExportFormat.Markdown => new MarkdownRagEvalExporter(),
            RagEvalExportFormat.Html => new HtmlRagEvalExporter(),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported export format.")
        };

        return exporter.ExportAsync(results, filePath, ct);
    }

    /// <summary>
    /// Exports the given results, choosing the format from the file extension: <c>.csv</c>,
    /// <c>.md</c>/<c>.markdown</c>, <c>.html</c>/<c>.htm</c>, otherwise JSON.
    /// </summary>
    public static Task ExportByExtensionAsync(this IReadOnlyList<RagEvaluationResult> results, string filePath, CancellationToken ct = default) =>
        results.ExportAsync(filePath, FormatFromExtension(filePath), ct);

    /// <summary>The export format implied by a file's extension (JSON when unrecognised).</summary>
    public static RagEvalExportFormat FormatFromExtension(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".csv" => RagEvalExportFormat.Csv,
            ".md" or ".markdown" => RagEvalExportFormat.Markdown,
            ".html" or ".htm" => RagEvalExportFormat.Html,
            _ => RagEvalExportFormat.Json
        };
    }
}
