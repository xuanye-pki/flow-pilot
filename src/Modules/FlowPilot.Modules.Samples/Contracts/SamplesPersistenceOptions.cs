namespace FlowPilot.Modules.Samples.Contracts;

public sealed record SamplesPersistenceOptions
{
    public required string ConnectionString { get; init; }

    public string DefaultSchema { get; init; } = "samples";

    public string AnalysisSchema { get; init; } = "samples";
}
