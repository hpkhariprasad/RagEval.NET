# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [2.0.0] - 2026-12-13

### Breaking changes

These change existing behaviour. The first three affect most users.

- **Judge failures are no longer silent null scores.** Built-in metric evaluators no longer catch
  exceptions thrown by the judge. When evaluating through `RagEvaluator`, a failed judge request
  (after retries) still yields a null score, but the error is now recorded in
  `RagEvaluationResult.Errors` and named in threshold failures. Code that calls an evaluator
  directly (e.g. `new FaithfulnessEvaluator().EvaluateAsync(...)`) now sees the judge's exception;
  unparseable replies still return a null score.
- **Retries are on by default.** Failed judge requests are retried up to 3 attempts with
  exponential backoff, so a run against a failing provider takes longer before reporting errors.
  Restore the old behaviour with `.WithRetryPolicy(RetryPolicy.None)`.
- **`WithMaxConcurrency` now caps judge requests across every input, metric and claim.**
  Previously it only limited how many metrics ran at once, so a batch could send far more
  requests than the configured number. Runs with the same setting may now be slower but stay
  inside rate limits; raise the value if you relied on the old throughput.
- **Thresholds are validated at `Build()`.** A threshold for a metric that is not evaluated now
  throws `InvalidOperationException` instead of failing every result.
- **CSV export columns (schema 1.1).** `Errors`, `JudgeCalls`, `InputTokens`, `OutputTokens`,
  `DurationMs` and a score/reasoning column pair per opt-in or custom metric are appended after
  the existing columns. Consumers that check the exact header row need updating; column positions
  of the existing columns are unchanged.
- **`IMetricEvaluator` gained `HigherIsBetter`** (a default interface member returning true), and
  `RagEvaluationResult`'s four typed score properties are now views over the new `Scores`
  dictionary. Existing implementations and object initialisers keep compiling.

### Added

- **Reliability.** Judge requests are retried with exponential backoff and jitter on rate limits
  (429), server errors (5xx), timeouts and network failures, honouring `Retry-After`
  (`RetryPolicy`, `RetryingJudge`, `WithRetryPolicy`; 3 attempts by default).
- Tolerant judge response parsing (`JudgeJson`): replies wrapped in markdown code fences or
  surrounded by prose are still parsed. `judge.CompleteJsonAsync<T>()` helper for custom metrics.
- `RagEvaluationResult.Errors` records judge failures per metric, so outages are no longer
  reported as low scores; threshold failures and assertion diffs name the error.
- **Metric selection and custom metrics:** `WithMetrics`, `AddMetric`, `AddRubricMetric`
  (plain-language criteria scored 1-5), `WithThreshold(name, value)`, `RagEvaluationResult.Scores`
  / `Score(name)`, `RagEvaluationSummary.Averages` / `Average(name)`, and `IMetricEvaluator.HigherIsBetter`.
- **New opt-in metrics:** `AnswerCorrectness`, `ContextEntityRecall` and `NoiseSensitivity`
  (lower is better; its threshold is a maximum).
- **Embedding-based answer relevance** in RagEval.Extensions.AI (`UseEmbeddingAnswerRelevance`).
- **Baseline regression gate:** `RagEvalBaseline.Compare`, `CompareToBaselineAsync`,
  `AssertNoRegressionAsync`, `RagEvalRegressionException`, and `RagEvalJsonExport.LoadAsync`.
- **Reports:** Markdown and self-contained HTML exporters (`RagEvalExportFormat.Markdown`/`Html`,
  `ExportByExtensionAsync`) and `WriteStepSummaryAsync` for the GitHub Actions job summary.
- **Cost and observability:** per-result and per-batch judge usage (`EvaluationUsage`: calls,
  tokens, duration, `EstimateCost`), `IUsageReportingJudge`, and OpenTelemetry traces and metrics
  under the `RagEval` source/meter (`RagEvalTelemetry`).
- **Judge caching:** `WithCache` with `InMemoryJudgeCache` and `FileJudgeCache`.
- **Datasets:** `RagEvalDataset` loads JSON Lines, JSON and CSV (RagEval.NET or RAGAS field
  names) and saves JSON Lines; `EvaluatePipelineAsync` runs your pipeline over a dataset and
  evaluates the output; `EvaluateDatasetAsync` evaluates recorded runs.
- **Test-set generation:** `RagTestsetGenerator` writes question/answer pairs from your documents.
- **Dependency injection:** `services.AddRagEval(...)` in RagEval.Extensions.AI, falling back to
  the registered `IChatClient` as the judge.
- **CLI:** the `RagEval.Cli` .NET tool (`rageval evaluate | compare | report | generate | metrics`)
  runs the quality gate without test code and exits non-zero on failure.
- `UseOpenAI(apiKey, model, endpoint)` for OpenAI-compatible servers such as Ollama or vLLM.
- `RagEvaluator.Metrics`, `Thresholds`, `LowerIsBetterMetrics`, `Judge` and `CheckThresholds`.

### Changed

- JSON export schema 1.1 (additive): results gain `scores`, `errors` and `usage`; the summary
  gains `averages`, `resultsWithErrors` and `usage`. Schema 1.0 documents still load.
- `MetricNames` is now public.
- README: Claude examples use the current model IDs, and the Codecov badge points at this repository.
- The publish workflow now packs RagEval.Extensions.AI and RagEval.Cli as well as RagEval.NET.

## [1.1.0] - 2026-07-10

### Added

- `RagEval.Extensions.AI` package: `ExtensionsAIJudge` and the `UseExtensionsAI` builder
  extension adapt any Microsoft.Extensions.AI `IChatClient` into an `ILlmJudge`, so any
  M.E.AI-compatible provider (Anthropic Claude, Azure OpenAI, OpenAI, Ollama, Mistral, ...)
  works as the LLM judge with zero custom code.
- README section on Microsoft.Extensions.AI usage, including an Anthropic Claude example
  built on the official Anthropic C# SDK's `AsIChatClient()` adapter.
- Versioned, documented export schemas: the JSON export now emits a stable camelCase
  `RagEvalJsonExport` document (`schemaVersion`, `generatedAt`, `summary`, `results`), and the
  CSV column set is versioned with an append-only guarantee. Current versions are exposed via
  `RagEvalExportSchema`.
- Fluent threshold assertions for CI pipelines: `results.Assert(m => m.Faithfulness >= 0.8)`
  and `summary.Assert(s => s.AvgFaithfulness >= 0.85)` (in `RagEval.Assertions`) throw a
  `RagEvalAssertionException` whose message diffs each failed assertion against the actual
  scores of every failing result. README gains a GitHub Actions "fail the build if RAG quality
  regresses" example.

### Changed

- **Breaking (JSON export):** `JsonRagEvalExporter` no longer writes a bare PascalCase array of
  results; it writes the versioned camelCase envelope described in the README (schema v1.0).

## [1.0.0] - 2026-07-01

### Added

- Initial release of RagEval.NET.
- `RagEvaluator` and fluent `RagEvaluatorBuilder` for scoring RAG pipeline output.
- Four LLM-as-judge metrics: `FaithfulnessEvaluator`, `AnswerRelevanceEvaluator`,
  `ContextPrecisionEvaluator`, and `ContextRecallEvaluator`.
- `ILlmJudge` abstraction with `AzureOpenAIJudge` and `OpenAIJudge` implementations.
- Single (`EvaluateAsync`) and batch (`EvaluateBatchAsync`) evaluation, with
  `IReadOnlyList<RagEvaluationResult>.GetSummary()` for aggregate scoring.
- xUnit test suite covering happy path, partial score, zero score, unparseable judge
  responses, and cancellation for every metric.
- Sample console app demonstrating single and batch evaluation against Azure OpenAI.
