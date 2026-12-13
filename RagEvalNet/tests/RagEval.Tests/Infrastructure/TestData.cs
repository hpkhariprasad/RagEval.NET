using RagEval.Models;

namespace RagEval.Tests.Infrastructure;

internal static class TestData
{
    public static RagEvaluationResult Result(string question, double? faithfulness, double? relevance = 0.9, Dictionary<string, double?>? extra = null)
    {
        var result = new RagEvaluationResult
        {
            Input = new RagEvaluationInput { Question = question, Answer = "answer to " + question, Contexts = ["ctx"] },
            Faithfulness = faithfulness,
            AnswerRelevance = relevance
        };
        result.Scores["Faithfulness"] = faithfulness;
        result.Reasoning["Faithfulness"] = $"reason for {question}";
        foreach ((string name, double? score) in extra ?? [])
        {
            result.Scores[name] = score;
        }

        return result;
    }

    public static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "rageval-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
