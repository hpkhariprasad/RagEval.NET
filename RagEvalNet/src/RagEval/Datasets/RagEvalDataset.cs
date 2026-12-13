using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using RagEval.Models;

namespace RagEval.Datasets;

/// <summary>
/// Loads and saves evaluation datasets as JSON Lines, JSON arrays or CSV.
/// </summary>
/// <remarks>
/// Field names are case-insensitive, and the column names used by Python RAGAS are accepted as
/// aliases so existing datasets can be reused unchanged:
/// <list type="table">
/// <item><term>question</term><description>also <c>user_input</c>, <c>query</c></description></item>
/// <item><term>answer</term><description>also <c>response</c></description></item>
/// <item><term>contexts</term><description>also <c>retrieved_contexts</c></description></item>
/// <item><term>groundTruth</term><description>also <c>ground_truth</c>, <c>reference</c></description></item>
/// <item><term>referenceContexts</term><description>also <c>reference_contexts</c></description></item>
/// <item><term>metadata</term><description>an object of string values</description></item>
/// </list>
/// In CSV, a contexts cell holds a JSON array of strings, or a single context as plain text.
/// </remarks>
public static class RagEvalDataset
{
    private static readonly string[] QuestionNames = ["question", "user_input", "query"];
    private static readonly string[] AnswerNames = ["answer", "response"];
    private static readonly string[] ContextNames = ["contexts", "retrieved_contexts", "context"];
    private static readonly string[] GroundTruthNames = ["groundTruth", "ground_truth", "reference", "groundtruth"];
    private static readonly string[] ReferenceContextNames = ["referenceContexts", "reference_contexts"];

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Loads a dataset, choosing the format from the extension: <c>.jsonl</c>/<c>.ndjson</c>, <c>.json</c> or <c>.csv</c>.</summary>
    public static Task<IReadOnlyList<RagTestCase>> LoadAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".jsonl" or ".ndjson" => LoadJsonlAsync(filePath, ct),
            ".json" => LoadJsonAsync(filePath, ct),
            ".csv" => LoadCsvAsync(filePath, ct),
            string ext => throw new NotSupportedException($"Unsupported dataset format \"{ext}\". Use .jsonl, .json or .csv.")
        };
    }

    /// <summary>Loads a JSON Lines dataset: one JSON object per line. Blank lines are skipped.</summary>
    public static async Task<IReadOnlyList<RagTestCase>> LoadJsonlAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        List<RagTestCase> cases = [];
        int lineNumber = 0;
        foreach (string line in await File.ReadAllLinesAsync(filePath, ct).ConfigureAwait(false))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(line);
                cases.Add(FromJson(document.RootElement, $"line {lineNumber}"));
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{filePath}, line {lineNumber}: {ex.Message}", ex);
            }
        }

        return cases;
    }

    /// <summary>Loads a JSON dataset: an array of objects, or an object with a <c>cases</c>/<c>samples</c>/<c>data</c> array.</summary>
    public static async Task<IReadOnlyList<RagTestCase>> LoadJsonAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        await using FileStream stream = File.OpenRead(filePath);
        using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        JsonElement array = document.RootElement;
        if (array.ValueKind == JsonValueKind.Object)
        {
            array = FindProperty(array, ["cases", "samples", "data", "testCases"])
                ?? throw new InvalidDataException($"{filePath}: expected an array of test cases, or an object with a \"cases\" array.");
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"{filePath}: expected an array of test cases.");
        }

        return array.EnumerateArray().Select((element, i) => FromJson(element, $"item {i}")).ToList();
    }

    /// <summary>Loads a CSV dataset with a header row (RFC 4180 quoting; fields may span lines).</summary>
    public static async Task<IReadOnlyList<RagTestCase>> LoadCsvAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string text = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
        List<List<string>> rows = CsvReader.Parse(text);
        if (rows.Count == 0)
        {
            return [];
        }

        List<string> header = rows[0].Select(h => h.Trim().TrimStart('﻿')).ToList();
        int Column(string[] names) => header.FindIndex(h => names.Any(n => string.Equals(h, n, StringComparison.OrdinalIgnoreCase)));

        int question = Column(QuestionNames);
        if (question < 0)
        {
            throw new InvalidDataException($"{filePath}: the header has no \"question\" column.");
        }

        int answer = Column(AnswerNames);
        int contexts = Column(ContextNames);
        int groundTruth = Column(GroundTruthNames);
        int referenceContexts = Column(ReferenceContextNames);
        HashSet<int> known = [question, answer, contexts, groundTruth, referenceContexts];

        List<RagTestCase> cases = [];
        for (int r = 1; r < rows.Count; r++)
        {
            List<string> row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            string? Cell(int index) => index >= 0 && index < row.Count && row[index].Length > 0 ? row[index] : null;

            Dictionary<string, string> metadata = new(StringComparer.Ordinal);
            for (int c = 0; c < header.Count; c++)
            {
                if (!known.Contains(c) && Cell(c) is string value)
                {
                    metadata[header[c]] = value;
                }
            }

            string questionText = Cell(question)
                ?? throw new InvalidDataException($"{filePath}, row {r + 1}: the question is empty.");

            cases.Add(new RagTestCase
            {
                Question = questionText,
                Answer = Cell(answer),
                Contexts = ParseContextCell(Cell(contexts)),
                GroundTruth = Cell(groundTruth),
                ReferenceContexts = ParseContextCell(Cell(referenceContexts)),
                Metadata = metadata.Count == 0 ? null : metadata
            });
        }

        return cases;
    }

    /// <summary>Saves test cases as JSON Lines (camelCase, null fields omitted).</summary>
    public static async Task SaveJsonlAsync(IEnumerable<RagTestCase> cases, string filePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string? directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        StringBuilder builder = new();
        foreach (RagTestCase testCase in cases)
        {
            builder.AppendLine(JsonSerializer.Serialize(testCase, WriteOptions));
        }

        await File.WriteAllTextAsync(filePath, builder.ToString(), ct).ConfigureAwait(false);
    }

    /// <summary>Converts test cases that already carry an answer and contexts into evaluation inputs.</summary>
    /// <exception cref="InvalidOperationException">A case has no answer or contexts.</exception>
    public static IReadOnlyList<RagEvaluationInput> ToEvaluationInputs(this IEnumerable<RagTestCase> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);
        return cases.Select(c => c.ToEvaluationInput()).ToList();
    }

    private static RagTestCase FromJson(JsonElement element, string location)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{location}: expected a JSON object.");
        }

        string question = ReadString(FindProperty(element, QuestionNames))
            ?? throw new InvalidDataException($"{location}: missing \"question\".");

        Dictionary<string, string>? metadata = null;
        if (FindProperty(element, ["metadata"]) is { ValueKind: JsonValueKind.Object } meta)
        {
            metadata = meta.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText());
        }

        return new RagTestCase
        {
            Question = question,
            Answer = ReadString(FindProperty(element, AnswerNames)),
            Contexts = ReadStringList(FindProperty(element, ContextNames)),
            GroundTruth = ReadString(FindProperty(element, GroundTruthNames)),
            ReferenceContexts = ReadStringList(FindProperty(element, ReferenceContextNames)),
            Metadata = metadata
        };
    }

    private static JsonElement? FindProperty(JsonElement element, string[] names)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (names.Any(n => string.Equals(property.Name, n, StringComparison.OrdinalIgnoreCase)))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static IReadOnlyList<string>? ReadStringList(JsonElement? element) => element switch
    {
        { ValueKind: JsonValueKind.Array } array => array.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText()).ToList(),
        { ValueKind: JsonValueKind.String } single => [single.GetString()!],
        _ => null
    };

    private static IReadOnlyList<string>? ParseContextCell(string? cell)
    {
        if (cell is null)
        {
            return null;
        }

        string trimmed = cell.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(trimmed);
                if (ReadStringList(document.RootElement) is { } list)
                {
                    return list;
                }
            }
            catch (JsonException)
            {
                // Not JSON after all: treat the cell as a single context.
            }
        }

        return [cell];
    }
}

/// <summary>Minimal RFC 4180 CSV reader.</summary>
internal static class CsvReader
{
    public static List<List<string>> Parse(string text)
    {
        List<List<string>> rows = [];
        List<string> row = [];
        StringBuilder field = new();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"' when field.Length == 0:
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
