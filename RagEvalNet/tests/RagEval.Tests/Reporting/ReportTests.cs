using RagEval.Comparison;
using RagEval.Export;
using RagEval.Models;
using RagEval.Reporting;
using RagEval.Tests.Infrastructure;
using Xunit;

namespace RagEval.Tests.Reporting;

public class ReportTests
{
    private static RagEvaluationResult[] Results()
    {
        RagEvaluationResult weak = TestData.Result("Why | is <this> weak?", 0.2);
        weak.Errors["AnswerRelevance"] = "rate limited";
        weak.Usage = new EvaluationUsage { JudgeCalls = 3, InputTokens = 1000, OutputTokens = 100 };
        RagEvaluationResult strong = TestData.Result("Strong question", 1.0, relevance: 1.0);
        strong.Usage = new EvaluationUsage { JudgeCalls = 3, InputTokens = 1000, OutputTokens = 100 };
        return [strong, weak];
    }

    [Fact]
    public void Markdown_HasSummaryWeakestResultsAndEscapedCells()
    {
        string md = RagEvalReport.ToMarkdown(Results(), new RagEvalReportOptions { TokenPricesPerMillion = (2.5m, 10m) });

        Assert.Contains("| Faithfulness | 0.60 | 0.20 | 1.00 | 2/2 |", md);
        Assert.Contains("1 with judge errors", md);
        Assert.Contains("## Lowest-scoring results", md);
        Assert.Contains("rate limited", md);
        Assert.Contains("Why \\| is <this> weak?", md);
        Assert.Contains("0.007", md); // 2000 * 2.5 / 1e6 + 200 * 10 / 1e6
        Assert.DoesNotContain("#1: Strong question", md);
    }

    [Fact]
    public void Html_IsSelfContainedAndEncoded()
    {
        RagEvaluationResult[] results = Results();
        RagEvalComparison comparison = RagEvalBaseline.Compare(results, results);

        string html = RagEvalReport.ToHtml(results, new RagEvalReportOptions { Comparison = comparison });

        Assert.StartsWith("<!doctype html>", html);
        Assert.Contains("Why | is &lt;this&gt; weak?", html);
        Assert.DoesNotContain("<this>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("http://", html);
        Assert.Contains("Comparison with baseline", html);
        Assert.Contains("prefers-color-scheme: dark", html);
    }

    [Theory]
    [InlineData("report.md", "# RAG evaluation report")]
    [InlineData("report.html", "<!doctype html>")]
    [InlineData("results.csv", "Question,Answer")]
    [InlineData("results.json", "\"schemaVersion\"")]
    public async Task ExportByExtension_PicksFormat(string fileName, string expectedStart)
    {
        string dir = TestData.TempDir();
        try
        {
            string path = Path.Combine(dir, fileName);
            await Results().ExportByExtensionAsync(path);
            Assert.Contains(expectedStart, await File.ReadAllTextAsync(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Csv_AppendsColumnsForExtraMetrics()
    {
        string dir = TestData.TempDir();
        try
        {
            string path = Path.Combine(dir, "results.csv");
            await new[] { TestData.Result("q", 0.5, extra: new() { ["Tone"] = 0.25 }) }.ExportAsync(path, RagEvalExportFormat.Csv);

            string[] lines = await File.ReadAllLinesAsync(path);
            Assert.EndsWith(",DurationMs,Tone,ToneReasoning", lines[0]);
            Assert.EndsWith(",0.25,", lines[1]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
