namespace FlowPilot.Modules.ScientificData.Contracts.Storage;

public enum DurablePublishOutcome
{
    Published = 0,
    AlreadyExists = 1,
}

public sealed record DurablePublishCapabilities(
    bool SupportsNativeNoReplaceRename,
    bool SupportsDirectoryMetadataFsync,
    bool RequiresDatabaseStagingFallback,
    string PlatformDescription);

/// <summary>
/// Platform-specific durable filesystem publication seam (Seam A).
/// </summary>
public interface IDurableFilePublisher
{
    DurablePublishCapabilities Capabilities { get; }

    ValueTask EnsureDirectoryDurableAsync(string directoryPath, CancellationToken cancellationToken = default);

    ValueTask EnsureFileCreatedDurableAsync(string filePath, CancellationToken cancellationToken = default);

    ValueTask WriteAtOffsetDurableAsync(
        string filePath,
        long byteOffset,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default);

    ValueTask<DurablePublishOutcome> PublishNoReplaceAsync(
        string tempFilePath,
        string finalFilePath,
        CancellationToken cancellationToken = default);

    ValueTask SyncDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Switchable probe abstraction for verifying Windows NTFS durability before enabling
/// direct strong-durable file publish on Windows hosts.
/// </summary>
public interface IWindowsDurabilityProbe
{
    ValueTask<bool> ProbeDirectoryDurabilityAsync(string storageRoot, CancellationToken cancellationToken = default);
}
