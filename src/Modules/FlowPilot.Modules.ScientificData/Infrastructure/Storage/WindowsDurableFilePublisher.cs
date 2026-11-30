using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Modules.ScientificData.Infrastructure.Storage;

internal sealed class UnverifiedWindowsDurabilityProbe : IWindowsDurabilityProbe
{
    public ValueTask<bool> ProbeDirectoryDurabilityAsync(string storageRoot, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);
}

internal sealed class WindowsDurableFilePublisher : IDurableFilePublisher
{
    private readonly ManagedStorageOptions _options;
    private readonly IWindowsDurabilityProbe _probe;
    private readonly bool _allowDevelopmentUnverifiedPublication;
    private int _probeState; // 0 = unknown, 1 = verified, -1 = unverified

    public WindowsDurableFilePublisher(
        ManagedStorageOptions options,
        IWindowsDurabilityProbe probe,
        bool allowDevelopmentUnverifiedPublication = false)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _allowDevelopmentUnverifiedPublication = allowDevelopmentUnverifiedPublication;
    }

    public DurablePublishCapabilities Capabilities =>
        new(
            SupportsNativeNoReplaceRename: true,
            SupportsDirectoryMetadataFsync: Volatile.Read(ref _probeState) == 1,
            RequiresDatabaseStagingFallback: Volatile.Read(ref _probeState) != 1,
            PlatformDescription: Volatile.Read(ref _probeState) == 1
                ? "Windows NTFS (probe-verified durability)"
                : _allowDevelopmentUnverifiedPublication
                    ? "Windows development override (database staging; strong filesystem durability is not verified)"
                : "Windows NTFS (unverified directory-metadata durability; database-persisted staging fallback active until probed)");

    public async ValueTask<DurablePublishReadiness> GetFormalPublicationReadinessAsync(
        CancellationToken cancellationToken = default)
    {
        bool verified = await EnsureProbeSatisfiedAsync(cancellationToken).ConfigureAwait(false);
        return new DurablePublishReadiness(
            verified || _allowDevelopmentUnverifiedPublication,
            verified
                ? null
                : _allowDevelopmentUnverifiedPublication
                    ? "Development-only publication override is active; strong filesystem durability is not verified."
                    : "Windows NTFS directory-metadata durability has not been verified on this host.");
    }

    public ValueTask EnsureDirectoryDurableAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(Path.GetFullPath(directoryPath));
        return ValueTask.CompletedTask;
    }

    public ValueTask EnsureFileCreatedDurableAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(filePath);
        var parentDir = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException($"Cannot determine parent directory for '{fullPath}'.");
        Directory.CreateDirectory(parentDir);

        if (!File.Exists(fullPath))
        {
            using var fs = new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
            fs.Flush(flushToDisk: true);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask WriteAtOffsetDurableAsync(
        string filePath,
        long byteOffset,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentOutOfRangeException.ThrowIfNegative(byteOffset);
        cancellationToken.ThrowIfCancellationRequested();

        using var fs = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        fs.Seek(byteOffset, SeekOrigin.Begin);
        fs.Write(payload.Span);
        fs.Flush(flushToDisk: true);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<DurablePublishOutcome> PublishNoReplaceAsync(
        string tempFilePath,
        string finalFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(finalFilePath);
        cancellationToken.ThrowIfCancellationRequested();

        if (!await EnsureProbeSatisfiedAsync(cancellationToken).ConfigureAwait(false) &&
            !_allowDevelopmentUnverifiedPublication)
        {
            throw new NotSupportedException(
                "Windows NTFS directory-metadata durability has not been verified on this host. " +
                "Verify via IWindowsDurabilityProbe or fall back to database-persisted staging (ADR-0005).");
        }

        var fullTemp = Path.GetFullPath(tempFilePath);
        var fullFinal = Path.GetFullPath(finalFilePath);
        var tempDir = Path.GetDirectoryName(fullTemp);
        var finalDir = Path.GetDirectoryName(fullFinal);

        if (string.IsNullOrEmpty(finalDir) || !string.Equals(tempDir, finalDir, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Atomic publication requires temp file '{fullTemp}' and final file '{fullFinal}' to reside in the same directory.");
        }

        try
        {
            File.Move(fullTemp, fullFinal, overwrite: false);
            return DurablePublishOutcome.Published;
        }
        catch (IOException) when (File.Exists(fullFinal))
        {
            return DurablePublishOutcome.AlreadyExists;
        }
    }

    public ValueTask SyncDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }

    private async ValueTask<bool> EnsureProbeSatisfiedAsync(CancellationToken cancellationToken)
    {
        int state = Volatile.Read(ref _probeState);
        if (state == 1)
        {
            return true;
        }

        if (state == 0)
        {
            bool verified = await _probe.ProbeDirectoryDurabilityAsync(_options.StorageRoot, cancellationToken)
                .ConfigureAwait(false);
            Volatile.Write(ref _probeState, verified ? 1 : -1);
            return verified;
        }

        return false;
    }
}
