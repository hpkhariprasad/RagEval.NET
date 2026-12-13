using RagEval.Metrics;
using RagEval.Models;
using RagEval.Tests.Infrastructure;
using Xunit;

namespace RagEval.Tests.Metrics;

public class NewMetricTests
{
    private static RagEvaluationInput Input(string? groundTruth = "30 days written notice; applies to both parties.") => new()
    {
        Question = "What is the notice period?",
        Answer = "The notice period is 30 days. It can be given by email.",
        Contexts = ["Clause 12.1: 30 days written notice.", "Marketing: notices can be sent by email."],
        GroundTruth = groundTruth
    };

    [Fact]
    public async Task AnswerCorrectness_ComputesClaimF1()
    {
        var judge = new FakeJudge()
            .On("claims made in the following answer", """{"claims":["30 day notice","notice by email"]}""")
            .On("claims made in the following ground truth", """{"claims":["30 days written notice","applies to both parties"]}""")
            // answer claims vs ground truth: 1 correct, 1 incorrect
            .On("\"30 day notice\"", "```json\n" +
                """{"verdicts":[{"claim":"30 day notice","supported":true,"reason":"ok"},{"claim":"notice by email","supported":false,"reason":"GT says written"}]}""" +
                "\n```")
            // ground truth claims vs answer: 1 covered, 1 missing
            .On("\"30 days written notice\"", """{"verdicts":[{"supported":true},{"supported":false}]}""");

        MetricEvaluationOutcome outcome = await new AnswerCorrectnessEvaluator().EvaluateAsync(Input(), judge);

        // TP=1, FP=1, FN=1 -> 1 / (1 + 0.5 * 2) = 0.5
        Assert.Equal(0.5, outcome.Score);
        Assert.Contains("notice by email", outcome.Reasoning);
        Assert.Contains("applies to both parties", outcome.Reasoning);
    }

    [Fact]
    public async Task AnswerCorrectness_MismatchedVerdictCount_ReturnsNull()
    {
        var judge = new FakeJudge()
            .On("claims made in the following answer", """{"claims":["a","b"]}""")
            .On("claims made in the following ground truth", """{"claims":["g"]}""")
            .On("For each claim", """{"verdicts":[{"supported":true}]}""");

        MetricEvaluationOutcome outcome = await new AnswerCorrectnessEvaluator().EvaluateAsync(Input(), judge);

        Assert.Null(outcome.Score);
        Assert.Contains("1 verdict(s) for 2 claim(s)", outcome.Reasoning);
    }

    [Fact]
    public async Task GroundTruthMetrics_WithoutGroundTruth_ReturnNullWithoutCallingJudge()
    {
        var judge = new FakeJudge();

        foreach (IMetricEvaluator metric in new IMetricEvaluator[]
                 { new AnswerCorrectnessEvaluator(), new ContextEntityRecallEvaluator(), new NoiseSensitivityEvaluator() })
        {
            MetricEvaluationOutcome outcome = await metric.EvaluateAsync(Input(groundTruth: null), judge);
            Assert.Null(outcome.Score);
        }

        Assert.Equal(0, judge.Calls);
    }

    [Fact]
    public async Task ContextEntityRecall_ScoresFractionOfEntitiesPresent()
    {
        var judge = new FakeJudge()
            .On("Extract the distinct named entities", """{"entities":["30 days","Clause 12.1","Acme Corp","30 days"]}""")
            .On("For each entity", """{"verdicts":[{"entity":"30 days","present":true},{"entity":"Clause 12.1","present":true},{"entity":"Acme Corp","present":false}]}""");

        MetricEvaluationOutcome outcome = await new ContextEntityRecallEvaluator().EvaluateAsync(Input(), judge);

        Assert.Equal(2.0 / 3.0, outcome.Score!.Value, 6);
        Assert.Contains("Acme Corp", outcome.Reasoning);
    }

    [Fact]
    public async Task NoiseSensitivity_CountsIncorrectClaimsTakenFromContext()
    {
        var judge = new FakeJudge()
            .On("claims made in the following answer", """{"claims":["30 day notice","notice by email","notice in Latin"]}""")
            // vs ground truth: only the first claim is correct
            .On("\"30 days written notice; applies", """{"verdicts":[{"supported":true},{"supported":false},{"supported":false}]}""")
            // vs chunk 1: neither incorrect claim
            .On("\"Clause 12.1", """{"verdicts":[{"supported":false},{"supported":false}]}""")
            // vs chunk 2: the email claim came from the marketing chunk
            .On("\"Marketing", """{"verdicts":[{"supported":true},{"supported":false}]}""");

        var evaluator = new NoiseSensitivityEvaluator();
        MetricEvaluationOutcome outcome = await evaluator.EvaluateAsync(Input(), judge);

        Assert.False(((IMetricEvaluator)evaluator).HigherIsBetter);
        Assert.Equal(1.0 / 3.0, outcome.Score!.Value, 6);
        Assert.Contains("notice by email", outcome.Reasoning);
    }

    [Theory]
    [InlineData(5, 1.0)]
    [InlineData(3, 0.5)]
    [InlineData(1, 0.0)]
    [InlineData(9, 1.0)]
    public async Task Rubric_NormalisesOneToFiveScale(int rating, double expected)
    {
        var judge = new FakeJudge().On("Criteria:", $$"""{"score":{{rating}},"reason":"because"}""");

        MetricEvaluationOutcome outcome = await new RubricMetricEvaluator("Tone", "Polite.").EvaluateAsync(Input(), judge);

        Assert.Equal(expected, outcome.Score);
        Assert.Contains("because", outcome.Reasoning);
    }

    [Fact]
    public async Task Rubric_CanHideContextFromJudge()
    {
        var judge = new FakeJudge().On("Criteria:", """{"score":4,"reason":"ok"}""");

        await new RubricMetricEvaluator("Tone", "Polite.", includeContexts: false).EvaluateAsync(Input(), judge);

        Assert.DoesNotContain("Clause 12.1", judge.Prompts.Single());
        Assert.Contains("(not provided)", judge.Prompts.Single());
    }
}
