using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Modules.Workflow;

public static class ChiantiWorkflowRegistration
{
    public static IServiceCollection AddChiantiWorkflow(this IServiceCollection services, string connectionString) =>
        services.AddSingleton<IChiantiReplay>(sp => new PostgresChiantiReplay(
            connectionString, sp.GetRequiredService<IChiantiReplayActivities>(), TimeProvider.System));
}
