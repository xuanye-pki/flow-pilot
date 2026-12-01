using System.ComponentModel;
using System.Runtime.InteropServices;
using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Modules.ScientificData.Infrastructure.Storage;

internal sealed class UnverifiedWindowsDurabilityProbe : IWindowsDurabilityProbe
{
    public ValueTask<bool> ProbeDirectoryDurabilityAsync(string storageRoot, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);
}

/// <summary>
/// Production Windows probe: a writable storage root is treated as sufficient. Power-loss durability of
/// NTFS directory metadata is deliberately not verified (ADR-0005, 2026-12-01 revision).
/// </summary>
internal sealed class WritableStorageRootProbe : IWindowsDurabilityProbe
{
    public async ValueTask<bool> ProbeDirectoryDurabilityAsync(string storageRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        var probePath = Path.Combine(Path.GetFullPath(storageRoot), $".write-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(storageRoot);
            await using (var stream = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync("probe"u8.ToArray(), cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.Delete(probePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A leftover probe file is harmless; it is never a formal artifact.
            }
        }
    }
}

internal sealed partial class WindowsDurableFilePublisher : IDurableFilePublisher
{
    private const uint MoveFileWriteThrough = 0x8;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existingFileName, string newFileName, uint flags);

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
                ? "Windows NTFS (writable storage root; write-through no-replace rename; directory-metadata power-loss durability not verified)"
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
                    : "Windows storage root is not writable on this host; formal publication is unavailable.");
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
                "Windows storage root is not writable on this host; formal publication is unavailable. " +
                "Fix storage root permissions or fall back to database-persisted staging (ADR-0005).");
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

        // Without MOVEFILE_REPLACE_EXISTING the rename never overwrites an existing formal file.
        if (MoveFileEx(fullTemp, fullFinal, MoveFileWriteThrough))
        {
            return DurablePublishOutcome.Published;
        }

        var error = Marshal.GetLastPInvokeError();
        if (File.Exists(fullFinal))
        {
            return DurablePublishOutcome.AlreadyExists;
        }

        throw new IOException(
            $"MoveFileEx(MOVEFILE_WRITE_THROUGH) from '{fullTemp}' to '{fullFinal}' failed (Win32 error {error}).",
            new Win32Exception(error));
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
