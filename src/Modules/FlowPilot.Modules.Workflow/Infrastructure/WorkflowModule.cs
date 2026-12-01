using Microsoft.Extensions.DependencyInjection;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Infrastructure;

namespace FlowPilot.Modules.Workflow;

public static class WorkflowModule
{
    public static IServiceCollection AddWorkflowModule(this IServiceCollection services)
    {
        return services;
    }

    public static IServiceCollection AddChiantiWorkflow(this IServiceCollection services, string connectionString) =>
        services.AddSingleton<IChiantiReplay>(sp => new PostgresChiantiReplay(
            connectionString, sp.GetRequiredService<IChiantiReplayActivities>(), TimeProvider.System));
}
