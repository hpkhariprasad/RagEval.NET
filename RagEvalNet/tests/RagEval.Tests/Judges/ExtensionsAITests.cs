using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using RagEval.Extensions.AI;
using RagEval.Metrics;
using RagEval.Models;
using RagEval.Tests.Infrastructure;
using Xunit;

namespace RagEval.Tests.Judges;

public class ExtensionsAITests
{
    private sealed class FixedEmbeddings(params float[][] vectors) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(vectors.Select(v => new Embedding<float>(v))));

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task EmbeddingAnswerRelevance_AveragesClampedCosine()
    {
        var judge = new FakeJudge().On("generate exactly 3 questions", """{"questions":["same","orthogonal","opposite"]}""");
        var embeddings = new FixedEmbeddings([1, 0], [1, 0], [0, 1], [-1, 0]);

        MetricEvaluationOutcome outcome = await new EmbeddingAnswerRelevanceEvaluator(embeddings).EvaluateAsync(
            new RagEvaluationInput { Question = "q", Answer = "a", Contexts = [] }, judge);

        Assert.Equal(1.0 / 3.0, outcome.Score!.Value, 6);
        Assert.Equal(1, judge.Calls);
    }

    [Fact]
    public async Task UseEmbeddingAnswerRelevance_ReplacesBuiltIn()
    {
        FakeJudge judge = FakeJudge.AllPerfect();
        RagEvaluator evaluator = new RagEvaluatorBuilder()
            .UseJudge(judge)
            .WithMetrics(MetricNames.AnswerRelevance)
            .UseEmbeddingAnswerRelevance(new FixedEmbeddings([1, 0], [1, 0], [1, 0], [1, 0]))
            .Build();

        RagEvaluationResult result = await evaluator.EvaluateAsync(new RagEvaluationInput { Question = "q", Answer = "a", Contexts = [] });

        Assert.Equal(1.0, result.AnswerRelevance);
        Assert.Equal(1, judge.Calls);
    }

    [Fact]
    public async Task AddRagEval_UsesRegisteredChatClient()
    {
        var chat = new Mock<IChatClient>();
        chat.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, """{"claims":[]}""")));

        var services = new ServiceCollection();
        services.AddSingleton(chat.Object);
        services.AddRagEval(rag => rag.WithMetrics(MetricNames.Faithfulness).WithJudgeModel("test-model"));

        RagEvaluator evaluator = services.BuildServiceProvider().GetRequiredService<RagEvaluator>();
        RagEvaluationResult result = await evaluator.EvaluateAsync(new RagEvaluationInput { Question = "q", Answer = "a", Contexts = ["c"] });

        Assert.Equal("test-model", evaluator.JudgeModel);
        Assert.Contains("No factual claims", result.Reasoning[MetricNames.Faithfulness]);
    }

    [Fact]
    public void AddRagEval_WithoutJudgeOrChatClient_Throws()
    {
        var services = new ServiceCollection();
        services.AddRagEval();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            services.BuildServiceProvider().GetRequiredService<RagEvaluator>());
        Assert.Contains("IChatClient", ex.Message);
    }
}
