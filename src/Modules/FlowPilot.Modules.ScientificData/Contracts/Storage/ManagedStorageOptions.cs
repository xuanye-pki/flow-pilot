namespace FlowPilot.Modules.ScientificData.Contracts.Storage;

public sealed record ManagedStorageOptions
{
    public const string DefaultArtifactFormatId = "pki.matchar.dset.idset2d.sp";

    public required string StorageRoot { get; init; }

    public required string ConnectionString { get; init; }

    /// <summary>
    /// Windows NTFS directory-metadata durability requires target-machine probe verification (ADR-0005).
    /// When false (default), unverified Windows hosts do not claim native atomic directory durability
    /// unless a verified probe confirms support.
    /// </summary>
    public bool AllowUnverifiedWindowsPublish { get; init; }
}
