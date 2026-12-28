using Logonexus.Core.Interfaces;
using Logonexus.Module.Ai.Providers;
using Logonexus.Module.Ai.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Logonexus.Module.Ai;

public static class AiModuleExtensions
{
    public static IServiceCollection AddAiModule(
        this IServiceCollection services,
        IConfiguration? configuration = null,
        bool defaultToMockProvider = false)
    {
        services.AddHttpClient("Gemini", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(100);
        });
        services.AddHttpClient("OpenAI", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(100);
        });
        services.AddHttpClient("DeepSeek", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(100);
        });

        var aiServiceOpts = services.AddOptions<AiServiceOptions>();
        var aiCredOpts = services.AddOptions<AiCredentialsOptions>();

        if (configuration is not null)
        {
            aiServiceOpts.Bind(configuration.GetSection(AiServiceOptions.SectionName));
            aiCredOpts.Bind(configuration.GetSection(AiCredentialsOptions.SectionName));
        }

        if (defaultToMockProvider)
        {
            services.PostConfigure<AiServiceOptions>(opts =>
            {
                if (string.IsNullOrWhiteSpace(opts.Provider))
                {
                    opts.Provider = "Mock";
                }
            });
        }

        services.TryAddSingleton<ISystemAiCredentialProvider, SystemAiCredentialProvider>();
        services.TryAddSingleton<IAiProviderFactory, AiProviderFactory>();
        services.TryAddSingleton<IEmbeddingProviderFactory, AiEmbeddingProviderFactory>();
        services.TryAddSingleton<OfflineAiProvider>();
        services.TryAddSingleton<OfflineEmbeddingProvider>();
        services.TryAddScoped<IAiUsageQuotaService, AiUsageQuotaService>();
        services.TryAddSingleton<IAiPlannerService, AiPlannerService>();
        services.TryAddSingleton<IAiTaskBreakdownService, AiTaskBreakdownService>();
        services.TryAddSingleton<IAiSummarizerService, AiSummarizerService>();
        services.TryAddSingleton<IImageOcrProvider, AiImageOcrService>();
        services.TryAddSingleton<IKnowledgeQaService, KnowledgeQaService>();

        return services;
    }
}
