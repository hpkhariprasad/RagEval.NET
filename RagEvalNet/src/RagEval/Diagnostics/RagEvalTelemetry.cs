using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace RagEval.Diagnostics;

/// <summary>
/// OpenTelemetry-compatible instrumentation. RagEval.NET emits traces through an
/// <see cref="ActivitySource"/> and metrics through a <see cref="Meter"/>, both named
/// <see cref="SourceName"/>. Subscribe with
/// <c>.AddSource(RagEvalTelemetry.SourceName)</c> and <c>.AddMeter(RagEvalTelemetry.SourceName)</c>
/// on your OpenTelemetry tracer and meter providers. Nothing is recorded unless a listener is attached.
/// </summary>
/// <remarks>
/// Spans: <c>rageval.evaluate</c> (one per input), <c>rageval.metric</c> (one per metric per input)
/// and <c>rageval.judge</c> (one per judge request).
/// Instruments: <c>rageval.judge.calls</c>, <c>rageval.judge.cache_hits</c>,
/// <c>rageval.judge.errors</c>, <c>rageval.judge.duration</c> (ms),
/// <c>rageval.judge.tokens</c> (tagged <c>rageval.token.type</c> = input/output) and
/// <c>rageval.metric.score</c> (tagged <c>rageval.metric</c>).
/// </remarks>
public static class RagEvalTelemetry
{
    /// <summary>The name of the <see cref="ActivitySource"/> and <see cref="Meter"/>.</summary>
    public const string SourceName = "RagEval";

    private static readonly string Version =
        typeof(RagEvalTelemetry).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    internal static readonly ActivitySource ActivitySource = new(SourceName, Version);

    internal static readonly Meter Meter = new(SourceName, Version);

    internal static readonly Counter<long> JudgeCalls =
        Meter.CreateCounter<long>("rageval.judge.calls", description: "Judge requests sent to the model, retries included.");

    internal static readonly Counter<long> JudgeCacheHits =
        Meter.CreateCounter<long>("rageval.judge.cache_hits", description: "Judge requests answered from the cache.");

    internal static readonly Counter<long> JudgeErrors =
        Meter.CreateCounter<long>("rageval.judge.errors", description: "Judge requests that threw.");

    internal static readonly Histogram<double> JudgeDuration =
        Meter.CreateHistogram<double>("rageval.judge.duration", unit: "ms", description: "Latency of a single judge request.");

    internal static readonly Counter<long> JudgeTokens =
        Meter.CreateCounter<long>("rageval.judge.tokens", unit: "{token}", description: "Tokens consumed by judge requests.");

    internal static readonly Histogram<double> MetricScore =
        Meter.CreateHistogram<double>("rageval.metric.score", description: "Metric scores produced by evaluations (0.0-1.0).");
}
