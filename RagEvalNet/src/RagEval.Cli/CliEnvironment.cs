using RagEval.Judges;

namespace RagEval.Cli;

/// <summary>What the CLI needs from the outside world, injectable for tests.</summary>
internal sealed class CliEnvironment
{
    public required Func<string, string?> GetVariable { get; init; }

    /// <summary>Creates the judge for a provider/model/endpoint; overridden in tests.</summary>
    public required Func<JudgeSettings, ILlmJudge> CreateJudge { get; init; }

    public static CliEnvironment FromProcess() => new()
    {
        GetVariable = Environment.GetEnvironmentVariable,
        CreateJudge = settings => settings.CreateJudge()
    };
}

/// <summary>Judge connection settings resolved from options and environment variables.</summary>
internal sealed record JudgeSettings(string Provider, string Model, string? Endpoint, string ApiKey)
{
    public const string OpenAI = "openai";
    public const string AzureOpenAI = "azure-openai";

    public ILlmJudge CreateJudge() => Provider switch
    {
        AzureOpenAI => new AzureOpenAIJudge(Endpoint!, ApiKey, Model),
        _ when Endpoint is not null => new OpenAIJudge(ApiKey, Model, new Uri(Endpoint)),
        _ => new OpenAIJudge(ApiKey, Model)
    };

    public static JudgeSettings Resolve(CliArguments args, Func<string, string?> env)
    {
        string? provider = args.Value("provider")?.ToLowerInvariant();
        provider ??= env("AZURE_OPENAI_ENDPOINT") is not null && env("OPENAI_API_KEY") is null ? AzureOpenAI : OpenAI;

        switch (provider)
        {
            case AzureOpenAI:
            {
                string endpoint = args.Value("endpoint") ?? env("AZURE_OPENAI_ENDPOINT")
                    ?? throw new CliUsageException("Azure OpenAI needs --endpoint or the AZURE_OPENAI_ENDPOINT environment variable.");
                string deployment = args.Value("model") ?? env("AZURE_OPENAI_DEPLOYMENT")
                    ?? throw new CliUsageException("Azure OpenAI needs --model (the deployment name) or the AZURE_OPENAI_DEPLOYMENT environment variable.");
                string key = env("AZURE_OPENAI_API_KEY")
                    ?? throw new CliUsageException("Set the AZURE_OPENAI_API_KEY environment variable.");
                return new JudgeSettings(AzureOpenAI, deployment, endpoint, key);
            }

            case OpenAI:
            {
                string? endpoint = args.Value("endpoint") ?? env("OPENAI_BASE_URL");
                string model = args.Value("model") ?? env("RAGEVAL_MODEL")
                    ?? throw new CliUsageException("Choose a judge model with --model (or the RAGEVAL_MODEL environment variable).");
                // Local OpenAI-compatible servers such as Ollama ignore the key, so one is only required for api.openai.com.
                string key = env("OPENAI_API_KEY") ?? (endpoint is not null
                    ? "unused"
                    : throw new CliUsageException("Set the OPENAI_API_KEY environment variable."));
                return new JudgeSettings(OpenAI, model, endpoint, key);
            }

            default:
                throw new CliUsageException($"Unknown --provider \"{provider}\". Use openai or azure-openai.");
        }
    }
}
