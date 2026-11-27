using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Modules.ScientificData.Infrastructure.Storage;

[SupportedOSPlatform("linux")]
internal static partial class LinuxStorageInterop
{
    internal const int AtFdCwd = -100;
    internal const uint RenameNoReplace = 1; // RENAME_NOREPLACE
    internal const int OpenReadOnly = 0; // O_RDONLY
    internal const int ErrnoEintr = 4;
    internal const int ErrnoEexist = 17;

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int OpenNative(string pathname, int flags);

    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    internal static partial int FsyncNative(int fd);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    internal static partial int CloseNative(int fd);

    [LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int RenameAt2Native(
        int oldDirFd,
        string oldPath,
        int newDirFd,
        string newPath,
        uint flags);

    internal static void FsyncDirectory(string directoryPath)
    {
        int fd;
        do
        {
            fd = OpenNative(directoryPath, OpenReadOnly);
        }
        while (fd < 0 && Marshal.GetLastPInvokeError() == ErrnoEintr);

        if (fd < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            throw new IOException($"Failed to open directory '{directoryPath}' for fsync (errno={errno}).");
        }

        try
        {
            int rc;
            do
            {
                rc = FsyncNative(fd);
            }
            while (rc != 0 && Marshal.GetLastPInvokeError() == ErrnoEintr);

            if (rc != 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                throw new IOException($"Failed to fsync directory '{directoryPath}' (errno={errno}).");
            }
        }
        finally
        {
            _ = CloseNative(fd);
        }
    }
}

[SupportedOSPlatform("linux")]
internal sealed class LinuxDurableFilePublisher : IDurableFilePublisher
{
    private readonly Action<string> _syncDirectory;

    public LinuxDurableFilePublisher()
        : this(LinuxStorageInterop.FsyncDirectory)
    {
    }

    internal LinuxDurableFilePublisher(Action<string> syncDirectory)
    {
        _syncDirectory = syncDirectory;
    }

    public DurablePublishCapabilities Capabilities { get; } = new(
        SupportsNativeNoReplaceRename: true,
        SupportsDirectoryMetadataFsync: true,
        RequiresDatabaseStagingFallback: false,
        PlatformDescription: "Linux renameat2(RENAME_NOREPLACE) + directory fsync");

    public ValueTask EnsureDirectoryDurableAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        cancellationToken.ThrowIfCancellationRequested();

        var target = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath)));
        var chain = new Stack<DirectoryInfo>();
        for (DirectoryInfo? dir = target; dir is not null; dir = dir.Parent)
        {
            chain.Push(dir);
        }

        foreach (var dir in chain)
        {
            if (dir.LinkTarget is not null)
            {
                throw new IOException($"Cannot establish directory durability through symbolic link '{dir.FullName}'.");
            }
        }

        target.Create();

        // An existing directory may still be missing a durable entry in its parent after a crash.
        foreach (var dir in chain)
        {
            _syncDirectory(dir.FullName);
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask EnsureFileCreatedDurableAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(filePath);
        var parentDir = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException($"Cannot determine parent directory for '{fullPath}'.");

        await EnsureDirectoryDurableAsync(parentDir, cancellationToken).ConfigureAwait(false);

        if (File.Exists(fullPath))
        {
            // Recovery path (e.g. Crash Window 1): file may already exist from a prior run that crashed
            // before parent directory fsync completed; always enforce the directory metadata barrier.
            _syncDirectory(parentDir);
            return;
        }

        using (var fs = new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
        {
            fs.Flush(flushToDisk: true);
        }

        _syncDirectory(parentDir);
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

    public ValueTask<DurablePublishOutcome> PublishNoReplaceAsync(
        string tempFilePath,
        string finalFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(finalFilePath);
        cancellationToken.ThrowIfCancellationRequested();

        var fullTemp = Path.GetFullPath(tempFilePath);
        var fullFinal = Path.GetFullPath(finalFilePath);
        var tempDir = Path.GetDirectoryName(fullTemp);
        var finalDir = Path.GetDirectoryName(fullFinal);

        if (string.IsNullOrEmpty(finalDir) || !string.Equals(tempDir, finalDir, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Atomic publication requires temp file '{fullTemp}' and final file '{fullFinal}' to reside in the same directory.");
        }

        int rc = LinuxStorageInterop.RenameAt2Native(
            LinuxStorageInterop.AtFdCwd,
            fullTemp,
            LinuxStorageInterop.AtFdCwd,
            fullFinal,
            LinuxStorageInterop.RenameNoReplace);

        if (rc == 0)
        {
            _syncDirectory(finalDir);
            return ValueTask.FromResult(DurablePublishOutcome.Published);
        }

        int errno = Marshal.GetLastPInvokeError();
        if (errno == LinuxStorageInterop.ErrnoEexist)
        {
            return ValueTask.FromResult(DurablePublishOutcome.AlreadyExists);
        }

        throw new IOException(
            $"renameat2(RENAME_NOREPLACE) from '{fullTemp}' to '{fullFinal}' failed (errno={errno}).");
    }

    public ValueTask SyncDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        cancellationToken.ThrowIfCancellationRequested();

        _syncDirectory(Path.GetFullPath(directoryPath));
        return ValueTask.CompletedTask;
    }
}
