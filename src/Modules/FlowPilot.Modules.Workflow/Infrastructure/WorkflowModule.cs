using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Modules.Workflow;

public static class WorkflowModule
{
    public static IServiceCollection AddWorkflowModule(this IServiceCollection services) => services;

    public static Task VerifyWorkflowStorageAsync(string connectionString, CancellationToken ct = default)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath ??= "workflow";
        return WorkflowStoredFormat.VerifyAtStartupAsync(settings.ConnectionString, ct);
    }

    public static IServiceCollection AddWorkflowDefinitions(this IServiceCollection services, string connectionString)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath ??= "workflow";
        services.AddSingleton(sp => new PostgresWorkflowDefinitions(
            settings.ConnectionString,
            sp.GetRequiredService<IWorkflowDependencyLookup>(),
            sp.GetRequiredService<IWorkflowFormulaValidator>()));
        services.AddSingleton<IWorkflowDefinitions>(sp => sp.GetRequiredService<PostgresWorkflowDefinitions>());
        services.AddSingleton<IWorkflowRevisions>(sp => sp.GetRequiredService<PostgresWorkflowDefinitions>());
        services.AddSingleton<IWorkflowRuns>(sp => new PostgresWorkflowRuns(settings.ConnectionString,
            sp.GetRequiredService<IWorkflowRevisions>(), sp.GetRequiredService<IWorkflowSampleInputStore>(),
            sp.GetRequiredService<IWorkflowFormulaValidator>()));
        return services;
    }
}
