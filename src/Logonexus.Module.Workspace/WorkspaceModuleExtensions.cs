using Logonexus.Module.Workspace.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Logonexus.Module.Workspace;

public static class WorkspaceModuleExtensions
{
    public static IServiceCollection AddWorkspaceModule(this IServiceCollection services)
    {
        services.TryAddScoped<WorkspaceProvisioner>();
        services.TryAddScoped<WorkspaceAccessService>();
        return services;
    }
}
