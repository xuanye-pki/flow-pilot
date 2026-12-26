using FlowPilot.Modules.Workflow.Application.Definitions;
using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Application.Runs;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;
using FlowPilot.Modules.Workflow.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace FlowPilot.Modules.Workflow;

public static class WorkflowModule
{
    public static IServiceCollection AddWorkflowModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IWorkflowScanTransitions, WorkflowScanTransitions>();
        services.TryAddSingleton<IWorkflowResultTransitions, WorkflowResultTransitions>();
        services.TryAddSingleton<IWorkflowRunEvaluation, WorkflowRunEvaluation>();
        return services;
    }

    public static Task VerifyWorkflowStorageAsync(string connectionString, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath ??= "workflow";
        return WorkflowStoredFormat.VerifyAtStartupAsync(settings.ConnectionString, ct);
    }

    public static IServiceCollection AddWorkflowPersistence(
        this IServiceCollection services,
        WorkflowPersistenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DefaultSchema);

        services.AddWorkflowModule();
        var settings = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        settings.SearchPath ??= options.DefaultSchema;

        services.AddSingleton<IWorkflowUnitOfWork>(_ => new PostgresWorkflowUnitOfWork(settings.ConnectionString));
        services.AddSingleton<IWorkflowReadQueries>(_ => new PostgresWorkflowReadQueries(settings.ConnectionString));

        services.AddSingleton(sp => new GetWorkflowDraftHandler(
            sp.GetRequiredService<IWorkflowReadQueries>(),
            sp.GetRequiredService<IWorkflowUnitOfWork>()));
        services.AddSingleton(sp => new SaveWorkflowDraftHandler(
            sp.GetRequiredService<IWorkflowUnitOfWork>()));
        services.AddSingleton(sp => new ValidateWorkflowDefinitionHandler(
            sp.GetRequiredService<IWorkflowDependencyLookup>(),
            sp.GetRequiredService<IWorkflowFormulaValidator>()));
        services.AddSingleton(sp => new PublishWorkflowHandler(
            sp.GetRequiredService<IWorkflowUnitOfWork>(),
            sp.GetRequiredService<IWorkflowDependencyLookup>(),
            sp.GetRequiredService<IWorkflowFormulaValidator>()));
        services.AddSingleton<IWorkflowDefinitions>(sp => new WorkflowDefinitionsService(
            sp.GetRequiredService<GetWorkflowDraftHandler>(),
            sp.GetRequiredService<SaveWorkflowDraftHandler>(),
            sp.GetRequiredService<ValidateWorkflowDefinitionHandler>(),
            sp.GetRequiredService<PublishWorkflowHandler>()));
        services.AddSingleton<IWorkflowRevisions>(sp => new WorkflowRevisionsService(
            sp.GetRequiredService<IWorkflowReadQueries>()));

        services.AddSingleton(sp => new GetWorkflowRunHandler(
            sp.GetRequiredService<IWorkflowReadQueries>(),
            sp.GetRequiredService<IWorkflowSampleInputStore>()));
        services.AddSingleton(sp => new StartWorkflowRunHandler(
            sp.GetRequiredService<IWorkflowReadQueries>(),
            sp.GetRequiredService<IWorkflowUnitOfWork>(),
            sp.GetRequiredService<GetWorkflowRunHandler>(),
            sp.GetRequiredService<IWorkflowFormulaValidator>()));
        services.AddSingleton(sp => new ConfirmWorkflowPreparationHandler(
            sp.GetRequiredService<IWorkflowUnitOfWork>(),
            sp.GetRequiredService<IWorkflowSampleInputStore>()));
        services.AddSingleton(sp => new WorkflowScanHandlers(
            sp.GetRequiredService<IWorkflowReadQueries>(),
            sp.GetRequiredService<IWorkflowUnitOfWork>(),
            sp.GetRequiredService<IWorkflowSampleInputStore>()));
        services.AddSingleton(sp => new WorkflowResultHandlers(
            sp.GetRequiredService<IWorkflowReadQueries>(),
            sp.GetRequiredService<IWorkflowUnitOfWork>()));
        services.AddSingleton(sp => new GetRunFormulaTraceQuery(
            sp.GetRequiredService<IWorkflowReadQueries>(),
            sp.GetRequiredService<IWorkflowSampleInputStore>()));
        services.AddSingleton<IWorkflowFormulaTraceQueries>(sp => new WorkflowFormulaTraceService(
            sp.GetRequiredService<GetRunFormulaTraceQuery>()));
        services.AddSingleton<IWorkflowRuns>(sp => new WorkflowRunsService(
            sp.GetRequiredService<IWorkflowReadQueries>(),
            sp.GetRequiredService<StartWorkflowRunHandler>(),
            sp.GetRequiredService<GetWorkflowRunHandler>(),
            sp.GetRequiredService<ConfirmWorkflowPreparationHandler>(),
            sp.GetRequiredService<WorkflowScanHandlers>(),
            sp.GetRequiredService<WorkflowResultHandlers>()));
        return services;
    }
}
