namespace FlowPilot.Modules.Workflow.Contracts;

public sealed record WorkflowPersistenceOptions
{
    public required string ConnectionString { get; init; }

    public string DefaultSchema { get; init; } = "workflow";
}
