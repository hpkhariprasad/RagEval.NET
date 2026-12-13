using System.Diagnostics;
using RagEval.Diagnostics;

namespace RagEval.Judges;

/// <summary>
/// Innermost judge decorator: records every request (and every retry attempt) to the current
/// <see cref="UsageAccumulator"/>, and emits a <c>rageval.judge</c> span and judge metrics.
/// </summary>
internal sealed class InstrumentedJudge : ILlmJudge
{
    private readonly ILlmJudge _inner;
    private readonly string? _model;

    public InstrumentedJudge(ILlmJudge inner, string? model)
    {
        _inner = inner;
        _model = model;
    }

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        using Activity? activity = RagEvalTelemetry.ActivitySource.StartActivity("rageval.judge", ActivityKind.Client);
        if (_model is not null)
        {
            activity?.SetTag("gen_ai.request.model", _model);
        }

        long started = Stopwatch.GetTimestamp();
        try
        {
            JudgeCompletion completion = _inner is IUsageReportingJudge usageJudge
                ? await usageJudge.CompleteWithUsageAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false)
                : new JudgeCompletion(await _inner.CompleteAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false));

            UsageAccumulator.Current?.RecordCall(failed: false, completion.InputTokens, completion.OutputTokens);
            Record(started, failed: false, completion.InputTokens, completion.OutputTokens, activity);
            return completion.Text ?? string.Empty;
        }
        catch (Exception ex)
        {
            UsageAccumulator.Current?.RecordCall(failed: true, null, null);
            Record(started, failed: true, null, null, activity);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            activity?.SetTag("error.type", ex.GetType().FullName);
            throw;
        }
    }

    private void Record(long started, bool failed, long? inputTokens, long? outputTokens, Activity? activity)
    {
        double elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        KeyValuePair<string, object?> modelTag = new("gen_ai.request.model", _model);

        RagEvalTelemetry.JudgeCalls.Add(1, modelTag);
        RagEvalTelemetry.JudgeDuration.Record(elapsedMs, modelTag);
        if (failed)
        {
            RagEvalTelemetry.JudgeErrors.Add(1, modelTag);
        }

        if (inputTokens is not null)
        {
            RagEvalTelemetry.JudgeTokens.Add(inputTokens.Value, modelTag, new("rageval.token.type", "input"));
            activity?.SetTag("gen_ai.usage.input_tokens", inputTokens.Value);
        }

        if (outputTokens is not null)
        {
            RagEvalTelemetry.JudgeTokens.Add(outputTokens.Value, modelTag, new("rageval.token.type", "output"));
            activity?.SetTag("gen_ai.usage.output_tokens", outputTokens.Value);
        }
    }
}
