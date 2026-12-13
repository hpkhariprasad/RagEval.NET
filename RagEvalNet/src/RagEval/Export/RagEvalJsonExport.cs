using System.Text.Json;
using RagEval.Models;

namespace RagEval.Export;

/// <summary>
/// The root document written by <see cref="JsonRagEvalExporter"/>. All properties serialize in
/// camelCase. The shape of this document is versioned via <see cref="SchemaVersion"/>: additive
/// changes (new fields) bump the minor version, breaking changes (renamed or removed fields)
/// bump the major version, so downstream consumers such as dashboards can rely on it.
/// </summary>
public sealed class RagEvalJsonExport
{
    /// <summary>The serializer options used to write and read export documents (camelCase, indented).</summary>
    public static JsonSerializerOptions SerializerOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// The schema version of this document, currently <see cref="RagEvalExportSchema.JsonSchemaVersion"/>.
    /// </summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The UTC timestamp at which the export was generated (ISO 8601).</summary>
    public required DateTimeOffset GeneratedAt { get; init; }

    /// <summary>Aggregate per-metric averages across <see cref="Results"/>.</summary>
    public required RagEvaluationSummary Summary { get; init; }

    /// <summary>The individual evaluation results, in the order they were supplied.</summary>
    public required IReadOnlyList<RagEvaluationResult> Results { get; init; }

    /// <summary>
    /// Reads an export document written by <see cref="JsonRagEvalExporter"/> (any 1.x schema
    /// version), for example a baseline to compare a new run against.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is not a RagEval.NET JSON export, or has an unsupported major version.</exception>
    public static async Task<RagEvalJsonExport> LoadAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        await using FileStream stream = File.OpenRead(filePath);
        RagEvalJsonExport? export;
        try
        {
            export = await JsonSerializer.DeserializeAsync<RagEvalJsonExport>(stream, SerializerOptions, ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"\"{filePath}\" is not a valid RagEval.NET JSON export: {ex.Message}", ex);
        }

        return Validate(export, filePath);
    }

    /// <summary>Parses an export document from a JSON string. See <see cref="LoadAsync"/>.</summary>
    public static RagEvalJsonExport Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        RagEvalJsonExport? export;
        try
        {
            export = JsonSerializer.Deserialize<RagEvalJsonExport>(json, SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Not a valid RagEval.NET JSON export: {ex.Message}", ex);
        }

        return Validate(export, "input");
    }

    private static RagEvalJsonExport Validate(RagEvalJsonExport? export, string source)
    {
        if (export is null)
        {
            throw new InvalidDataException($"\"{source}\" does not contain a RagEval.NET JSON export.");
        }

        string major = export.SchemaVersion.Split('.')[0];
        string supportedMajor = RagEvalExportSchema.JsonSchemaVersion.Split('.')[0];
        if (major != supportedMajor)
        {
            throw new InvalidDataException(
                $"\"{source}\" uses export schema {export.SchemaVersion}; this version of RagEval.NET reads {supportedMajor}.x.");
        }

        return export;
    }
}
