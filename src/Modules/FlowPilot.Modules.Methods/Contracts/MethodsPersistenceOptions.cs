namespace FlowPilot.Modules.Methods.Contracts;

public sealed record MethodsPersistenceOptions
{
    public required string ConnectionString { get; init; }

    public string DefaultSchema { get; init; } = "methods";
}
