using RagEval.Models;

namespace RagEval.Datasets;

/// <summary>
/// One entry of an evaluation dataset. A golden dataset usually holds the <see cref="Question"/>
/// and <see cref="GroundTruth"/>; <see cref="Answer"/> and <see cref="Contexts"/> are filled in by
/// running your RAG pipeline (see <see cref="RagEvalDatasetExtensions.EvaluatePipelineAsync"/>),
/// or are already present when the dataset records a previous pipeline run.
/// </summary>
public sealed class RagTestCase
{
    /// <summary>The question to ask the pipeline.</summary>
    public required string Question { get; init; }

    /// <summary>The reference answer, if known. Needed by ground-truth metrics such as ContextRecall.</summary>
    public string? GroundTruth { get; init; }

    /// <summary>The pipeline's answer, if this dataset records a run.</summary>
    public string? Answer { get; init; }

    /// <summary>The chunks the pipeline retrieved, if this dataset records a run.</summary>
    public IReadOnlyList<string>? Contexts { get; init; }

    /// <summary>The source passages the question was written from (e.g. by <see cref="Generation.RagTestsetGenerator"/>), for reference.</summary>
    public IReadOnlyList<string>? ReferenceContexts { get; init; }

    /// <summary>Free-form labels such as a category or source document, carried through unchanged.</summary>
    public Dictionary<string, string>? Metadata { get; init; }

    /// <summary>True when this case already has an answer and retrieved contexts and can be evaluated as-is.</summary>
    public bool HasPipelineOutput => Answer is not null && Contexts is not null;

    /// <summary>Converts this case into an evaluation input using its recorded <see cref="Answer"/> and <see cref="Contexts"/>.</summary>
    /// <exception cref="InvalidOperationException">The case has no answer or no contexts.</exception>
    public RagEvaluationInput ToEvaluationInput()
    {
        if (!HasPipelineOutput)
        {
            throw new InvalidOperationException(
                $"Test case \"{Question}\" has no answer and contexts. Run your pipeline first, e.g. with EvaluatePipelineAsync.");
        }

        return ToEvaluationInput(Answer!, Contexts!);
    }

    /// <summary>Converts this case into an evaluation input using a fresh pipeline answer and contexts.</summary>
    public RagEvaluationInput ToEvaluationInput(string answer, IReadOnlyList<string> contexts)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(contexts);

        return new RagEvaluationInput
        {
            Question = Question,
            Answer = answer,
            Contexts = contexts,
            GroundTruth = GroundTruth
        };
    }
}

/// <summary>What a RAG pipeline produced for one question.</summary>
/// <param name="Answer">The generated answer.</param>
/// <param name="Contexts">The retrieved chunks the answer was generated from.</param>
public sealed record RagPipelineOutput(string Answer, IReadOnlyList<string> Contexts);
