using RagEval.Datasets;
using RagEval.Generation;
using RagEval.Models;
using RagEval.Tests.Infrastructure;
using Xunit;

namespace RagEval.Tests.Datasets;

public class DatasetTests
{
    [Fact]
    public async Task LoadJsonl_AcceptsRagasFieldNames()
    {
        string dir = TestData.TempDir();
        try
        {
            string path = Path.Combine(dir, "cases.jsonl");
            await File.WriteAllTextAsync(path, """
                {"user_input":"What is the notice period?","response":"30 days.","retrieved_contexts":["Clause 12.1"],"reference":"30 days written notice","metadata":{"topic":"termination"}}

                {"question":"Second?","groundTruth":"Yes."}
                """);

            IReadOnlyList<RagTestCase> cases = await RagEvalDataset.LoadAsync(path);

            Assert.Equal(2, cases.Count);
            Assert.Equal("What is the notice period?", cases[0].Question);
            Assert.Equal("30 days.", cases[0].Answer);
            Assert.Equal(["Clause 12.1"], cases[0].Contexts);
            Assert.Equal("30 days written notice", cases[0].GroundTruth);
            Assert.Equal("termination", cases[0].Metadata!["topic"]);
            Assert.True(cases[0].HasPipelineOutput);
            Assert.False(cases[1].HasPipelineOutput);
            Assert.Throws<InvalidOperationException>(() => cases[1].ToEvaluationInput());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task LoadCsv_ParsesQuotedMultilineFieldsAndJsonContexts()
    {
        string dir = TestData.TempDir();
        try
        {
            string path = Path.Combine(dir, "cases.csv");
            await File.WriteAllTextAsync(path,
                "question,answer,contexts,ground_truth,topic\r\n" +
                "\"What, exactly?\",\"Line one\nline two\",\"[\"\"chunk A\"\",\"\"chunk B\"\"]\",\"He said \"\"30\"\"\",legal\r\n" +
                "Plain?,Yes,single context,,\r\n");

            IReadOnlyList<RagTestCase> cases = await RagEvalDataset.LoadAsync(path);

            Assert.Equal(2, cases.Count);
            Assert.Equal("What, exactly?", cases[0].Question);
            Assert.Equal("Line one\nline two", cases[0].Answer);
            Assert.Equal(["chunk A", "chunk B"], cases[0].Contexts);
            Assert.Equal("He said \"30\"", cases[0].GroundTruth);
            Assert.Equal("legal", cases[0].Metadata!["topic"]);
            Assert.Equal(["single context"], cases[1].Contexts);
            Assert.Null(cases[1].GroundTruth);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SaveJsonl_RoundTrips()
    {
        string dir = TestData.TempDir();
        try
        {
            string path = Path.Combine(dir, "out", "cases.jsonl");
            RagTestCase[] cases = [new() { Question = "Q?", GroundTruth = "A.", ReferenceContexts = ["source"] }];

            await RagEvalDataset.SaveJsonlAsync(cases, path);
            IReadOnlyList<RagTestCase> loaded = await RagEvalDataset.LoadAsync(path);

            Assert.Equal("Q?", loaded[0].Question);
            Assert.Equal(["source"], loaded[0].ReferenceContexts);
            Assert.DoesNotContain("\"answer\"", await File.ReadAllTextAsync(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task EvaluatePipelineAsync_RunsPipelineThenEvaluatesInOrder()
    {
        RagEvaluator evaluator = new RagEvaluatorBuilder().UseJudge(FakeJudge.AllPerfect()).Build();
        RagTestCase[] cases = [new() { Question = "one", GroundTruth = "g" }, new() { Question = "two", GroundTruth = "g" }];
        int calls = 0;

        IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluatePipelineAsync(cases, async (testCase, ct) =>
        {
            Interlocked.Increment(ref calls);
            await Task.Yield();
            return new RagPipelineOutput($"answer {testCase.Question}", ["ctx"]);
        });

        Assert.Equal(2, calls);
        Assert.Equal(["one", "two"], results.Select(r => r.Input.Question));
        Assert.Equal("answer two", results[1].Input.Answer);
        Assert.Equal("g", results[1].Input.GroundTruth);
        Assert.Equal(1.0, results[0].ContextRecall);
    }

    [Fact]
    public async Task Generator_ProducesDedupedCasesWithReferenceContext()
    {
        string chunk = new string('x', 250);
        var judge = new FakeJudge().On("evaluation dataset", """
            {"pairs":[{"question":"What is x?","answer":"x is x."},{"question":"what is x?","answer":"dup"},{"question":"","answer":"skip"}]}
            """);

        var generator = new RagTestsetGenerator(judge, new RagTestsetGeneratorOptions { QuestionsPerChunk = 3 });
        IReadOnlyList<RagTestCase> cases = await generator.GenerateAsync([chunk, "too short"]);

        RagTestCase testCase = Assert.Single(cases);
        Assert.Equal("What is x?", testCase.Question);
        Assert.Equal("x is x.", testCase.GroundTruth);
        Assert.Equal([chunk], testCase.ReferenceContexts);
        Assert.Equal(1, judge.Calls);
    }

    [Fact]
    public async Task Generator_FromDocuments_RecordsSource()
    {
        var judge = new FakeJudge().On("evaluation dataset", """{"pairs":[{"question":"Q","answer":"A"}]}""");
        var generator = new RagTestsetGenerator(judge, new RagTestsetGeneratorOptions { MinChunkLength = 1, QuestionsPerChunk = 1 });

        IReadOnlyList<RagTestCase> cases = await generator.GenerateFromDocumentsAsync([new("policy.md", "Refunds take 30 days.")]);

        Assert.Equal("policy.md", Assert.Single(cases).Metadata!["source"]);
    }

    [Fact]
    public void SplitIntoChunks_RespectsSizeAndPrefersParagraphs()
    {
        string text = string.Join("\n\n", Enumerable.Range(0, 20).Select(i => $"Paragraph {i}. " + new string('a', 80)));

        IReadOnlyList<string> chunks = RagTestsetGenerator.SplitIntoChunks(text, chunkSize: 300, overlap: 50);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Length <= 300));
        Assert.StartsWith("Paragraph 0.", chunks[0]);
        Assert.Contains("Paragraph 19.", chunks[^1]);
    }
}
