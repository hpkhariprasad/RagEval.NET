using RagEval.Models;
using RagEval.Reporting;

namespace RagEval.Export;

/// <summary>Exports results as a Markdown report (see <see cref="RagEvalReport.ToMarkdown"/>).</summary>
public sealed class MarkdownRagEvalExporter : IRagEvalExporter
{
    private readonly RagEvalReportOptions? _options;

    /// <summary>Creates the exporter, optionally with report options.</summary>
    public MarkdownRagEvalExporter(RagEvalReportOptions? options = null) => _options = options;

    /// <inheritdoc />
    public async Task ExportAsync(IReadOnlyList<RagEvaluationResult> results, string filePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        RagEvalExportFileHelper.EnsureDirectoryExists(filePath);
        await File.WriteAllTextAsync(filePath, RagEvalReport.ToMarkdown(results, _options), ct).ConfigureAwait(false);
    }
}

/// <summary>Exports results as a self-contained HTML report (see <see cref="RagEvalReport.ToHtml"/>).</summary>
public sealed class HtmlRagEvalExporter : IRagEvalExporter
{
    private readonly RagEvalReportOptions? _options;

    /// <summary>Creates the exporter, optionally with report options.</summary>
    public HtmlRagEvalExporter(RagEvalReportOptions? options = null) => _options = options;

    /// <inheritdoc />
    public async Task ExportAsync(IReadOnlyList<RagEvaluationResult> results, string filePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        RagEvalExportFileHelper.EnsureDirectoryExists(filePath);
        await File.WriteAllTextAsync(filePath, RagEvalReport.ToHtml(results, _options), ct).ConfigureAwait(false);
    }
}
