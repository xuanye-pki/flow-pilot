namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record ScientificProcessingPersistenceOptions
{
    public required string ConnectionString { get; init; }

    public string DefaultSchema { get; init; } = "scientific_processing";
}
