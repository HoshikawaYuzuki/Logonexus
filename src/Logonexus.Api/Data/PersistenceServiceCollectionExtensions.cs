using Logonexus.Api.Application.Assistant;
using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Documents;
using Logonexus.Api.Application.Jobs;
using Logonexus.Api.Application.Knowledge;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Services;
using Logonexus.Core.Interfaces;
using Logonexus.Module.Ai.Services;
using Logonexus.Module.Workspace.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Logonexus.Api.Data;

internal static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddLogonexusApplicationAndPersistence(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        var concurrencyOptions = services.AddOptions<BackgroundWorkerConcurrencyOptions>();
        if (configuration is not null)
        {
            concurrencyOptions.Bind(configuration.GetSection(BackgroundWorkerConcurrencyOptions.SectionName));
        }
        concurrencyOptions.ValidateOnStart();
        services.TryAddSingleton<IValidateOptions<BackgroundWorkerConcurrencyOptions>, BackgroundWorkerConcurrencyOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IUploadTransactionHook, NoOpUploadTransactionHook>();
        services.TryAddSingleton<IJobTransitionFaultHook, NoOpJobTransitionFaultHook>();
        services.TryAddSingleton<IJobExecutionObserver, NoOpJobExecutionObserver>();
        services.TryAddSingleton<IActiveJobClaimRegistry, ActiveJobClaimRegistry>();
        services.TryAddSingleton<BackgroundWorkerRuntimeOptions>();
        services.TryAddSingleton<ICandidateJobQuerySource>(EfCandidateJobQuerySource.Instance);
        services.TryAddSingleton<ConcurrencySlotScheduler>();

        services.TryAddSingleton<InMemoryJobFenceGate>();
        services.TryAddSingleton<QuotaGate>();
        services.TryAddSingleton<IJobCancellationRegistry, JobCancellationRegistry>();
        services.TryAddSingleton<RelationalJobFenceBackend>();
        services.TryAddSingleton<InMemoryJobFenceBackend>();
        services.TryAddSingleton<IJobFenceBackendResolver, JobFenceBackendResolver>();
        services.TryAddSingleton<JobPersistenceStore>();
        services.TryAddSingleton<ProcessingJobExecutor>();

        services.TryAddSingleton<RelationalAiUsageQuotaStore>();
        services.TryAddSingleton<InMemoryAiUsageQuotaStore>();
        services.TryAddSingleton<IAiUsageQuotaStore, QuotaStoreRouter>();

        services.TryAddScoped<IWorkspaceStore, RelationalWorkspaceStore>();
        services.TryAddScoped<UploadDocumentService>();
        services.TryAddScoped<DocumentLibraryService>();
        services.TryAddScoped<JobQueryService>();
        services.TryAddScoped<JobTransitionService>();
        services.TryAddScoped<KnowledgePersistenceService>();
        services.TryAddScoped<KnowledgeApplicationService>();
        services.TryAddScoped<WorkspaceResourceResolver>();
        services.TryAddScoped<WorkspaceApplicationService>();
        services.TryAddScoped<ProjectApplicationService>();
        services.TryAddScoped<TaskApplicationService>();
        services.TryAddScoped<NoteApplicationService>();
        services.TryAddScoped<CalendarApplicationService>();
        services.TryAddScoped<WorkspaceSearchService>();
        services.TryAddScoped<AssistantApplicationService>();

        return services;
    }
}
