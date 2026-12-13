using RagEval.Cli;
using RagEval.Export;
using RagEval.Judges;
using RagEval.Tests.Infrastructure;
using Xunit;

namespace RagEval.Tests.Cli;

public class CliTests
{
    private static CliEnvironment Env(ILlmJudge judge, Dictionary<string, string>? vars = null)
    {
        vars ??= new Dictionary<string, string> { ["OPENAI_API_KEY"] = "test-key" };
        return new CliEnvironment
        {
            GetVariable = name => vars.TryGetValue(name, out string? value) ? value : null,
            CreateJudge = _ => judge
        };
    }

    private static async Task<(int Exit, string Out, string Err)> Run(CliEnvironment env, params string[] args)
    {
        StringWriter stdout = new(), stderr = new();
        int exit = await CliApp.RunAsync(args, stdout, stderr, env);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static async Task<string> WriteDataset(string dir)
    {
        string path = Path.Combine(dir, "cases.jsonl");
        await File.WriteAllLinesAsync(path,
        [
            """{"question":"q1","answer":"a1","contexts":["c1"],"groundTruth":"g1"}""",
            """{"question":"q2","answer":"a2","contexts":["c2"],"groundTruth":"g2"}"""
        ]);
        return path;
    }

    [Fact]
    public async Task Evaluate_PassingThresholds_ExitsZeroAndWritesOutputs()
    {
        string dir = TestData.TempDir();
        try
        {
            string dataset = await WriteDataset(dir);
            string json = Path.Combine(dir, "results.json");
            string html = Path.Combine(dir, "report.html");

            var (exit, output, _) = await Run(Env(FakeJudge.AllPerfect()),
                "evaluate", "--dataset", dataset, "--model", "gpt-test", "--threshold", "Faithfulness=0.8,ContextRecall=0.9",
                "--out", json, "--out", html, "--no-step-summary");

            Assert.Equal(CliApp.Success, exit);
            Assert.Contains("PASSED", output);
            Assert.True(File.Exists(html));
            Assert.Equal(2, (await RagEvalJsonExport.LoadAsync(json)).Results.Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Evaluate_FailingThreshold_ExitsOne()
    {
        string dir = TestData.TempDir();
        try
        {
            string dataset = await WriteDataset(dir);
            FakeJudge judge = new FakeJudge()
                .On("claims made in the following answer", """{"claims":["c"]}""")
                .On("Determine whether the following claim is fully supported", """{"supported":false,"reason":"no"}""");

            var (exit, output, _) = await Run(Env(judge),
                "evaluate", "--dataset", dataset, "--model", "m", "--metrics", "Faithfulness", "--threshold", "Faithfulness=0.5", "--no-step-summary");

            Assert.Equal(CliApp.QualityGateFailed, exit);
            Assert.Contains("Faithfulness: average 0.00 is below the minimum 0.50", output);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Evaluate_RegressionVersusBaseline_ExitsOne()
    {
        string dir = TestData.TempDir();
        try
        {
            string baseline = Path.Combine(dir, "baseline.json");
            await new[] { TestData.Result("q1", 1.0), TestData.Result("q2", 1.0) }.ExportAsync(baseline);

            string dataset = await WriteDataset(dir);
            FakeJudge judge = new FakeJudge()
                .On("claims made in the following answer", """{"claims":["c","d"]}""")
                .On("Determine whether the following claim is fully supported", p => p.Contains("\"c\"")
                    ? """{"supported":true,"reason":"ok"}"""
                    : """{"supported":false,"reason":"no"}""");

            var (exit, output, _) = await Run(Env(judge),
                "evaluate", "--dataset", dataset, "--model", "m", "--metrics", "Faithfulness", "--baseline", baseline, "--no-step-summary");

            Assert.Equal(CliApp.QualityGateFailed, exit);
            Assert.Contains("REGRESSED Faithfulness: 1.00 -> 0.50", output);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Evaluate_WritesGitHubStepSummary()
    {
        string dir = TestData.TempDir();
        string previous = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") ?? string.Empty;
        try
        {
            string dataset = await WriteDataset(dir);
            string summary = Path.Combine(dir, "summary.md");
            Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", summary);

            var (exit, _, _) = await Run(Env(FakeJudge.AllPerfect(), new() { ["OPENAI_API_KEY"] = "k", ["GITHUB_STEP_SUMMARY"] = summary }),
                "evaluate", "--dataset", dataset, "--model", "m", "--quiet");

            Assert.Equal(CliApp.Success, exit);
            Assert.Contains("# RAG evaluation report", await File.ReadAllTextAsync(summary));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", previous.Length == 0 ? null : previous);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Compare_TwoExports_ReportsRegression()
    {
        string dir = TestData.TempDir();
        try
        {
            string before = Path.Combine(dir, "before.json");
            string after = Path.Combine(dir, "after.json");
            await new[] { TestData.Result("q", 0.9) }.ExportAsync(before);
            await new[] { TestData.Result("q", 0.6) }.ExportAsync(after);

            Assert.Equal(CliApp.QualityGateFailed, (await Run(Env(FakeJudge.AllPerfect()), "compare", before, after)).Exit);
            Assert.Equal(CliApp.Success, (await Run(Env(FakeJudge.AllPerfect()), "compare", before, after, "--max-drop", "0.5")).Exit);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Report_ConvertsExportToHtml()
    {
        string dir = TestData.TempDir();
        try
        {
            string json = Path.Combine(dir, "r.json");
            string html = Path.Combine(dir, "r.html");
            await new[] { TestData.Result("q", 0.9) }.ExportAsync(json);

            var (exit, _, _) = await Run(Env(FakeJudge.AllPerfect()), "report", json, "--out", html);

            Assert.Equal(CliApp.Success, exit);
            Assert.StartsWith("<!doctype html>", await File.ReadAllTextAsync(html));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Generate_WritesJsonlFromDocsDirectory()
    {
        string dir = TestData.TempDir();
        try
        {
            string docs = Directory.CreateDirectory(Path.Combine(dir, "docs")).FullName;
            await File.WriteAllTextAsync(Path.Combine(docs, "policy.md"), "Refunds are issued within 30 days of a return. " + new string('.', 250));
            await File.WriteAllTextAsync(Path.Combine(docs, "ignored.bin"), "binary");
            string output = Path.Combine(dir, "cases.jsonl");
            var judge = new FakeJudge().On("evaluation dataset", """{"pairs":[{"question":"How long do refunds take?","answer":"30 days."}]}""");

            var (exit, stdout, _) = await Run(Env(judge), "generate", "--docs", docs, "--out", output, "--model", "m", "--per-chunk", "1");

            Assert.Equal(CliApp.Success, exit);
            Assert.Contains("Wrote 1 test case(s)", stdout);
            Assert.Contains("How long do refunds take?", await File.ReadAllTextAsync(output));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("evaluate", "--model", "m")]
    [InlineData("evaluate", "--dataset", "x.jsonl", "--bogus", "1")]
    [InlineData("evaluate", "--dataset", "x.jsonl", "--model", "m", "--threshold", "Faithfulness=2")]
    [InlineData("frobnicate")]
    public async Task UsageErrors_ExitTwo(params string[] args)
    {
        var (exit, _, err) = await Run(Env(FakeJudge.AllPerfect()), args);

        Assert.Equal(CliApp.UsageError, exit);
        Assert.StartsWith("error:", err);
    }

    [Fact]
    public async Task MissingApiKey_IsAUsageError()
    {
        var (exit, _, err) = await Run(Env(FakeJudge.AllPerfect(), new()), "evaluate", "--dataset", "x.jsonl", "--model", "m");

        Assert.Equal(CliApp.UsageError, exit);
        Assert.Contains("OPENAI_API_KEY", err);
    }

    [Fact]
    public void JudgeSettings_AzureFromEnvironment()
    {
        var vars = new Dictionary<string, string>
        {
            ["AZURE_OPENAI_ENDPOINT"] = "https://x.openai.azure.com/",
            ["AZURE_OPENAI_API_KEY"] = "k",
            ["AZURE_OPENAI_DEPLOYMENT"] = "gpt-4o"
        };

        JudgeSettings settings = JudgeSettings.Resolve(CliArguments.Parse([], new HashSet<string>()), n => vars.GetValueOrDefault(n));

        Assert.Equal(JudgeSettings.AzureOpenAI, settings.Provider);
        Assert.Equal("gpt-4o", settings.Model);
    }

    [Fact]
    public void JudgeSettings_LocalEndpointNeedsNoKey()
    {
        CliArguments args = CliArguments.Parse(["--endpoint", "http://localhost:11434/v1", "--model", "llama3.1"], new HashSet<string>());

        JudgeSettings settings = JudgeSettings.Resolve(args, _ => null);

        Assert.Equal("http://localhost:11434/v1", settings.Endpoint);
        Assert.IsType<OpenAIJudge>(settings.CreateJudge());
    }
}
