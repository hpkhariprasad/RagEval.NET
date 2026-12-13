using System.Globalization;
using RagEval.Caching;
using RagEval.Comparison;
using RagEval.Datasets;
using RagEval.Export;
using RagEval.Generation;
using RagEval.Judges;
using RagEval.Metrics;
using RagEval.Models;
using RagEval.Reporting;

namespace RagEval.Cli;

/// <summary>The <c>rageval</c> command-line tool.</summary>
internal static class CliApp
{
    public const int Success = 0;
    public const int QualityGateFailed = 1;
    public const int UsageError = 2;
    public const int RuntimeError = 3;

    private static readonly IReadOnlySet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "help", "fail-on-errors", "fail-on-question-regression", "no-step-summary", "quiet"
    };

    private const string Usage = """
        rageval — evaluate RAG output quality with an LLM judge (RagEval.NET)

        Usage:
          rageval evaluate --dataset <file> [options]   Score a dataset and gate on the result
          rageval compare <baseline.json> <current.json> [options]
          rageval report <results.json> --out <file> [--baseline <file>]
          rageval generate --docs <file-or-dir> --out <cases.jsonl> [options]
          rageval metrics                                List the built-in metrics

        Judge options (evaluate, generate):
          --provider openai|azure-openai   Default: azure-openai when only AZURE_OPENAI_ENDPOINT is set, else openai
          --model <name>                   Model, or Azure deployment (env: RAGEVAL_MODEL / AZURE_OPENAI_DEPLOYMENT)
          --endpoint <url>                 Azure endpoint, or an OpenAI-compatible base URL such as
                                           http://localhost:11434/v1 (env: AZURE_OPENAI_ENDPOINT / OPENAI_BASE_URL)
          API keys come from OPENAI_API_KEY or AZURE_OPENAI_API_KEY.
          --concurrency <n>                Judge requests in flight at once (default 4)
          --retries <n>                    Attempts per judge request (default 3)
          --cache <dir>                    Cache judge responses on disk between runs

        evaluate options:
          --dataset <file>                 .jsonl, .json or .csv; every case needs question, answer and contexts
          --metrics <a,b,...>              Metrics to score (default: the four core metrics)
          --threshold <Metric=value>       Fail if the batch average is below value (above, for lower-is-better
                                           metrics). Repeatable, or comma-separated.
          --baseline <results.json>        Fail if any metric average dropped versus this earlier export
          --max-drop <value>               Allowed drop versus the baseline (default 0.05)
          --fail-on-question-regression    Also fail when a single question drops by more than 0.2
          --fail-on-errors                 Fail if any judge request failed after retries
          --out <file>                     Write results; format from extension (.json .csv .md .html). Repeatable.
          --price-in / --price-out <n>     Price per million input/output tokens, to report estimated cost
          --no-step-summary                Don't write the GitHub Actions job summary
          --quiet                          Only print the verdict

        Exit codes: 0 passed, 1 quality gate failed, 2 usage error, 3 runtime error.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CliEnvironment environment, CancellationToken ct = default)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                await stdout.WriteLineAsync(Usage);
                return args.Length == 0 ? UsageError : Success;
            }

            CliArguments parsed = CliArguments.Parse(args.Skip(1), Flags);
            if (parsed.Flag("help"))
            {
                await stdout.WriteLineAsync(Usage);
                return Success;
            }

            return args[0].ToLowerInvariant() switch
            {
                "evaluate" or "eval" => await EvaluateAsync(parsed, stdout, environment, ct),
                "compare" => await CompareAsync(parsed, stdout, ct),
                "report" => await ReportAsync(parsed, stdout, ct),
                "generate" => await GenerateAsync(parsed, stdout, environment, ct),
                "metrics" => await ListMetricsAsync(stdout),
                string command => throw new CliUsageException($"Unknown command \"{command}\".")
            };
        }
        catch (CliUsageException ex)
        {
            await stderr.WriteLineAsync($"error: {ex.Message}");
            await stderr.WriteLineAsync("Run 'rageval --help' for usage.");
            return UsageError;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            await stderr.WriteLineAsync($"error: {ex.Message}");
            return RuntimeError;
        }
    }

    private static async Task<int> EvaluateAsync(CliArguments args, TextWriter stdout, CliEnvironment environment, CancellationToken ct)
    {
        args.RejectUnknown("dataset", "provider", "model", "endpoint", "concurrency", "retries", "cache", "metrics", "threshold",
            "baseline", "max-drop", "fail-on-question-regression", "fail-on-errors", "out", "price-in", "price-out",
            "no-step-summary", "quiet");

        string datasetPath = args.Required("dataset");
        Dictionary<string, double> thresholds = args.MetricValues("threshold");
        double maxDrop = args.Double("max-drop", 0.05);
        bool quiet = args.Flag("quiet");
        (decimal Input, decimal Output)? prices = args.Decimal("price-in") is decimal pin && args.Decimal("price-out") is decimal pout
            ? (pin, pout)
            : null;

        JudgeSettings settings = JudgeSettings.Resolve(args, environment.GetVariable);
        RagEvaluatorBuilder builder = new RagEvaluatorBuilder()
            .UseJudge(environment.CreateJudge(settings))
            .WithJudgeModel(settings.Model)
            .WithMaxConcurrency(args.Int("concurrency", 4))
            .WithRetryPolicy(new RetryPolicy { MaxAttempts = args.Int("retries", 3) });

        if (args.Value("metrics") is string metricList)
        {
            builder.WithMetrics(metricList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        if (args.Value("cache") is string cacheDir)
        {
            builder.WithCache(new FileJudgeCache(cacheDir));
        }

        RagEvaluator evaluator = builder.Build();

        string? unknownThreshold = thresholds.Keys.FirstOrDefault(name => !evaluator.Metrics.Contains(name));
        if (unknownThreshold is not null)
        {
            throw new CliUsageException($"--threshold names \"{unknownThreshold}\", which is not evaluated. Evaluated metrics: {string.Join(", ", evaluator.Metrics)}.");
        }

        IReadOnlyList<RagTestCase> cases = await RagEvalDataset.LoadAsync(datasetPath, ct);
        List<RagTestCase> incomplete = cases.Where(c => !c.HasPipelineOutput).ToList();
        if (incomplete.Count > 0)
        {
            throw new InvalidDataException(
                $"{incomplete.Count} case(s) in {datasetPath} have no answer or contexts, e.g. \"{incomplete[0].Question}\". " +
                "The CLI evaluates recorded pipeline output; to call your pipeline, use EvaluatePipelineAsync from code.");
        }

        if (!quiet)
        {
            await stdout.WriteLineAsync($"Evaluating {cases.Count} case(s) from {datasetPath} with {settings.Model} ({string.Join(", ", evaluator.Metrics)})...");
        }

        IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluateDatasetAsync(cases, ct);
        RagEvaluationSummary summary = results.GetSummary();

        RagEvalComparison? comparison = null;
        if (args.Value("baseline") is string baselinePath)
        {
            comparison = await results.CompareToBaselineAsync(baselinePath, new RagEvalComparisonOptions
            {
                MaxDrop = maxDrop,
                LowerIsBetterMetrics = evaluator.LowerIsBetterMetrics.Union(MetricNames.LowerIsBetter).ToHashSet(),
                FailOnQuestionRegression = args.Flag("fail-on-question-regression")
            }, ct);
        }

        List<string> failures = [];
        foreach ((string metric, double threshold) in thresholds)
        {
            double? average = summary.Average(metric);
            bool lowerIsBetter = evaluator.LowerIsBetterMetrics.Contains(metric);
            if (average is null)
            {
                failures.Add($"{metric}: no result was scored (threshold {F(threshold)})");
            }
            else if (lowerIsBetter ? average > threshold : average < threshold)
            {
                failures.Add($"{metric}: average {F(average)} is {(lowerIsBetter ? "above the maximum" : "below the minimum")} {F(threshold)}");
            }
        }

        if (comparison?.HasRegression == true)
        {
            failures.Add($"{comparison.Regressions.Count} metric(s) regressed versus the baseline");
        }

        if (args.Flag("fail-on-errors") && summary.ResultsWithErrors > 0)
        {
            failures.Add($"{summary.ResultsWithErrors} result(s) had judge errors");
        }

        var reportOptions = new RagEvalReportOptions
        {
            Comparison = comparison,
            LowerIsBetterMetrics = evaluator.LowerIsBetterMetrics.Union(MetricNames.LowerIsBetter).ToHashSet(),
            TokenPricesPerMillion = prices
        };

        foreach (string outPath in args.Values("out"))
        {
            await WriteResultsAsync(results, outPath, reportOptions, ct);
            if (!quiet)
            {
                await stdout.WriteLineAsync($"Wrote {outPath}");
            }
        }

        if (!args.Flag("no-step-summary") && !string.IsNullOrWhiteSpace(environment.GetVariable("GITHUB_STEP_SUMMARY")))
        {
            await results.WriteStepSummaryAsync(reportOptions, ct);
        }

        if (!quiet)
        {
            await WriteSummaryAsync(stdout, summary, evaluator, thresholds, prices);
            if (comparison is not null)
            {
                await stdout.WriteLineAsync();
                await stdout.WriteLineAsync(comparison.ToText());
            }
        }

        await stdout.WriteLineAsync();
        if (failures.Count == 0)
        {
            await stdout.WriteLineAsync("PASSED: RAG quality gate.");
            return Success;
        }

        await stdout.WriteLineAsync("FAILED: RAG quality gate.");
        foreach (string failure in failures)
        {
            await stdout.WriteLineAsync($"  - {failure}");
        }

        return QualityGateFailed;
    }

    private static async Task<int> CompareAsync(CliArguments args, TextWriter stdout, CancellationToken ct)
    {
        args.RejectUnknown("max-drop", "fail-on-question-regression", "out", "lower-is-better");
        if (args.Positionals.Count != 2)
        {
            throw new CliUsageException("compare needs two files: rageval compare <baseline.json> <current.json>.");
        }

        IReadOnlyList<RagEvaluationResult> baseline = await RagEvalBaseline.LoadAsync(args.Positionals[0], ct);
        IReadOnlyList<RagEvaluationResult> current = await RagEvalBaseline.LoadAsync(args.Positionals[1], ct);

        HashSet<string> lowerIsBetter = new(MetricNames.LowerIsBetter, StringComparer.Ordinal);
        foreach (string name in args.Values("lower-is-better").SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            lowerIsBetter.Add(name);
        }

        RagEvalComparison comparison = RagEvalBaseline.Compare(baseline, current, new RagEvalComparisonOptions
        {
            MaxDrop = args.Double("max-drop", 0.05),
            FailOnQuestionRegression = args.Flag("fail-on-question-regression"),
            LowerIsBetterMetrics = lowerIsBetter
        });

        await stdout.WriteLineAsync(comparison.ToText());

        if (args.Value("out") is string outPath)
        {
            await WriteResultsAsync(current, outPath, new RagEvalReportOptions { Comparison = comparison, LowerIsBetterMetrics = lowerIsBetter }, ct);
        }

        return comparison.HasRegression ? QualityGateFailed : Success;
    }

    private static async Task<int> ReportAsync(CliArguments args, TextWriter stdout, CancellationToken ct)
    {
        args.RejectUnknown("out", "baseline", "max-drop");
        if (args.Positionals.Count != 1)
        {
            throw new CliUsageException("report needs one results file: rageval report <results.json> --out <file>.");
        }

        IReadOnlyList<RagEvaluationResult> results = await RagEvalBaseline.LoadAsync(args.Positionals[0], ct);
        RagEvalComparison? comparison = args.Value("baseline") is string baselinePath
            ? await results.CompareToBaselineAsync(baselinePath, new RagEvalComparisonOptions { MaxDrop = args.Double("max-drop", 0.05) }, ct)
            : null;

        string outPath = args.Required("out");
        await WriteResultsAsync(results, outPath, new RagEvalReportOptions { Comparison = comparison }, ct);
        await stdout.WriteLineAsync($"Wrote {outPath}");
        return Success;
    }

    private static async Task<int> GenerateAsync(CliArguments args, TextWriter stdout, CliEnvironment environment, CancellationToken ct)
    {
        args.RejectUnknown("docs", "out", "per-chunk", "chunk-size", "max", "provider", "model", "endpoint", "concurrency", "retries", "cache", "quiet");

        IReadOnlyList<string> docs = args.Values("docs");
        if (docs.Count == 0)
        {
            throw new CliUsageException("Missing required option --docs (a file or directory; repeatable).");
        }

        string outPath = args.Required("out");
        List<string> files = docs.SelectMany(ExpandDocuments).Distinct(StringComparer.Ordinal).ToList();
        if (files.Count == 0)
        {
            throw new InvalidDataException("No .md, .markdown or .txt documents were found under --docs.");
        }

        JudgeSettings settings = JudgeSettings.Resolve(args, environment.GetVariable);
        ILlmJudge judge = new RetryingJudge(environment.CreateJudge(settings), new RetryPolicy { MaxAttempts = args.Int("retries", 3) });
        if (args.Value("cache") is string cacheDir)
        {
            judge = new CachingJudge(judge, new FileJudgeCache(cacheDir), settings.Model);
        }

        var generator = new RagTestsetGenerator(judge, new RagTestsetGeneratorOptions
        {
            QuestionsPerChunk = args.Int("per-chunk", 2),
            ChunkSize = args.Int("chunk-size", 2000, min: 200),
            MaxConcurrency = args.Int("concurrency", 4),
            MaxTestCases = args.Value("max") is null ? null : args.Int("max", 0)
        });

        List<KeyValuePair<string, string>> documents = [];
        foreach (string file in files)
        {
            documents.Add(new(Path.GetRelativePath(Directory.GetCurrentDirectory(), file), await File.ReadAllTextAsync(file, ct)));
        }

        if (!args.Flag("quiet"))
        {
            await stdout.WriteLineAsync($"Generating questions from {documents.Count} document(s) with {settings.Model}...");
        }

        IReadOnlyList<RagTestCase> cases = await generator.GenerateFromDocumentsAsync(documents, ct);
        await RagEvalDataset.SaveJsonlAsync(cases, outPath, ct);
        await stdout.WriteLineAsync($"Wrote {cases.Count} test case(s) to {outPath}. Review them, then run your pipeline to fill in answer and contexts.");
        return cases.Count == 0 ? RuntimeError : Success;
    }

    private static async Task<int> ListMetricsAsync(TextWriter stdout)
    {
        await stdout.WriteLineAsync("Built-in metrics (* = default; ↓ = lower is better; GT = needs ground truth):");
        foreach (string metric in MetricNames.All)
        {
            string flags = string.Concat(
                MetricNames.Default.Contains(metric) ? " *" : string.Empty,
                MetricNames.LowerIsBetter.Contains(metric) ? " ↓" : string.Empty,
                metric is MetricNames.ContextRecall or MetricNames.AnswerCorrectness or MetricNames.ContextEntityRecall or MetricNames.NoiseSensitivity ? " GT" : string.Empty);
            await stdout.WriteLineAsync($"  {metric}{flags}");
        }

        return Success;
    }

    private static IEnumerable<string> ExpandDocuments(string path)
    {
        if (File.Exists(path))
        {
            return [Path.GetFullPath(path)];
        }

        if (Directory.Exists(path))
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".md" or ".markdown" or ".txt")
                .Select(Path.GetFullPath)
                .OrderBy(f => f, StringComparer.Ordinal);
        }

        throw new FileNotFoundException($"--docs path not found: {path}");
    }

    private static Task WriteResultsAsync(IReadOnlyList<RagEvaluationResult> results, string path, RagEvalReportOptions options, CancellationToken ct) =>
        RagEvalExportExtensions.FormatFromExtension(path) switch
        {
            RagEvalExportFormat.Markdown => new MarkdownRagEvalExporter(options).ExportAsync(results, path, ct),
            RagEvalExportFormat.Html => new HtmlRagEvalExporter(options).ExportAsync(results, path, ct),
            RagEvalExportFormat format => results.ExportAsync(path, format, ct)
        };

    private static async Task WriteSummaryAsync(
        TextWriter stdout, RagEvaluationSummary summary, RagEvaluator evaluator, Dictionary<string, double> thresholds,
        (decimal Input, decimal Output)? prices)
    {
        await stdout.WriteLineAsync();
        await stdout.WriteLineAsync($"{"Metric",-22} {"Average",8}  Threshold");
        foreach (string metric in evaluator.Metrics)
        {
            string threshold = thresholds.TryGetValue(metric, out double t)
                ? (evaluator.LowerIsBetterMetrics.Contains(metric) ? "<= " : ">= ") + F(t)
                : string.Empty;
            await stdout.WriteLineAsync($"{metric,-22} {F(summary.Average(metric)),8}  {threshold}");
        }

        await stdout.WriteLineAsync();
        await stdout.WriteLineAsync($"Results: {summary.TotalEvaluated}, with judge errors: {summary.ResultsWithErrors}");
        if (summary.Usage is { } usage)
        {
            string tokens = usage.InputTokens is null ? "not reported" : $"{usage.InputTokens:N0} in / {usage.OutputTokens:N0} out";
            await stdout.WriteLineAsync($"Judge calls: {usage.JudgeCalls} (+{usage.CachedJudgeCalls} cached), tokens: {tokens}");
            if (prices is { } p && usage.EstimateCost(p.Input, p.Output) is decimal cost)
            {
                await stdout.WriteLineAsync($"Estimated cost: {cost.ToString("0.####", CultureInfo.InvariantCulture)}");
            }
        }
    }

    private static string F(double? value) => value is null ? "N/A" : value.Value.ToString("F2", CultureInfo.InvariantCulture);
}
