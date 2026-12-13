using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RagEval.Extensions.AI;

/// <summary>Registers RagEval.NET with a Microsoft.Extensions.DependencyInjection container.</summary>
public static class RagEvalServiceCollectionExtensions
{
    /// <summary>
    /// Registers a singleton <see cref="RagEvaluator"/>. If <paramref name="configure"/> does not
    /// set a judge, the <see cref="IChatClient"/> registered in the container (for example with
    /// <c>services.AddChatClient(...)</c>) is used as the judge.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configures the builder; it receives the service provider for resolving dependencies.</param>
    /// <example>
    /// <code>
    /// services.AddChatClient(new AnthropicClient().AsIChatClient("claude-sonnet-5-5"));
    /// services.AddRagEval((sp, rag) =&gt; rag
    ///     .WithJudgeModel("claude-sonnet-5-5")
    ///     .WithThresholds(faithfulness: 0.8));
    /// </code>
    /// </example>
    public static IServiceCollection AddRagEval(
        this IServiceCollection services,
        Action<IServiceProvider, RagEvaluatorBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(sp =>
        {
            var builder = new RagEvaluatorBuilder();
            configure?.Invoke(sp, builder);

            if (!builder.IsJudgeConfigured)
            {
                IChatClient chatClient = sp.GetService<IChatClient>()
                    ?? throw new InvalidOperationException(
                        "AddRagEval found no judge: configure one in the callback (UseOpenAI, UseAzureOpenAI, UseJudge, UseExtensionsAI) " +
                        "or register an IChatClient, e.g. with services.AddChatClient(...).");
                builder.UseExtensionsAI(chatClient);
            }

            return builder.Build();
        });

        return services;
    }

    /// <summary>Registers a singleton <see cref="RagEvaluator"/> configured by <paramref name="configure"/>. See the other overload.</summary>
    public static IServiceCollection AddRagEval(this IServiceCollection services, Action<RagEvaluatorBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return services.AddRagEval((_, builder) => configure(builder));
    }
}
