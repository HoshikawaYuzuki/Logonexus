using Logonexus.Module.Knowledge.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Logonexus.Module.Knowledge;

public static class KnowledgeModuleExtensions
{
    public static IServiceCollection AddKnowledgeModule(this IServiceCollection services)
    {
        services.TryAddSingleton<IKnowledgeExtractor, KnowledgeExtractor>();
        services.TryAddSingleton<KnowledgeMergeGate>();
        return services;
    }
}
