using System.Globalization;

namespace RagEval.Cli;

/// <summary>Parsed command line: positional arguments, single-valued options, repeatable options and flags.</summary>
internal sealed class CliArguments
{
    private readonly Dictionary<string, List<string>> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Positionals { get; } = [];

    public static CliArguments Parse(IEnumerable<string> args, IReadOnlySet<string> flagNames)
    {
        var parsed = new CliArguments();
        using IEnumerator<string> e = args.GetEnumerator();
        while (e.MoveNext())
        {
            string arg = e.Current;
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2)
            {
                parsed.Positionals.Add(arg);
                continue;
            }

            string name = arg[2..];
            string? inlineValue = null;
            int equals = name.IndexOf('=');
            if (equals > 0 && !flagNames.Contains(name[..equals]))
            {
                inlineValue = name[(equals + 1)..];
                name = name[..equals];
            }

            if (flagNames.Contains(name))
            {
                parsed._flags.Add(name);
                continue;
            }

            string value = inlineValue ?? (e.MoveNext() ? e.Current : throw new CliUsageException($"Option --{name} needs a value."));
            if (!parsed._options.TryGetValue(name, out List<string>? values))
            {
                parsed._options[name] = values = [];
            }

            values.Add(value);
        }

        return parsed;
    }

    public IEnumerable<string> OptionNames => _options.Keys.Concat(_flags);

    public bool Flag(string name) => _flags.Contains(name);

    public string? Value(string name) => _options.TryGetValue(name, out List<string>? values) ? values[^1] : null;

    public IReadOnlyList<string> Values(string name) => _options.TryGetValue(name, out List<string>? values) ? values : [];

    public string Required(string name) => Value(name) ?? throw new CliUsageException($"Missing required option --{name}.");

    public int Int(string name, int defaultValue, int min = 1)
    {
        string? raw = Value(name);
        if (raw is null)
        {
            return defaultValue;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < min)
        {
            throw new CliUsageException($"--{name} must be a whole number of at least {min}.");
        }

        return value;
    }

    public double Double(string name, double defaultValue)
    {
        string? raw = Value(name);
        if (raw is null)
        {
            return defaultValue;
        }

        return ParseScore(raw, $"--{name}");
    }

    public decimal? Decimal(string name)
    {
        string? raw = Value(name);
        if (raw is null)
        {
            return null;
        }

        return decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value) && value >= 0
            ? value
            : throw new CliUsageException($"--{name} must be a non-negative number.");
    }

    /// <summary>Parses repeatable <c>Name=0.8</c> options.</summary>
    public Dictionary<string, double> MetricValues(string name)
    {
        Dictionary<string, double> result = new(StringComparer.Ordinal);
        foreach (string entry in Values(name).SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            int equals = entry.IndexOf('=');
            if (equals <= 0)
            {
                throw new CliUsageException($"--{name} expects Metric=value, e.g. --{name} Faithfulness=0.8 (got \"{entry}\").");
            }

            result[entry[..equals].Trim()] = ParseScore(entry[(equals + 1)..], $"--{name} {entry[..equals]}");
        }

        return result;
    }

    public void RejectUnknown(params string[] known)
    {
        HashSet<string> allowed = new(known, StringComparer.OrdinalIgnoreCase);
        string? unknown = OptionNames.FirstOrDefault(o => !allowed.Contains(o));
        if (unknown is not null)
        {
            throw new CliUsageException($"Unknown option --{unknown}.");
        }
    }

    private static double ParseScore(string raw, string what) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value is >= 0 and <= 1
            ? value
            : throw new CliUsageException($"{what} must be a number between 0 and 1 (got \"{raw}\").");
}

/// <summary>A command-line mistake: reported with usage help and exit code 2.</summary>
internal sealed class CliUsageException(string message) : Exception(message);
