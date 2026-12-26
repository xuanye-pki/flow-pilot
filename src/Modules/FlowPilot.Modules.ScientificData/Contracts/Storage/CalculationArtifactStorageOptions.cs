namespace FlowPilot.Modules.ScientificData.Contracts.Storage;

public sealed record CalculationArtifactStorageOptions
{
    public required string ConnectionString { get; init; }

    public string DefaultSchema { get; init; } = "scientific_data";
}
