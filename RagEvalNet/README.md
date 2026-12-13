# RagEval.NET


[![codecov](https://codecov.io/gh/hpkhariprasad/RagEval.NET/branch/main/graph/badge.svg)](https://codecov.io/gh/hpkhariprasad/RagEval.NET)

RagEval.NET is a .NET 8 library for evaluating the **output quality** of Retrieval-Augmented
Generation (RAG) pipelines. It uses an LLM-as-judge pattern — a language model scores a
question, an answer, and the retrieved context chunks against RAG-specific metrics (four by
default, seven built in, plus any you define) and returns structured scores with reasoning.

RagEval.NET is an **evaluation layer**, not a pipeline builder. It doesn't retrieve documents,
call embedding models, or orchestrate prompts for you — it plugs in *after* your RAG pipeline
has produced an answer, and tells you how good that answer actually is.

## How this differs from other libraries

**vs. RAGSharp** — RAGSharp (and similar frameworks) helps you *build* a RAG pipeline:
chunking, embedding, retrieval, and generation. RagEval.NET does not build pipelines; it
*evaluates* whatever a pipeline (RAGSharp, Semantic Kernel, Kernel Memory, or a hand-rolled
implementation) produces. Use RAGSharp to build the pipeline, then use RagEval.NET to test it.

**vs. Semantic Kernel / Kernel Memory** — These are general-purpose orchestration and memory
frameworks that can be used to build RAG pipelines among other things. RagEval.NET has one job:
scoring RAG output quality. It has no opinion on how you built your pipeline.

**vs. Python RAGAS** — RAGAS pioneered LLM-as-judge scoring for RAG (faithfulness, answer
relevance, context precision/recall) in the Python ecosystem. RagEval.NET implements the same
core metrics natively for .NET, with first-class Azure OpenAI support, async/await throughout,
and a fluent builder API idiomatic to .NET — no Python interop required.

## How It Compares to Python RAGAS

| Feature                  | RagEval.NET  | Python RAGAS |
|--------------------------|--------------|--------------|
| Language                 | .NET 8 (C#)  | Python       |
| Azure OpenAI native      | ✅           | Partial      |
| Semantic Kernel fit      | ✅           | ❌           |
| M.Extensions.AI support  | ✅           | ❌           |
| LLM-as-judge             | ✅           | ✅           |
| Metrics (core 4)         | ✅           | ✅           |
| Answer correctness, entity recall, noise sensitivity | ✅ | ✅ |
| Custom / rubric metrics  | ✅           | ✅           |
| Test-set generation      | ✅ (basic)   | ✅           |
| CI threshold assertions  | ✅           | ❌           |
| Baseline regression gate | ✅           | ❌           |
| JSON/CSV/Markdown/HTML reports | ✅     | Partial      |
| CLI quality gate         | ✅           | ❌           |

RagEval.NET does not aim to replicate every RAGAS feature. It focuses on the metrics most
critical to production RAG quality and adds .NET-native features — Microsoft.Extensions.AI
compatibility and deep Azure OpenAI integration — that Python RAGAS cannot offer in a .NET
pipeline. CI threshold assertions (see [CI Pipeline Integration](#ci-pipeline-integration)) and
structured export (see [Export results](#export-results)) already ship today, not as a roadmap
item.

## Installation

```bash
dotnet add package RagEval.NET
```

### Upgrading from 1.x

2.0 is source-compatible for typical use, but changes three behaviours: judge failures are
recorded in `result.Errors` rather than silently scoring `null`, failed judge requests are retried
by default (`.WithRetryPolicy(RetryPolicy.None)` turns this off), and `WithMaxConcurrency` now
caps every judge request, not just concurrent metrics. CSV exports gain columns after the existing
ones. See the [changelog](https://github.com/hpkhariprasad/RagEval.NET/blob/main/RagEvalNet/CHANGELOG.md) for the full list.

## Quickstart

```csharp
using RagEval;
using RagEval.Models;

var evaluator = new RagEvaluatorBuilder()
    .UseAzureOpenAI(endpoint, apiKey, deploymentName)
    .WithJudgeModel("gpt-4o")
    .WithMaxConcurrency(5)
    .Build();

var input = new RagEvaluationInput
{
    Question    = "What is the notice period for termination?",
    Answer      = "The notice period is 30 days.",
    Contexts    = new[] { "...clause 12.1...", "...clause 12.2..." },
    GroundTruth = "30 days written notice per clause 12.1" // optional
};

RagEvaluationResult result = await evaluator.EvaluateAsync(input);

Console.WriteLine(result.Faithfulness);      // e.g. 1.0
Console.WriteLine(result.AnswerRelevance);   // e.g. 0.93
Console.WriteLine(result.ContextPrecision);  // e.g. 0.5
Console.WriteLine(result.ContextRecall);     // e.g. 1.0 (null if GroundTruth was omitted)
Console.WriteLine(result.Reasoning["Faithfulness"]);
```

## Metrics

| Metric | What it measures | Score interpretation | Requires GroundTruth |
|---|---|---|---|
| **Faithfulness** | Fraction of factual claims in the answer that are supported by the retrieved context. Catches hallucination. | 1.0 = every claim is grounded in context. 0.0 = the answer is entirely unsupported. | No |
| **AnswerRelevance** | Average similarity between the question and questions reverse-engineered from the answer. Catches off-topic or padded answers. | 1.0 = the answer is tightly focused on the question. Low scores indicate rambling or off-topic answers. | No |
| **ContextPrecision** | Fraction of retrieved context chunks that actually contributed to the answer. Catches noisy retrieval. | 1.0 = every retrieved chunk was useful. Low scores indicate the retriever is returning irrelevant chunks. | No |
| **ContextRecall** | Fraction of claims in a reference (ground truth) answer that are covered by the retrieved context. Catches incomplete retrieval. | 1.0 = the context contains everything needed to reproduce the ground truth. `null` if no `GroundTruth` was supplied. | Yes |

Each score is a `double?` in the range `0.0`–`1.0`, or `null` if the judge's response could not
be parsed or the metric could not be evaluated (e.g. `ContextRecall` with no `GroundTruth`). The
`Reasoning` dictionary on `RagEvaluationResult` explains how each score was derived, keyed by
metric name (`"Faithfulness"`, `"AnswerRelevance"`, `"ContextPrecision"`, `"ContextRecall"`).

### Opt-in metrics

These need a `GroundTruth` (they return `null` without one) and are enabled with `WithMetrics`:

| Metric | What it measures | Score interpretation |
|---|---|---|
| **AnswerCorrectness** | Factual F1 between the answer and the ground truth: correct claims vs. incorrect claims vs. missing claims. | 1.0 = the answer states everything in the ground truth and nothing that contradicts it. |
| **ContextEntityRecall** | Fraction of the ground truth's entities (names, dates, amounts, identifiers) that appear in the retrieved context. | 1.0 = every specific fact needed was retrieved. |
| **NoiseSensitivity** | Fraction of the answer's claims that are wrong yet supported by a retrieved chunk, i.e. the answer was misled by noisy context. | **Lower is better.** 0.0 = no incorrect claim came from the context. Its threshold is a maximum. |

### Choosing metrics

```csharp
using RagEval.Metrics;

var evaluator = new RagEvaluatorBuilder()
    .UseOpenAI(apiKey, "gpt-4o")
    .WithMetrics(MetricNames.Faithfulness, MetricNames.AnswerCorrectness, MetricNames.NoiseSensitivity)
    .Build();

RagEvaluationResult result = await evaluator.EvaluateAsync(input);
double? correctness = result.Score(MetricNames.AnswerCorrectness);
```

Leaving out metrics you don't need saves judge calls. `result.Scores` holds every evaluated
metric by name; a metric that was evaluated but couldn't be scored has a `null` value, and one
that wasn't evaluated has no entry. The four typed properties (`result.Faithfulness`, ...) still work.

### Custom metrics

Describe what a good answer looks like in plain language and let the judge score it from 1 to 5
(normalised to 0.0–1.0):

```csharp
var evaluator = new RagEvaluatorBuilder()
    .UseOpenAI(apiKey, "gpt-4o")
    .AddRubricMetric("Tone", "Polite and concise. Never promises a refund or a delivery date.")
    .AddRubricMetric("Citations", "Cites the clause number of every contractual fact it states.", includeContexts: true)
    .WithThreshold("Tone", 0.75)
    .Build();
```

For full control, implement `IMetricEvaluator` and register it with `AddMetric`. The judge
helper `judge.CompleteJsonAsync<T>(prompt)` sends a prompt and parses the JSON reply for you:

```csharp
public sealed class ConcisenessMetric : IMetricEvaluator
{
    public string MetricName => "Conciseness";

    public Task<MetricEvaluationOutcome> EvaluateAsync(RagEvaluationInput input, ILlmJudge judge, CancellationToken ct = default)
    {
        int words = input.Answer.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        double score = words <= 60 ? 1.0 : Math.Max(0, 1 - (words - 60) / 140.0);
        return Task.FromResult(new MetricEvaluationOutcome(score, $"{words} words."));
    }
}

builder.AddMetric(new ConcisenessMetric());
```

A custom metric with the same name as a built-in replaces it. Set `HigherIsBetter => false` on
metrics where lower is better, and their thresholds become maximums.

## Azure OpenAI setup

1. Create an Azure OpenAI resource and deploy a chat-completion model (e.g. `gpt-4o`).
2. Note your resource **endpoint** (e.g. `https://my-resource.openai.azure.com/`), **API key**,
   and **deployment name** from the Azure Portal.
3. Configure the evaluator:

   ```csharp
   var evaluator = new RagEvaluatorBuilder()
       .UseAzureOpenAI(
           endpoint: Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT")!,
           apiKey: Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY")!,
           deploymentName: Environment.GetEnvironmentVariable("AZURE_OPENAI_DEPLOYMENT")!)
       .Build();
   ```

   `WithJudgeModel` is optional metadata — since an Azure deployment name can differ from the
   underlying model name, it lets you record which model actually backs the deployment for your
   own diagnostics (exposed via `evaluator.JudgeModel`).

Prefer plain OpenAI instead? Use `.UseOpenAI(apiKey, model)` in place of `.UseAzureOpenAI(...)`.

## Using with Microsoft.Extensions.AI

The optional `RagEval.Extensions.AI` package adapts any [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai)
`IChatClient` into an `ILlmJudge`, so RagEval.NET can use Anthropic Claude, Azure OpenAI, OpenAI,
Ollama, Mistral, or any future provider that ships an `IChatClient` implementation — all through
the same `RagEvaluatorBuilder`. The base `RagEval.NET` package has no dependency on
Microsoft.Extensions.AI; you only pull it in if you want this flexibility.

```bash
dotnet add package RagEval.Extensions.AI
```

Anthropic Claude as the judge, via the official [Anthropic C# SDK](https://www.nuget.org/packages/Anthropic)
(also requires `dotnet add package Anthropic`, which ships an `AsIChatClient()` adapter):

```csharp
using Anthropic;
using Microsoft.Extensions.AI;
using RagEval;
using RagEval.Extensions.AI;

// Reads the ANTHROPIC_API_KEY environment variable.
IChatClient claude = new AnthropicClient().AsIChatClient("claude-opus-5-5");

var evaluator = new RagEvaluatorBuilder()
    .UseExtensionsAI(claude)
    .WithJudgeModel("claude-opus-5-5")
    .WithMaxConcurrency(5)
    .Build();
```

`claude-opus-5-5` is Anthropic's most capable Opus-tier model and makes an excellent judge; for
high-volume evaluation runs, `claude-sonnet-5-5` offers near-Opus quality at lower cost, and
`claude-haiku-5-5` is the fastest and cheapest option.

Local-first evaluation with [Ollama](https://learn.microsoft.com/dotnet/ai/quickstarts/quickstart-ollama)
(also requires `dotnet add package OllamaSharp`, which implements `IChatClient` directly):

```csharp
using Microsoft.Extensions.AI;
using OllamaSharp;
using RagEval;
using RagEval.Extensions.AI;

IChatClient ollama = new OllamaApiClient(new Uri("http://localhost:11434"), "llama3.1");

var evaluator = new RagEvaluatorBuilder()
    .UseExtensionsAI(ollama)
    .WithMaxConcurrency(5)
    .Build();
```

Azure OpenAI via `IChatClient` (useful if you already have an `IChatClient` pipeline configured,
e.g. with caching, logging, or telemetry middleware — also requires
`dotnet add package Microsoft.Extensions.AI.OpenAI`, which provides the `AsIChatClient()` adapter):

```csharp
using Azure.AI.OpenAI;
using Microsoft.Extensions.AI;
using RagEval;
using RagEval.Extensions.AI;

IChatClient chatClient = new AzureOpenAIClient(new Uri(endpoint), new AzureKeyCredential(apiKey))
    .GetChatClient(deploymentName)
    .AsIChatClient();

var evaluator = new RagEvaluatorBuilder()
    .UseExtensionsAI(chatClient)
    .WithMaxConcurrency(5)
    .Build();
```

### Embedding-based answer relevance

By default, answer relevance asks the judge to rate question similarity. With an
`IEmbeddingGenerator` you can score it with cosine similarity instead, as RAGAS does. This needs
one judge call instead of four, and gives the same score for the same text every time (this
example also needs `dotnet add package Microsoft.Extensions.AI.OpenAI` for `AsIEmbeddingGenerator()`):

```csharp
IEmbeddingGenerator<string, Embedding<float>> embeddings =
    new OpenAI.Embeddings.EmbeddingClient("text-embedding-3-small", apiKey).AsIEmbeddingGenerator();

var evaluator = new RagEvaluatorBuilder()
    .UseExtensionsAI(chatClient)
    .UseEmbeddingAnswerRelevance(embeddings)
    .Build();
```

### Dependency injection

`AddRagEval` registers a singleton `RagEvaluator`. If you don't configure a judge, it uses the
`IChatClient` already registered in the container:

```csharp
builder.Services.AddChatClient(new AnthropicClient().AsIChatClient("claude-sonnet-5-5"));
builder.Services.AddRagEval(rag => rag
    .WithJudgeModel("claude-sonnet-5-5")
    .WithMetrics(MetricNames.Faithfulness, MetricNames.AnswerRelevance)
    .WithCache(new FileJudgeCache(".rageval-cache")));

// Later, anywhere:
public sealed class QualityCheck(RagEvaluator evaluator) { /* ... */ }
```

## Batch evaluation

```csharp
var inputs = new List<RagEvaluationInput> { input1, input2, input3 };

IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluateBatchAsync(inputs);

RagEvaluationSummary summary = results.GetSummary();

Console.WriteLine($"Avg Faithfulness: {summary.AvgFaithfulness:F2}");
Console.WriteLine($"Avg Answer Relevance: {summary.AvgAnswerRelevance:F2}");
Console.WriteLine($"Avg Context Precision: {summary.AvgContextPrecision:F2}");
Console.WriteLine($"Avg Context Recall: {summary.AvgContextRecall:F2}");
Console.WriteLine($"Total evaluated: {summary.TotalEvaluated}");
```

`WithMaxConcurrency(n)` caps the number of judge requests in flight at once, across every
input, metric and claim being scored (default 3), so you can stay within your provider's rate
limits.

## Reliability

LLM judges fail in two ways: the request fails, or the reply isn't the JSON that was asked for.
RagEval.NET handles both so that neither one shows up as a low score.

- **Retries.** Rate limits (429), server errors (5xx), timeouts and network failures are retried
  with exponential backoff and jitter, honouring `Retry-After`. Errors such as an invalid API key
  fail immediately. The default is 3 attempts; tune it with
  `.WithRetryPolicy(new RetryPolicy { MaxAttempts = 5, InitialDelay = TimeSpan.FromSeconds(2) })`,
  or turn retries off with `RetryPolicy.None`.
- **Judge errors are reported, not scored.** If a judge request still fails after retries, the
  metric's score is `null` and the error is recorded in `result.Errors["Faithfulness"]`. Threshold
  failures and assertion diffs name the error, so a CI failure caused by a provider outage is
  obvious from the log. `summary.ResultsWithErrors` counts affected results.
- **Tolerant parsing.** Replies wrapped in a markdown code fence or surrounded by text
  ("Here is the JSON: …") are still parsed. Only a reply with no usable JSON yields a `null`
  score, with the reason in `result.Reasoning`.

## Cost, caching and observability

Each result records its judge usage, and the summary adds it up:

```csharp
RagEvaluationSummary summary = results.GetSummary();
EvaluationUsage usage = summary.Usage!;

Console.WriteLine($"{usage.JudgeCalls} judge calls, {usage.InputTokens} in / {usage.OutputTokens} out tokens");
Console.WriteLine($"≈ ${usage.EstimateCost(inputPricePerMillionTokens: 2.50m, outputPricePerMillionTokens: 10m):F2}");
```

Token counts come from the built-in OpenAI, Azure OpenAI and Microsoft.Extensions.AI judges. A
custom judge can report them by implementing `IUsageReportingJudge`.

**Caching.** `WithCache` stores judge replies keyed by a hash of the prompts and the judge model.
Re-running an unchanged dataset then costs nothing and gives the same scores. Use
`InMemoryJudgeCache`, or `FileJudgeCache` to keep the cache between runs (for example with
`actions/cache` in CI). Replies that aren't valid JSON are never cached.

```csharp
builder.WithJudgeModel("gpt-4o").WithCache(new FileJudgeCache(".rageval-cache"));
```

**OpenTelemetry.** RagEval.NET emits spans (`rageval.evaluate`, `rageval.metric`, `rageval.judge`)
and metrics (judge calls, latency, tokens, cache hits, errors, and metric scores) under the name
`RagEval`:

```csharp
services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(RagEvalTelemetry.SourceName))
    .WithMetrics(m => m.AddMeter(RagEvalTelemetry.SourceName));
```

## Datasets

Load a golden dataset from JSON Lines, JSON or CSV. Field names follow RagEval.NET
(`question`, `answer`, `contexts`, `groundTruth`) or Python RAGAS (`user_input`, `response`,
`retrieved_contexts`, `reference`), so existing RAGAS datasets load unchanged:

```jsonl
{"question": "What is the notice period?", "groundTruth": "30 days written notice per clause 12.1"}
{"question": "Can the contract be assigned?", "groundTruth": "Only with written consent.", "metadata": {"topic": "assignment"}}
```

Run your pipeline over it and evaluate the output in one call:

```csharp
using RagEval.Datasets;

IReadOnlyList<RagTestCase> cases = await RagEvalDataset.LoadAsync("golden.jsonl");

IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluatePipelineAsync(cases, async (testCase, ct) =>
{
    MyRagResponse response = await myPipeline.AskAsync(testCase.Question, ct);
    return new RagPipelineOutput(response.Answer, response.Chunks.Select(c => c.Text).ToList());
});
```

If the dataset already records answers and contexts, use `evaluator.EvaluateDatasetAsync(cases)`.

### Generating a starter dataset

No labelled data yet? `RagTestsetGenerator` has an LLM write questions, with reference answers,
that your own documents answer:

```csharp
using RagEval.Generation;

var generator = new RagTestsetGenerator(evaluator.Judge, new RagTestsetGeneratorOptions { QuestionsPerChunk = 2 });

IReadOnlyList<RagTestCase> cases = await generator.GenerateFromDocumentsAsync(
    Directory.GetFiles("docs", "*.md").Select(f => KeyValuePair.Create(f, File.ReadAllText(f))));

await RagEvalDataset.SaveJsonlAsync(cases, "golden.jsonl");
```

Each case records the passage it came from (`ReferenceContexts`) and the source file. Review
generated questions before relying on them: they're a starting point, not a replacement for real
user questions.

See [`samples/RagEval.Samples/BasicEvaluation.cs`](samples/RagEval.Samples/BasicEvaluation.cs)
for a full runnable example.

## Export results

Batch results can be written to disk as JSON, CSV, Markdown or HTML via the `ExportAsync` extension method on
`IReadOnlyList<RagEvaluationResult>`. The destination directory is created automatically if it
doesn't already exist.

```csharp
using RagEval.Export;

// JSON (default) — a versioned document with summary scores and full result objects.
await results.ExportAsync("output/results.json");

// CSV — one row per result, with a fixed set of columns for spreadsheet analysis.
await results.ExportAsync("output/results.csv", RagEvalExportFormat.Csv);

// Human-readable reports: summary, judge usage, the lowest-scoring results with reasoning, all scores.
await results.ExportAsync("output/report.md", RagEvalExportFormat.Markdown);
await results.ExportAsync("output/report.html", RagEvalExportFormat.Html); // self-contained, light and dark

// Or pick the format from the extension.
await results.ExportByExtensionAsync("output/report.html");
```

To put the report on the GitHub Actions run page, call `await results.WriteStepSummaryAsync();`
(namespace `RagEval.Reporting`).
It writes to the job summary when running in Actions and does nothing anywhere else. Pass
`new RagEvalReportOptions { Comparison = comparison }` to include a baseline comparison.

### JSON schema (v1.1)

The JSON export is a stable, versioned, camelCase document designed for dashboards and other
downstream tooling to build on:

```json
{
  "schemaVersion": "1.1",
  "generatedAt": "2026-07-09T18:30:00.0000000+00:00",
  "summary": {
    "avgFaithfulness": 0.92,
    "avgAnswerRelevance": 0.88,
    "avgContextPrecision": 0.75,
    "avgContextRecall": null,
    "totalEvaluated": 25,
    "averages": { "Faithfulness": 0.92, "AnswerRelevance": 0.88, "ContextPrecision": 0.75, "ContextRecall": null },
    "resultsWithErrors": 0,
    "usage": { "judgeCalls": 350, "cachedJudgeCalls": 0, "failedJudgeCalls": 2, "inputTokens": 412000, "outputTokens": 38000, "durationMs": 91234.5 }
  },
  "results": [
    {
      "faithfulness": 1.0,
      "answerRelevance": 0.93,
      "contextPrecision": 0.5,
      "contextRecall": null,
      "reasoning": { "Faithfulness": "All claims supported.", "...": "..." },
      "input": {
        "question": "What is the notice period for termination?",
        "answer": "The notice period is 30 days.",
        "contexts": ["...clause 12.1...", "...clause 12.2..."],
        "groundTruth": null
      },
      "scores": { "Faithfulness": 1.0, "AnswerRelevance": 0.93, "ContextPrecision": 0.5, "ContextRecall": null },
      "errors": {},
      "usage": { "judgeCalls": 14, "cachedJudgeCalls": 0, "failedJudgeCalls": 0, "inputTokens": 16480, "outputTokens": 1520, "durationMs": 3650.2 }
    }
  ]
}
```

- `schemaVersion` follows a major.minor scheme: additive changes (new fields) bump the minor
  version; renamed or removed fields bump the major version. Consumers should tolerate unknown
  fields.
- `generatedAt` is the UTC export timestamp in ISO 8601 format.
- `summary` averages each metric across all results with a non-null score, or is `null` when no
  result has one.
- `reasoning`, `scores` and `errors` are keyed by metric name exactly as reported by the
  evaluator (`"Faithfulness"`, `"AnswerRelevance"`, ..., or a custom metric's name). `scores` holds
  every evaluated metric, including opt-in and custom ones; `errors` lists metrics whose judge
  requests failed after retries.
- `usage` records judge calls, tokens (`null` when the judge doesn't report them) and duration.
- **v1.1** added `scores`, `errors` and `usage` to results, and `averages`, `resultsWithErrors`
  and `usage` to the summary. v1.0 documents still load with `RagEvalJsonExport.LoadAsync`.

The current schema version is exposed programmatically as `RagEvalExportSchema.JsonSchemaVersion`.

### CSV schema (v1.1)

The CSV format has the header row:

```
Question,Answer,Faithfulness,AnswerRelevance,ContextPrecision,ContextRecall,FaithfulnessReasoning,AnswerRelevanceReasoning,ContextPrecisionReasoning,ContextRecallReasoning,Errors,JudgeCalls,InputTokens,OutputTokens,DurationMs
```

followed by a `<Metric>,<Metric>Reasoning` pair of columns for each opt-in or custom metric in
the batch. The column set is versioned (`RagEvalExportSchema.CsvSchemaVersion`): new columns are
only ever appended after the existing ones, so column positions are stable. v1.1 appended
`Errors` through `DurationMs` and the per-metric pairs.

Null scores (e.g. `ContextRecall` when no `GroundTruth` was supplied) are exported as an empty
field in CSV and as JSON `null` in the JSON format. To export directly with a specific format,
use `JsonRagEvalExporter`, `CsvRagEvalExporter`, `MarkdownRagEvalExporter` or `HtmlRagEvalExporter`
(all implement `IRagEvalExporter`) instead of the extension method.

## CI Pipeline Integration

Configure minimum acceptable scores with `WithThresholds`, then use `EvaluateAndAssertAsync` (or
`EvaluateBatchAndAssertAsync`) in a `dotnet test` run to fail the build when RAG output quality
regresses below your bar. Metrics with no configured threshold are still scored but never cause
a failure, and a `null` score (e.g. a judge parse failure, or `ContextRecall` with no
`GroundTruth`) always fails a metric that does have a threshold set.

```csharp
using RagEval;
using RagEval.Exceptions;

var evaluator = new RagEvaluatorBuilder()
    .UseAzureOpenAI(endpoint, apiKey, deploymentName)
    .WithThresholds(faithfulness: 0.8, answerRelevance: 0.7, contextPrecision: 0.6)
    .Build();

// e.g. inside an xUnit [Fact] that runs as part of CI:
await evaluator.EvaluateAndAssertAsync(input);
```

`EvaluateAndAssertAsync` throws `EvaluationThresholdException` when one or more metrics fall
short; its `Failures` dictionary lists the required vs. actual score for each failed metric, and
its `Message` spells them out (e.g. `"Faithfulness below threshold: required 0.80, actual 0.62"`).
`EvaluateBatchAndAssertAsync` throws an `AggregateException` containing one
`EvaluationThresholdException` per failing result in the batch:

```csharp
try
{
    await evaluator.EvaluateBatchAndAssertAsync(inputs);
}
catch (AggregateException ex)
{
    foreach (EvaluationThresholdException failure in ex.InnerExceptions.Cast<EvaluationThresholdException>())
    {
        Console.WriteLine(failure.Message);
    }

    throw;
}
```

Calling either method without first configuring thresholds via `WithThresholds` throws
`InvalidOperationException`.

### Fluent threshold assertions

For batch results you already have in hand, the `RagEval.Assertions` namespace adds a fluent
`Assert` API — write each quality bar as an ordinary expression and get a rich, CI-log-friendly
diff when one fails:

```csharp
using RagEval.Assertions;

IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluateBatchAsync(inputs);

// Per-result assertions: every result must satisfy every condition.
results.Assert(
    m => m.Faithfulness >= 0.8,
    m => m.AnswerRelevance >= 0.7);

// Summary assertions: gate on batch averages instead.
results.GetSummary().Assert(s => s.AvgFaithfulness >= 0.85);
```

A failing assertion throws `RagEvalAssertionException`. Its message diffs the expected condition
against the actual scores of every failing result — which assertion failed, which passed, the
actual value of each metric the assertion references, and the question of each failing result —
so a CI failure is diagnosable from the log alone:

```
RAG quality assertion failed: 1 of 2 assertion(s) failed across 25 result(s).

FAILED  m => (m.Faithfulness >= 0.8)
        2 of 25 result(s) failed:
        - result[4]: Faithfulness = 0.62 | Q: "What is the notice period for termination?"
        - result[11]: Faithfulness = N/A (no score) | Q: "Which clause covers renewals?"

PASSED  m => (m.AnswerRelevance >= 0.7)
```

A `null` score (judge parse failure, or `ContextRecall` without a `GroundTruth`) fails any
comparison it appears in, so unscored metrics can never pass silently. The exception also exposes
the failures programmatically via `Failures`, `PassedAssertions`, and `TotalResults`.

### GitHub Actions: fail the build if RAG quality regresses

Wrap the assertions in an xUnit fact and run it as a quality gate:

```csharp
using RagEval;
using RagEval.Assertions;
using RagEval.Models;
using Xunit;

public class RagQualityGate
{
    [Fact]
    [Trait("Category", "RagQuality")]
    public async Task Answers_stay_grounded_and_relevant()
    {
        var evaluator = new RagEvaluatorBuilder()
            .UseAzureOpenAI(
                endpoint: Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT")!,
                apiKey: Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY")!,
                deploymentName: Environment.GetEnvironmentVariable("AZURE_OPENAI_DEPLOYMENT")!)
            .Build();

        IReadOnlyList<RagEvaluationInput> goldenSet = LoadGoldenDataset();
        IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluateBatchAsync(goldenSet);

        results.Assert(
            m => m.Faithfulness >= 0.8,
            m => m.AnswerRelevance >= 0.7);
        results.GetSummary().Assert(s => s.AvgContextPrecision >= 0.6);
    }
}
```

```yaml
# .github/workflows/rag-quality.yml
name: RAG quality gate

on:
  pull_request:
    branches: [main]

jobs:
  rag-eval:
    runs-on: ubuntu-latest
    steps:
      - name: Checkout
        uses: actions/checkout@v4

      - name: Setup .NET
        uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '8.0.x'

      - name: Evaluate RAG quality against the golden dataset
        run: dotnet test --filter "Category=RagQuality" --logger "console;verbosity=detailed"
        env:
          AZURE_OPENAI_ENDPOINT: ${{ secrets.AZURE_OPENAI_ENDPOINT }}
          AZURE_OPENAI_API_KEY: ${{ secrets.AZURE_OPENAI_API_KEY }}
          AZURE_OPENAI_DEPLOYMENT: ${{ secrets.AZURE_OPENAI_DEPLOYMENT }}
```

When a metric slips below the bar, the build fails and the `RagEvalAssertionException` diff above
is printed straight into the Actions log.

Thresholds for opt-in and custom metrics are set by name, and fluent assertions can read any
metric by name too:

```csharp
builder.WithMetrics(MetricNames.Faithfulness, MetricNames.NoiseSensitivity)
       .WithThreshold(MetricNames.NoiseSensitivity, 0.2); // lower is better, so this is a maximum

results.Assert(m => m.Score("Tone") >= 0.75);
results.GetSummary().Assert(s => s.Average(MetricNames.AnswerCorrectness) >= 0.8);
```

### Fail the build if quality drops compared with the last good run

Fixed thresholds catch quality falling below a floor. A baseline gate catches quality *dropping*,
even when it's still above the floor. Commit the JSON export of an accepted run (or restore it
from a CI cache or artifact), then compare each new run with it:

```csharp
using RagEval.Comparison;

IReadOnlyList<RagEvaluationResult> results = await evaluator.EvaluateBatchAsync(goldenSet);

// Throws RagEvalRegressionException if any metric's average dropped by more than 0.05.
RagEvalComparison comparison = await results.AssertNoRegressionAsync("baselines/rag-baseline.json", maxDrop: 0.05);
```

`RagEvalBaseline.Compare(baseline, current, options)` gives full control: per-metric tolerances
(`MaxDropByMetric`), custom lower-is-better metrics, and whether individual questions that drop
sharply should fail the build (`FailOnQuestionRegression`). Results are matched between runs by
question text. The failure message lists every metric's movement:

```
RAG quality regressed against the baseline: 1 metric(s) got worse by more than the allowed drop.

REGRESSED Faithfulness: 0.91 -> 0.78 (-0.13, allowed -0.05)
OK        AnswerRelevance: 0.88 -> 0.87 (-0.01, allowed -0.05)
OK        ContextPrecision: 0.74 -> 0.76 (+0.02, allowed -0.05)

2 question score(s) dropped by more than 0.20:
- Faithfulness: 1.00 -> 0.50 | Q: "Which clause covers renewals?"
- Faithfulness: 0.90 -> 0.40 | Q: "What happens on breach?"
```

## Command-line tool

`rageval` runs the whole quality gate without writing test code: it evaluates a dataset, checks
thresholds and a baseline, writes reports, and exits non-zero on failure.

```bash
dotnet tool install --global RagEval.Cli
```

```bash
rageval evaluate --dataset golden-run.jsonl --model gpt-4o \
  --threshold Faithfulness=0.8 --threshold AnswerRelevance=0.7 \
  --baseline baselines/rag-baseline.json --max-drop 0.05 \
  --out results.json --out report.html --cache .rageval-cache
```

- The dataset must contain your pipeline's recorded `answer` and `contexts` for each question.
  To call your pipeline as part of the run, use `EvaluatePipelineAsync` from code.
- `--threshold` applies to the **batch average** of each metric (a maximum for lower-is-better
  metrics).
- The judge comes from `--provider openai|azure-openai`, `--model` and `--endpoint`, with keys
  read from `OPENAI_API_KEY` or `AZURE_OPENAI_API_KEY`. `--endpoint http://localhost:11434/v1`
  points it at any OpenAI-compatible server, such as a local Ollama.
- In GitHub Actions it also writes the Markdown report to the job summary.
- Exit codes: `0` passed, `1` quality gate failed, `2` usage error, `3` runtime error.

Other commands: `rageval compare baseline.json current.json` compares two exports,
`rageval report results.json --out report.html` turns an export into a report,
`rageval generate --docs ./docs --out golden.jsonl --model gpt-4o` writes a starter dataset from
your documents, and `rageval metrics` lists the built-in metrics. Run `rageval --help` for every option.

```yaml
# .github/workflows/rag-quality.yml (CLI variant)
      - name: Install rageval
        run: dotnet tool install --global RagEval.Cli

      - name: RAG quality gate
        run: |
          rageval evaluate --dataset eval/golden-run.jsonl --model gpt-4o \
            --threshold Faithfulness=0.8 --baseline eval/baseline.json --out rag-report.html
        env:
          OPENAI_API_KEY: ${{ secrets.OPENAI_API_KEY }}
```

## Contributing

Contributions are welcome.

1. Fork the repo and create a feature branch.
2. Build the solution: `dotnet build RagEvalNet.sln`.
3. Run the tests: `dotnet test`.
4. Keep the coding standards used throughout the codebase: nullable reference types enabled,
   async/await everywhere (no sync-over-async), `CancellationToken` on every public async
   method, XML doc comments on public members, and all judge-facing prompt strings defined as
   constants in `Prompts/MetricPrompts.cs`.
5. Add or update tests for any behavioral change — metric evaluators are tested against a
   mocked `ILlmJudge`, so no real API calls are needed to run the test suite.
6. Open a pull request describing the change and why it's needed.

## CI Setup

CI runs tests with code coverage and uploads results to Codecov; to enable this on a fork, generate a repository upload token at [codecov.io](https://codecov.io) (after linking the repo there) and add it as a `CODECOV_TOKEN` secret under the repo's GitHub Settings → Secrets and variables → Actions.

## License

MIT
