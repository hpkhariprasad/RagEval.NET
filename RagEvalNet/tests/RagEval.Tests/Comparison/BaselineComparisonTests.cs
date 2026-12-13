using RagEval.Comparison;
using RagEval.Exceptions;
using RagEval.Export;
using RagEval.Models;
using RagEval.Tests.Infrastructure;
using Xunit;

namespace RagEval.Tests.Comparison;

public class BaselineComparisonTests
{
    [Fact]
    public void Compare_DropWithinTolerance_IsNotARegression()
    {
        RagEvaluationResult[] baseline = [TestData.Result("q1", 0.90), TestData.Result("q2", 0.80)];
        RagEvaluationResult[] current = [TestData.Result("q1", 0.88), TestData.Result("q2", 0.78)];

        RagEvalComparison comparison = RagEvalBaseline.Compare(baseline, current);

        Assert.False(comparison.HasRegression);
        Assert.Equal(2, comparison.MatchedQuestions);
        comparison.AssertNoRegression();
    }

    [Fact]
    public void Compare_DropBeyondTolerance_Regresses()
    {
        RagEvaluationResult[] baseline = [TestData.Result("q1", 0.90), TestData.Result("q2", 0.90)];
        RagEvaluationResult[] current = [TestData.Result("q1", 0.90), TestData.Result("q2", 0.50)];

        RagEvalComparison comparison = RagEvalBaseline.Compare(baseline, current);

        MetricComparison faithfulness = comparison.Metrics.Single(m => m.Metric == "Faithfulness");
        Assert.True(faithfulness.Regressed);
        Assert.Equal(-0.2, faithfulness.Delta!.Value, 6);
        Assert.False(comparison.Metrics.Single(m => m.Metric == "AnswerRelevance").Regressed);

        QuestionRegression question = Assert.Single(comparison.QuestionRegressions);
        Assert.Equal("q2", question.Question);

        RagEvalRegressionException ex = Assert.Throws<RagEvalRegressionException>(() => comparison.AssertNoRegression());
        Assert.Contains("REGRESSED Faithfulness: 0.90 -> 0.70", ex.Message);
        Assert.Contains("q2", ex.Message);
    }

    [Fact]
    public void Compare_LowerIsBetterMetric_IncreaseIsARegression()
    {
        RagEvaluationResult[] baseline = [TestData.Result("q1", 0.9, extra: new() { ["NoiseSensitivity"] = 0.1 })];
        RagEvaluationResult[] current = [TestData.Result("q1", 0.9, extra: new() { ["NoiseSensitivity"] = 0.3 })];

        RagEvalComparison comparison = RagEvalBaseline.Compare(baseline, current);

        Assert.True(comparison.Metrics.Single(m => m.Metric == "NoiseSensitivity").Regressed);
    }

    [Fact]
    public void Compare_MetricMissingFromCurrentRun_Regresses()
    {
        RagEvaluationResult[] baseline = [TestData.Result("q1", 0.9)];
        RagEvaluationResult[] current = [TestData.Result("q1", null)];

        Assert.True(RagEvalBaseline.Compare(baseline, current).HasRegression);
    }

    [Fact]
    public void Compare_PerMetricOverride_IsHonoured()
    {
        RagEvaluationResult[] baseline = [TestData.Result("q1", 0.9)];
        RagEvaluationResult[] current = [TestData.Result("q1", 0.8)];

        var options = new RagEvalComparisonOptions { MaxDropByMetric = new Dictionary<string, double> { ["Faithfulness"] = 0.15 } };

        Assert.False(RagEvalBaseline.Compare(baseline, current, options).HasRegression);
    }

    [Fact]
    public async Task AssertNoRegressionAsync_ReadsBaselineExport()
    {
        string dir = TestData.TempDir();
        try
        {
            string path = Path.Combine(dir, "baseline.json");
            RagEvaluationResult[] baseline = [TestData.Result("q1", 0.95, extra: new() { ["Tone"] = 0.8 })];
            await baseline.ExportAsync(path);

            RagEvaluationResult[] current = [TestData.Result("q1", 0.70, extra: new() { ["Tone"] = 0.8 })];

            await Assert.ThrowsAsync<RagEvalRegressionException>(() => current.AssertNoRegressionAsync(path));
            RagEvalComparison ok = await new[] { TestData.Result("q1", 0.94, extra: new() { ["Tone"] = 0.8 }) }.AssertNoRegressionAsync(path);
            Assert.Contains(ok.Metrics, m => m.Metric == "Tone" && m.Baseline == 0.8);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task JsonExport_RoundTripsScoresErrorsAndUsage()
    {
        string dir = TestData.TempDir();
        try
        {
            string path = Path.Combine(dir, "results.json");
            RagEvaluationResult original = TestData.Result("q1", 0.5, extra: new() { ["Tone"] = 0.75, ["ContextRecall"] = null });
            original.Errors["ContextRecall"] = "timeout";
            original.Usage = new EvaluationUsage { JudgeCalls = 7, InputTokens = 100, OutputTokens = 20, DurationMs = 12.5 };

            await new[] { original }.ExportAsync(path);
            RagEvalJsonExport loaded = await RagEvalJsonExport.LoadAsync(path);

            Assert.Equal("1.1", loaded.SchemaVersion);
            RagEvaluationResult result = Assert.Single(loaded.Results);
            Assert.Equal(0.5, result.Faithfulness);
            Assert.Equal(0.75, result.Score("Tone"));
            Assert.True(result.Scores.ContainsKey("ContextRecall"));
            Assert.Null(result.ContextRecall);
            Assert.False(result.Scores.ContainsKey("ContextPrecision"));
            Assert.Equal("timeout", result.Errors["ContextRecall"]);
            Assert.Equal(7, result.Usage!.JudgeCalls);
            Assert.Equal(0.75, loaded.Summary.Average("Tone"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Parse_Version1Export_IsReadable()
    {
        const string v1 = """
            {
              "schemaVersion": "1.0",
              "generatedAt": "2026-07-09T18:30:00+00:00",
              "summary": { "avgFaithfulness": 0.9, "totalEvaluated": 1 },
              "results": [
                { "faithfulness": 0.9, "answerRelevance": null, "contextPrecision": 1.0, "contextRecall": null,
                  "reasoning": { "Faithfulness": "ok" },
                  "input": { "question": "q", "answer": "a", "contexts": ["c"], "groundTruth": null } }
              ]
            }
            """;

        RagEvalJsonExport export = RagEvalJsonExport.Parse(v1);

        RagEvaluationResult result = Assert.Single(export.Results);
        Assert.Equal(0.9, result.Score("Faithfulness"));
        Assert.Equal(1.0, result.ContextPrecision);
        Assert.False(result.Scores.ContainsKey("ContextRecall"));
    }

    [Fact]
    public void Parse_UnsupportedMajorVersion_Throws()
    {
        Assert.Throws<InvalidDataException>(() => RagEvalJsonExport.Parse(
            """{"schemaVersion":"2.0","generatedAt":"2026-01-01T00:00:00Z","summary":{},"results":[]}"""));
    }
}
