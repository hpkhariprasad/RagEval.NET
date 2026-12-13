using RagEval.Caching;
using RagEval.Judges;
using RagEval.Metrics;
using RagEval.Models;

namespace RagEval;

/// <summary>
/// Fluent builder for configuring and constructing a <see cref="RagEvaluator"/>.
/// </summary>
public sealed class RagEvaluatorBuilder
{
    private static readonly Dictionary<string, Func<IMetricEvaluator>> BuiltInMetrics = new(StringComparer.Ordinal)
    {
        [MetricNames.Faithfulness] = () => new FaithfulnessEvaluator(),
        [MetricNames.AnswerRelevance] = () => new AnswerRelevanceEvaluator(),
        [MetricNames.ContextPrecision] = () => new ContextPrecisionEvaluator(),
        [MetricNames.ContextRecall] = () => new ContextRecallEvaluator(),
        [MetricNames.AnswerCorrectness] = () => new AnswerCorrectnessEvaluator(),
        [MetricNames.ContextEntityRecall] = () => new ContextEntityRecallEvaluator(),
        [MetricNames.NoiseSensitivity] = () => new NoiseSensitivityEvaluator()
    };

    private ILlmJudge? _judge;
    private string? _judgeModel;
    private int _maxConcurrency = 3;
    private EvaluationThresholds? _thresholds;
    private readonly Dictionary<string, double> _metricThresholds = new(StringComparer.Ordinal);
    private List<string>? _selectedMetrics;
    private readonly List<IMetricEvaluator> _customMetrics = [];
    private RetryPolicy _retryPolicy = RetryPolicy.Default;
    private IJudgeCache? _cache;

    /// <summary>True once a judge has been configured with one of the <c>Use*</c> methods.</summary>
    public bool IsJudgeConfigured => _judge is not null;

    /// <summary>Configures the evaluator to use Azure OpenAI as the judge LLM.</summary>
    /// <param name="endpoint">The Azure OpenAI resource endpoint, e.g. https://my-resource.openai.azure.com/.</param>
    /// <param name="apiKey">The Azure OpenAI API key.</param>
    /// <param name="deploymentName">The name of the chat completion deployment to use as the judge.</param>
    public RagEvaluatorBuilder UseAzureOpenAI(string endpoint, string apiKey, string deploymentName)
    {
        _judge = new AzureOpenAIJudge(endpoint, apiKey, deploymentName);
        return this;
    }

    /// <summary>Configures the evaluator to use the standard OpenAI API as the judge LLM.</summary>
    /// <param name="apiKey">The OpenAI API key.</param>
    /// <param name="model">The model to use as the judge, e.g. "gpt-4o".</param>
    public RagEvaluatorBuilder UseOpenAI(string apiKey, string model)
    {
        _judge = new OpenAIJudge(apiKey, model);
        _judgeModel ??= model;
        return this;
    }

    /// <summary>
    /// Configures the evaluator to use an OpenAI-compatible endpoint as the judge LLM, such as a
    /// local Ollama (<c>http://localhost:11434/v1</c>), vLLM or LM Studio server.
    /// </summary>
    /// <param name="apiKey">The API key. Servers that need none accept any non-empty value.</param>
    /// <param name="model">The model to use as the judge.</param>
    /// <param name="endpoint">The base URL of the API.</param>
    public RagEvaluatorBuilder UseOpenAI(string apiKey, string model, Uri endpoint)
    {
        _judge = new OpenAIJudge(apiKey, model, endpoint);
        _judgeModel ??= model;
        return this;
    }

    /// <summary>Configures the evaluator to use a custom <see cref="ILlmJudge"/> implementation.</summary>
    public RagEvaluatorBuilder UseJudge(ILlmJudge judge)
    {
        _judge = judge ?? throw new ArgumentNullException(nameof(judge));
        return this;
    }

    /// <summary>
    /// Records the underlying judge model name for diagnostics, exposed via <see cref="RagEvaluator.JudgeModel"/>.
    /// Useful with Azure OpenAI, where the deployment name passed to <see cref="UseAzureOpenAI"/> may differ
    /// from the underlying model name. Also partitions the judge cache, so changing models never reuses
    /// another model's cached answers.
    /// </summary>
    public RagEvaluatorBuilder WithJudgeModel(string modelName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);
        _judgeModel = modelName;
        return this;
    }

    /// <summary>
    /// Sets the maximum number of judge requests in flight at once, across every input, metric and
    /// claim being evaluated. Defaults to 3. Raise it to go faster; lower it to stay inside your
    /// provider's rate limits.
    /// </summary>
    public RagEvaluatorBuilder WithMaxConcurrency(int maxConcurrency)
    {
        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), maxConcurrency, "Max concurrency must be at least 1.");
        }

        _maxConcurrency = maxConcurrency;
        return this;
    }

    /// <summary>
    /// Sets how failed judge requests are retried. Defaults to <see cref="RetryPolicy.Default"/>
    /// (3 attempts with exponential backoff, for rate limits, server errors and timeouts).
    /// Pass <see cref="RetryPolicy.None"/> to disable retries.
    /// </summary>
    public RagEvaluatorBuilder WithRetryPolicy(RetryPolicy retryPolicy)
    {
        ArgumentNullException.ThrowIfNull(retryPolicy);
        retryPolicy.Validate();
        _retryPolicy = retryPolicy;
        return this;
    }

    /// <summary>
    /// Caches judge responses, keyed by a hash of the prompts (and the judge model set with
    /// <see cref="WithJudgeModel"/>), so re-evaluating unchanged inputs is free and repeatable.
    /// Use <see cref="InMemoryJudgeCache"/> within a process or <see cref="FileJudgeCache"/> across runs.
    /// </summary>
    public RagEvaluatorBuilder WithCache(IJudgeCache cache)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        return this;
    }

    /// <summary>
    /// Chooses which metrics to evaluate, by name (see <see cref="MetricNames"/>). Without this call
    /// the four default metrics are evaluated. Names of metrics registered with <see cref="AddMetric"/>
    /// are accepted too; such metrics are always evaluated whether or not they are listed here.
    /// </summary>
    /// <example><c>.WithMetrics(MetricNames.Faithfulness, MetricNames.AnswerCorrectness)</c></example>
    public RagEvaluatorBuilder WithMetrics(params string[] metricNames)
    {
        ArgumentNullException.ThrowIfNull(metricNames);
        if (metricNames.Length == 0)
        {
            throw new ArgumentException("At least one metric is required.", nameof(metricNames));
        }

        foreach (string name in metricNames)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(metricNames));
        }

        _selectedMetrics = metricNames.Distinct(StringComparer.Ordinal).ToList();
        return this;
    }

    /// <summary>
    /// Adds a custom metric. A metric with the same <see cref="IMetricEvaluator.MetricName"/> as a
    /// built-in one replaces it (for example, an embedding-based answer relevance).
    /// </summary>
    public RagEvaluatorBuilder AddMetric(IMetricEvaluator metric)
    {
        ArgumentNullException.ThrowIfNull(metric);
        ArgumentException.ThrowIfNullOrWhiteSpace(metric.MetricName, nameof(metric));

        _customMetrics.RemoveAll(existing => existing.MetricName == metric.MetricName);
        _customMetrics.Add(metric);
        return this;
    }

    /// <summary>
    /// Adds a metric defined by plain-language criteria, scored 1-5 by the judge and normalised to 0.0-1.0.
    /// See <see cref="RubricMetricEvaluator"/>.
    /// </summary>
    /// <param name="metricName">The metric's name, e.g. "Tone".</param>
    /// <param name="criteria">What a good answer looks like, e.g. "Polite, concise, and never promises a refund."</param>
    /// <param name="includeContexts">Whether the judge sees the retrieved context.</param>
    /// <param name="includeGroundTruth">Whether the judge sees the ground truth, when supplied.</param>
    public RagEvaluatorBuilder AddRubricMetric(string metricName, string criteria, bool includeContexts = true, bool includeGroundTruth = true) =>
        AddMetric(new RubricMetricEvaluator(metricName, criteria, includeContexts, includeGroundTruth));

    /// <summary>
    /// Configures the minimum acceptable score for each metric, enabling
    /// <see cref="RagEvaluator.EvaluateAndAssertAsync"/> and <see cref="RagEvaluator.EvaluateBatchAndAssertAsync"/>.
    /// </summary>
    public RagEvaluatorBuilder WithThresholds(EvaluationThresholds thresholds)
    {
        _thresholds = thresholds ?? throw new ArgumentNullException(nameof(thresholds));
        return this;
    }

    /// <summary>
    /// Configures the minimum acceptable score for each metric, enabling
    /// <see cref="RagEvaluator.EvaluateAndAssertAsync"/> and <see cref="RagEvaluator.EvaluateBatchAndAssertAsync"/>.
    /// A null argument leaves the corresponding metric unchecked.
    /// </summary>
    public RagEvaluatorBuilder WithThresholds(
        double? faithfulness = null,
        double? answerRelevance = null,
        double? contextPrecision = null,
        double? contextRecall = null)
    {
        _thresholds = new EvaluationThresholds
        {
            Faithfulness = faithfulness,
            AnswerRelevance = answerRelevance,
            ContextPrecision = contextPrecision,
            ContextRecall = contextRecall
        };
        return this;
    }

    /// <summary>
    /// Sets the threshold for one metric by name, for opt-in and custom metrics. For metrics where
    /// lower is better (such as <see cref="MetricNames.NoiseSensitivity"/>) it is a maximum; otherwise a minimum.
    /// </summary>
    public RagEvaluatorBuilder WithThreshold(string metricName, double threshold)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metricName);
        if (double.IsNaN(threshold) || threshold < 0.0 || threshold > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), threshold, "Thresholds must be between 0.0 and 1.0.");
        }

        _metricThresholds[metricName] = threshold;
        return this;
    }

    /// <summary>Builds the configured <see cref="RagEvaluator"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// No judge was configured, an unknown metric was selected, or a threshold names a metric that is not evaluated.
    /// </exception>
    public RagEvaluator Build()
    {
        if (_judge is null)
        {
            throw new InvalidOperationException(
                "A judge must be configured before building a RagEvaluator. Call UseAzureOpenAI, UseOpenAI, or UseJudge first.");
        }

        IReadOnlyList<IMetricEvaluator> metricEvaluators = ResolveMetrics();
        EvaluationThresholds? thresholds = ResolveThresholds(metricEvaluators);

        ILlmJudge pipeline = new InstrumentedJudge(_judge, _judgeModel);
        if (_retryPolicy.MaxAttempts > 1)
        {
            pipeline = new RetryingJudge(pipeline, _retryPolicy);
        }

        pipeline = new ConcurrencyLimitedJudge(pipeline, _maxConcurrency);
        if (_cache is not null)
        {
            pipeline = new CachingJudge(pipeline, _cache, _judgeModel);
        }

        return new RagEvaluator(pipeline, metricEvaluators, _judgeModel, thresholds);
    }

    private List<IMetricEvaluator> ResolveMetrics()
    {
        Dictionary<string, IMetricEvaluator> custom = _customMetrics.ToDictionary(m => m.MetricName, StringComparer.Ordinal);
        List<IMetricEvaluator> resolved = [];

        foreach (string name in _selectedMetrics ?? (IEnumerable<string>)MetricNames.Default)
        {
            if (custom.Remove(name, out IMetricEvaluator? customMetric))
            {
                resolved.Add(customMetric);
            }
            else if (BuiltInMetrics.TryGetValue(name, out Func<IMetricEvaluator>? factory))
            {
                resolved.Add(factory());
            }
            else
            {
                throw new InvalidOperationException(
                    $"Unknown metric \"{name}\". Built-in metrics are: {string.Join(", ", MetricNames.All)}. " +
                    "Register custom metrics with AddMetric before building.");
            }
        }

        // Custom metrics not named in WithMetrics are always evaluated, in registration order.
        resolved.AddRange(_customMetrics.Where(m => custom.ContainsKey(m.MetricName)));
        return resolved;
    }

    private EvaluationThresholds? ResolveThresholds(IReadOnlyList<IMetricEvaluator> metrics)
    {
        if (_thresholds is null && _metricThresholds.Count == 0)
        {
            return null;
        }

        Dictionary<string, double> extra = new(_thresholds?.Metrics ?? new Dictionary<string, double>(), StringComparer.Ordinal);
        foreach (KeyValuePair<string, double> entry in _metricThresholds)
        {
            extra[entry.Key] = entry.Value;
        }

        EvaluationThresholds merged = new()
        {
            Faithfulness = _thresholds?.Faithfulness,
            AnswerRelevance = _thresholds?.AnswerRelevance,
            ContextPrecision = _thresholds?.ContextPrecision,
            ContextRecall = _thresholds?.ContextRecall,
            Metrics = extra
        };

        HashSet<string> evaluated = metrics.Select(m => m.MetricName).ToHashSet(StringComparer.Ordinal);
        List<string> unknown = merged.ToDictionary().Keys.Where(name => !evaluated.Contains(name)).ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidOperationException(
                $"Thresholds were configured for metric(s) that are not evaluated: {string.Join(", ", unknown)}. " +
                "Add them with WithMetrics or AddMetric, or remove their thresholds.");
        }

        return merged;
    }
}
