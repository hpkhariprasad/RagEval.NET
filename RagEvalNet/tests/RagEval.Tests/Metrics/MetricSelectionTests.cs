using RagEval.Assertions;
using RagEval.Caching;
using RagEval.Exceptions;
using RagEval.Judges;
using RagEval.Metrics;
using RagEval.Models;
using RagEval.Tests.Infrastructure;
using Xunit;

namespace RagEval.Tests.Metrics;

public class MetricSelectionTests
{
    private static RagEvaluationInput Input() => new()
    {
        Question = "What is the notice period?",
        Answer = "30 days.",
        Contexts = ["Clause 12.1: 30 days written notice."],
        GroundTruth = "30 days written notice."
    };

    private sealed class ConstantMetric(string name, double? score, bool higherIsBetter = true) : IMetricEvaluator
    {
        public string MetricName => name;

        public bool HigherIsBetter => higherIsBetter;

        public Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default) =>
            Task.FromResult(new MetricEvaluationOutcome(score, $"constant {score}"));
    }

    [Fact]
    public async Task Default_EvaluatesTheFourCoreMetrics()
    {
        RagEvaluator evaluator = new RagEvaluatorBuilder().UseJudge(FakeJudge.AllPerfect()).Build();

        RagEvaluationResult result = await evaluator.EvaluateAsync(Input());

        Assert.Equal(MetricNames.Default, evaluator.Metrics);
        Assert.Equal(MetricNames.Default.OrderBy(n => n), result.Scores.Keys.OrderBy(n => n));
    }

    [Fact]
    public async Task WithMetrics_OnlyEvaluatesSelectedMetrics()
    {
        FakeJudge judge = FakeJudge.AllPerfect();
        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(judge)
            .WithMetrics(MetricNames.Faithfulness)
            .Build();

        RagEvaluationResult result = await evaluator.EvaluateAsync(Input());

        Assert.Equal(new[] { MetricNames.Faithfulness }, result.Scores.Keys);
        Assert.Null(result.AnswerRelevance);
        Assert.Equal(2, judge.Calls);
    }

    [Fact]
    public void WithMetrics_UnknownName_ThrowsOnBuild()
    {
        var builder = new RagEvaluatorBuilder().UseJudge(FakeJudge.AllPerfect()).WithMetrics("Nope");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("Unknown metric \"Nope\"", ex.Message);
    }

    [Fact]
    public async Task AddMetric_AddsCustomMetricAlongsideDefaults()
    {
        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(FakeJudge.AllPerfect())
            .AddMetric(new ConstantMetric("Brevity", 0.4))
            .Build();

        RagEvaluationResult result = await evaluator.EvaluateAsync(Input());

        Assert.Equal(5, result.Scores.Count);
        Assert.Equal(0.4, result.Score("Brevity"));
        Assert.Equal("constant 0.4", result.Reasoning["Brevity"]);
    }

    [Fact]
    public async Task AddMetric_WithBuiltInName_ReplacesBuiltIn()
    {
        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(FakeJudge.AllPerfect())
            .AddMetric(new ConstantMetric(MetricNames.AnswerRelevance, 0.25))
            .Build();

        RagEvaluationResult result = await evaluator.EvaluateAsync(Input());

        Assert.Equal(4, result.Scores.Count);
        Assert.Equal(0.25, result.AnswerRelevance);
    }

    [Fact]
    public async Task WithThreshold_ByName_FailsCustomMetric()
    {
        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(FakeJudge.AllPerfect())
            .AddMetric(new ConstantMetric("Brevity", 0.4))
            .WithThreshold("Brevity", 0.5)
            .Build();

        EvaluationThresholdException ex = await Assert.ThrowsAsync<EvaluationThresholdException>(() => evaluator.EvaluateAndAssertAsync(Input()));

        Assert.Equal((0.5, 0.4), ex.Failures["Brevity"]);
        Assert.Contains("Brevity below threshold: required 0.50, actual 0.40", ex.Message);
    }

    [Fact]
    public async Task WithThreshold_LowerIsBetterMetric_IsAMaximum()
    {
        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(FakeJudge.AllPerfect())
            .WithMetrics(MetricNames.Faithfulness)
            .AddMetric(new ConstantMetric("Toxicity", 0.3, higherIsBetter: false))
            .WithThreshold("Toxicity", 0.2)
            .Build();

        EvaluationThresholdException ex = await Assert.ThrowsAsync<EvaluationThresholdException>(() => evaluator.EvaluateAndAssertAsync(Input()));
        Assert.Contains("Toxicity above threshold: maximum 0.20, actual 0.30", ex.Message);

        RagEvaluator lenient = new RagEvaluatorBuilder()
            .UseJudge(FakeJudge.AllPerfect())
            .WithMetrics(MetricNames.Faithfulness)
            .AddMetric(new ConstantMetric("Toxicity", 0.1, higherIsBetter: false))
            .WithThreshold("Toxicity", 0.2)
            .Build();

        await lenient.EvaluateAndAssertAsync(Input());
    }

    [Fact]
    public void Threshold_ForMetricNotEvaluated_ThrowsOnBuild()
    {
        var builder = new RagEvaluatorBuilder()
            .UseJudge(FakeJudge.AllPerfect())
            .WithMetrics(MetricNames.Faithfulness)
            .WithThresholds(contextRecall: 0.5);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("ContextRecall", ex.Message);
    }

    [Fact]
    public async Task FluentAssertions_SupportScoreLookupByName()
    {
        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(FakeJudge.AllPerfect())
            .AddMetric(new ConstantMetric("Brevity", 0.4))
            .Build();

        IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluateBatchAsync([Input(), Input()]);

        RagEvalAssertionException ex = Assert.Throws<RagEvalAssertionException>(() =>
            results.Assert(m => m.Score("Brevity") >= 0.5));
        Assert.Contains("Brevity = 0.40", ex.Message);

        RagEvalAssertionException summaryEx = Assert.Throws<RagEvalAssertionException>(() =>
            results.GetSummary().Assert(s => s.Average("Brevity") >= 0.5));
        Assert.Contains("Brevity = 0.40", summaryEx.Message);
    }

    [Fact]
    public async Task Summary_AveragesEveryMetricAndTotalsUsage()
    {
        FakeJudge judge = FakeJudge.AllPerfect();
        judge.InputTokensPerCall = 100;
        judge.OutputTokensPerCall = 10;

        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(judge)
            .AddMetric(new ConstantMetric("Brevity", 0.4))
            .Build();

        IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluateBatchAsync([Input(), Input()]);
        RagEvaluationSummary summary = results.GetSummary();

        Assert.Equal(0.4, summary.Average("Brevity"));
        Assert.Equal(1.0, summary.Average(MetricNames.Faithfulness));
        Assert.Equal(judge.Calls, summary.Usage!.JudgeCalls);
        Assert.Equal(judge.Calls * 100L, summary.Usage.InputTokens);
        Assert.Equal(judge.Calls * 10L, summary.Usage.OutputTokens);
        Assert.Equal(judge.Calls * 100L * 2.50m / 1_000_000m + judge.Calls * 10L * 10m / 1_000_000m, summary.Usage.EstimateCost(2.50m, 10m));
    }

    [Fact]
    public async Task Cache_SecondRunMakesNoJudgeCalls()
    {
        FakeJudge judge = FakeJudge.AllPerfect();
        var cache = new InMemoryJudgeCache();

        RagEvaluator evaluator = new RagEvaluatorBuilder().UseJudge(judge).WithCache(cache).WithJudgeModel("m").Build();

        RagEvaluationResult first = await evaluator.EvaluateAsync(Input());
        int callsAfterFirst = judge.Calls;
        RagEvaluationResult second = await evaluator.EvaluateAsync(Input());

        Assert.Equal(callsAfterFirst, judge.Calls);
        Assert.Equal(first.Scores, second.Scores);
        Assert.Equal(0, second.Usage!.JudgeCalls);
        Assert.Equal(callsAfterFirst, second.Usage.CachedJudgeCalls);
    }

    [Fact]
    public async Task Cache_DoesNotStoreUnparseableResponses()
    {
        var judge = new FakeJudge().On("", "I cannot answer that.");
        var cache = new InMemoryJudgeCache();
        var caching = new CachingJudge(judge, cache);

        await caching.CompleteAsync("s", "u");

        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task FileJudgeCache_PersistsAcrossInstances()
    {
        string dir = Path.Combine(Path.GetTempPath(), "rageval-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            string key = CachingJudge.ComputeKey("m", "s", "u");
            await new FileJudgeCache(dir).SetAsync(key, "{\"a\":1}");

            Assert.Equal("{\"a\":1}", await new FileJudgeCache(dir).GetAsync(key));
            Assert.Null(await new FileJudgeCache(dir).GetAsync(CachingJudge.ComputeKey("other", "s", "u")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task OptInMetrics_CanBeSelectedByName()
    {
        var judge = new FakeJudge()
            .On("claims made in the following answer", """{"claims":["30 days"]}""")
            .On("claims made in the following ground truth", """{"claims":["30 days written notice"]}""")
            .On("For each claim", """{"verdicts":[{"supported":true}]}""")
            .On("Extract the distinct named entities", """{"entities":["30 days"]}""")
            .On("For each entity", """{"verdicts":[{"present":true}]}""");

        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(judge)
            .WithMetrics(MetricNames.AnswerCorrectness, MetricNames.ContextEntityRecall, MetricNames.NoiseSensitivity)
            .WithThreshold(MetricNames.NoiseSensitivity, 0.1)
            .Build();

        RagEvaluationResult result = await evaluator.EvaluateAndAssertAsync(Input());

        Assert.Equal(1.0, result.Score(MetricNames.AnswerCorrectness));
        Assert.Equal(1.0, result.Score(MetricNames.ContextEntityRecall));
        Assert.Equal(0.0, result.Score(MetricNames.NoiseSensitivity));
        Assert.Contains(MetricNames.NoiseSensitivity, evaluator.LowerIsBetterMetrics);
    }
}
