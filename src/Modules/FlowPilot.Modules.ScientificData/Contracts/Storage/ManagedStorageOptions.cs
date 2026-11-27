namespace FlowPilot.Modules.ScientificData.Contracts.Storage;

public sealed record ManagedStorageOptions
{
    public const string DefaultArtifactFormatId = "pki.matchar.dset.idset2d.sp";

    public required string StorageRoot { get; init; }

    public required string ConnectionString { get; init; }
}
