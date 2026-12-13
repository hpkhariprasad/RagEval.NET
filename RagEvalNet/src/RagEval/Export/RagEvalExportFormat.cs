namespace RagEval.Export;

/// <summary>The file format to export batch evaluation results to.</summary>
public enum RagEvalExportFormat
{
    /// <summary>A versioned, pretty-printed JSON document (<see cref="RagEvalJsonExport"/>).</summary>
    Json,

    /// <summary>Comma-separated values, with one row per result.</summary>
    Csv,

    /// <summary>A human-readable Markdown report: summary table, usage, and the lowest-scoring results with reasoning.</summary>
    Markdown,

    /// <summary>A self-contained HTML report (no external assets) with the same content as <see cref="Markdown"/>.</summary>
    Html
}
