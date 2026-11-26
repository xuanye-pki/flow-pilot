namespace FlowPilot.HostRuntime;

public enum UdsCleanupResult
{
    NotPresent,
    RemovedStaleSocket,
}

/// <summary>
/// Safely removes a stale Unix Domain Socket file ONLY after FlowPilot.Server has acquired
/// its machine-wide single-instance lock and verified the path is a Unix socket.
/// </summary>
public static class UdsSocketCleaner
{
    public static UdsCleanupResult CleanupStaleSocket(ISingleInstanceLock heldLock, string socketPath)
    {
        ArgumentNullException.ThrowIfNull(heldLock);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);

        if (!string.Equals(heldLock.LockName, SingleInstanceLockIdentity.ServerLockName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Only FlowPilot.Server (holding '{SingleInstanceLockIdentity.ServerLockName}') may clean up Server UDS sockets; lock '{heldLock.LockName}' is not authorized.");
        }

        var integrity = heldLock.VerifyIntegrity();
        if (!integrity.IsValid)
        {
            throw new InvalidOperationException(
                $"Cannot clean up UDS socket '{socketPath}' because single-instance lock integrity is not valid: {integrity.Reason}");
        }

        var fullSocketPath = Path.GetFullPath(socketPath);

        if (OperatingSystem.IsLinux())
        {
            if (!LinuxNativeInterop.TryStatxPathNoFollow(fullSocketPath, out var identity, out int errno))
            {
                if (errno == LinuxNativeInterop.ErrnoEnoent)
                {
                    return UdsCleanupResult.NotPresent;
                }

                throw new IOException($"Failed to inspect UDS path '{fullSocketPath}' before cleanup (errno={errno}).");
            }

            if (!identity.IsSocket)
            {
                throw new InvalidOperationException(
                    $"Refusing to delete '{fullSocketPath}': path exists and is not a Unix domain socket (mode=0x{identity.Mode:X4}).");
            }

            File.Delete(fullSocketPath);
            return UdsCleanupResult.RemovedStaleSocket;
        }

        if (OperatingSystem.IsWindows())
        {
            if (!File.Exists(fullSocketPath))
            {
                if (Directory.Exists(fullSocketPath))
                {
                    throw new InvalidOperationException(
                        $"Refusing to delete '{fullSocketPath}': path is a directory, not a Unix domain socket.");
                }

                return UdsCleanupResult.NotPresent;
            }

            var attributes = File.GetAttributes(fullSocketPath);
            if ((attributes & FileAttributes.ReparsePoint) == 0)
            {
                throw new InvalidOperationException(
                    $"Refusing to delete '{fullSocketPath}': file is not an AF_UNIX socket reparse point.");
            }

            File.Delete(fullSocketPath);
            return UdsCleanupResult.RemovedStaleSocket;
        }

        throw new PlatformNotSupportedException("UDS cleanup is only supported on Linux and Windows.");
    }
}
