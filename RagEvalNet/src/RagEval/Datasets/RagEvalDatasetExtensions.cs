using RagEval.Models;

namespace RagEval.Datasets;

/// <summary>Runs a RAG pipeline over a dataset and evaluates what it produced.</summary>
public static class RagEvalDatasetExtensions
{
    /// <summary>
    /// For each test case, calls <paramref name="pipeline"/> to get an answer and the retrieved
    /// contexts, then evaluates the result. Pipeline calls run at most
    /// <paramref name="maxPipelineConcurrency"/> at a time; judge calls are bounded separately by the
    /// evaluator. Results are returned in dataset order.
    /// </summary>
    /// <param name="evaluator">The evaluator.</param>
    /// <param name="cases">The dataset, e.g. from <see cref="RagEvalDataset.LoadAsync"/>.</param>
    /// <param name="pipeline">Your RAG pipeline: question in, answer and retrieved contexts out.</param>
    /// <param name="maxPipelineConcurrency">How many pipeline calls may run at once. Defaults to 4.</param>
    /// <param name="ct">Token used to cancel the run.</param>
    public static async Task<IReadOnlyList<RagEvaluationResult>> EvaluatePipelineAsync(
        this RagEvaluator evaluator,
        IReadOnlyList<RagTestCase> cases,
        Func<RagTestCase, CancellationToken, Task<RagPipelineOutput>> pipeline,
        int maxPipelineConcurrency = 4,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(pipeline);
        if (maxPipelineConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPipelineConcurrency), maxPipelineConcurrency, "Must be at least 1.");
        }

        using SemaphoreSlim limiter = new(maxPipelineConcurrency, maxPipelineConcurrency);

        async Task<RagEvaluationResult> RunAsync(RagTestCase testCase)
        {
            RagPipelineOutput output;
            await limiter.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                output = await pipeline(testCase, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"The pipeline returned null for \"{testCase.Question}\".");
            }
            finally
            {
                limiter.Release();
            }

            return await evaluator.EvaluateAsync(testCase.ToEvaluationInput(output.Answer, output.Contexts), ct).ConfigureAwait(false);
        }

        return await Task.WhenAll(cases.Select(RunAsync)).ConfigureAwait(false);
    }

    /// <summary>
    /// Evaluates a dataset whose cases already record the pipeline's answer and contexts.
    /// </summary>
    /// <exception cref="InvalidOperationException">A case has no answer or contexts.</exception>
    public static Task<IReadOnlyList<RagEvaluationResult>> EvaluateDatasetAsync(
        this RagEvaluator evaluator,
        IReadOnlyList<RagTestCase> cases,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        return evaluator.EvaluateBatchAsync(cases.ToEvaluationInputs(), ct);
    }
}
