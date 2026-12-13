using System.Net;
using Moq;
using RagEval.Exceptions;
using RagEval.Judges;
using RagEval.Models;
using RagEval.Tests.Infrastructure;
using Xunit;

namespace RagEval.Tests.Judges;

public class RetryTests
{
    private static readonly RetryPolicy FastPolicy = new() { MaxAttempts = 3, InitialDelay = TimeSpan.Zero, UseJitter = false };

    [Fact]
    public async Task RetryingJudge_TransientFailureThenSuccess_ReturnsResponse()
    {
        var inner = new Mock<ILlmJudge>();
        inner.SetupSequence(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("rate limited", null, HttpStatusCode.TooManyRequests))
            .ThrowsAsync(new HttpRequestException("bad gateway", null, HttpStatusCode.BadGateway))
            .ReturnsAsync("{}");

        var judge = new RetryingJudge(inner.Object, FastPolicy);

        Assert.Equal("{}", await judge.CompleteAsync("s", "u"));
        inner.Verify(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task RetryingJudge_ExhaustsAttempts_ThrowsRagEvalJudgeException()
    {
        var inner = new Mock<ILlmJudge>();
        inner.Setup(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("rate limited", null, HttpStatusCode.TooManyRequests));

        var judge = new RetryingJudge(inner.Object, FastPolicy);

        RagEvalJudgeException ex = await Assert.ThrowsAsync<RagEvalJudgeException>(() => judge.CompleteAsync("s", "u"));
        Assert.Equal(3, ex.Attempts);
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    [Fact]
    public async Task RetryingJudge_NonTransientError_IsNotRetried()
    {
        var inner = new Mock<ILlmJudge>();
        inner.Setup(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("unauthorized", null, HttpStatusCode.Unauthorized));

        var judge = new RetryingJudge(inner.Object, FastPolicy);

        await Assert.ThrowsAsync<HttpRequestException>(() => judge.CompleteAsync("s", "u"));
        inner.Verify(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RetryingJudge_CallerCancellation_IsNotRetried()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var inner = new Mock<ILlmJudge>();
        inner.Setup(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var judge = new RetryingJudge(inner.Object, FastPolicy);

        await Assert.ThrowsAsync<OperationCanceledException>(() => judge.CompleteAsync("s", "u", cts.Token));
        inner.Verify(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(429, true)]
    [InlineData(503, true)]
    [InlineData(408, true)]
    [InlineData(400, false)]
    [InlineData(401, false)]
    public void IsTransient_ClassifiesStatusCodes(int status, bool expected)
    {
        var ex = new HttpRequestException("x", null, (HttpStatusCode)status);
        Assert.Equal(expected, RetryPolicy.IsTransient(ex));
    }

    [Fact]
    public void IsTransient_ProviderExceptionWithStatusCodeProperty_IsDetected()
    {
        Assert.True(RetryPolicy.IsTransient(new ProviderException(529)));
        Assert.False(RetryPolicy.IsTransient(new ProviderException(403)));
    }

    [Fact]
    public async Task Evaluator_JudgeOutage_RecordsErrorInsteadOfLowScore()
    {
        var judge = new Mock<ILlmJudge>();
        judge.Setup(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("service unavailable", null, HttpStatusCode.ServiceUnavailable));

        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(judge.Object)
            .WithRetryPolicy(FastPolicy)
            .Build();

        RagEvaluationResult result = await evaluator.EvaluateAsync(new RagEvaluationInput
        {
            Question = "q",
            Answer = "a",
            Contexts = ["c"],
            GroundTruth = "g"
        });

        Assert.Null(result.Faithfulness);
        Assert.Equal(4, result.Errors.Count);
        Assert.Contains("after 3 attempt(s)", result.Errors["Faithfulness"]);
        Assert.Equal(12, result.Usage!.FailedJudgeCalls);
    }

    [Fact]
    public async Task Evaluator_JudgeOutage_IsReportedInThresholdFailure()
    {
        var judge = new Mock<ILlmJudge>();
        judge.Setup(j => j.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("invalid api key"));

        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(judge.Object)
            .WithThresholds(faithfulness: 0.8)
            .Build();

        EvaluationThresholdException ex = await Assert.ThrowsAsync<EvaluationThresholdException>(() =>
            evaluator.EvaluateAndAssertAsync(new RagEvaluationInput { Question = "q", Answer = "a", Contexts = ["c"] }));

        Assert.Contains("judge error", ex.Message);
        Assert.Contains("invalid api key", ex.Message);
    }

    [Fact]
    public async Task Evaluator_MaxConcurrency_CapsJudgeCallsAcrossBatch()
    {
        FakeJudge judge = FakeJudge.AllPerfect();
        judge.Delay = TimeSpan.FromMilliseconds(5);

        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(judge)
            .WithMaxConcurrency(2)
            .Build();

        List<RagEvaluationInput> inputs = Enumerable.Range(0, 6)
            .Select(i => new RagEvaluationInput { Question = $"q{i}", Answer = "a", Contexts = ["c1", "c2"], GroundTruth = "g" })
            .ToList();

        IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluateBatchAsync(inputs);

        Assert.All(results, r => Assert.Equal(1.0, r.Faithfulness));
        Assert.True(judge.MaxObservedConcurrency <= 2, $"Observed {judge.MaxObservedConcurrency} concurrent judge calls.");
    }

    private sealed class ProviderException(int statusCode) : Exception("provider error")
    {
        public int StatusCode { get; } = statusCode;
    }
}
