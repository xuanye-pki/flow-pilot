using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace FlowPilot.HostRuntime;

[SupportedOSPlatform("linux")]
internal sealed class LinuxSingleInstanceLock : ISingleInstanceLock
{
    private readonly SafeFileHandle _handle;
    private readonly LinuxFileIdentity _acquiredIdentity;
    private int _disposed;

    private LinuxSingleInstanceLock(string lockName, string lockFilePath, SafeFileHandle handle, LinuxFileIdentity identity)
    {
        LockName = lockName;
        LockFilePath = lockFilePath;
        _handle = handle;
        _acquiredIdentity = identity;
    }

    public string LockName { get; }

    public string LockFilePath { get; }

    public bool RecoveredFromAbandonedLock => false;

    internal static LinuxSingleInstanceLock Acquire(SingleInstanceLockOptions options, ILogger? logger)
    {
        var lockDirectory = string.IsNullOrWhiteSpace(options.LockDirectory)
            ? SingleInstanceLockIdentity.ResolveDefaultLockDirectory()
            : Path.GetFullPath(options.LockDirectory);

        try
        {
            Directory.CreateDirectory(lockDirectory);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new SingleInstanceLockException(
                $"Cannot access or create lock directory '{lockDirectory}' for lock '{options.LockName}'.",
                ex);
        }

        var lockFilePath = Path.Combine(lockDirectory, $"{options.LockName}.lock");
        SafeFileHandle? handle = null;

        try
        {
            handle = File.OpenHandle(
                lockFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.ReadWrite,
                FileOptions.None,
                preallocationSize: 0);

            if (!LinuxNativeInterop.TryAcquireExclusiveFlock(handle, out int flockErrno))
            {
                if (flockErrno == LinuxNativeInterop.ErrnoEagain)
                {
                    throw new SingleInstanceLockException(
                        $"Another instance already holds exclusive lock '{options.LockName}' at '{lockFilePath}'.");
                }

                throw new SingleInstanceLockException(
                    $"Failed to acquire flock on '{lockFilePath}' (errno={flockErrno}).");
            }

            if (!LinuxNativeInterop.TryStatxFd(handle, out var fdIdentity, out int fdErrno))
            {
                throw new SingleInstanceLockException(
                    $"Failed to statx open lock descriptor for '{lockFilePath}' (errno={fdErrno}).");
            }

            if (!LinuxNativeInterop.TryStatxPathNoFollow(lockFilePath, out var pathIdentity, out int pathErrno) ||
                !fdIdentity.SameDeviceAndInode(pathIdentity))
            {
                throw new SingleInstanceLockException(
                    $"Lock file '{lockFilePath}' changed identity during acquisition (pathErrno={pathErrno}).");
            }

            // Record diagnostic PID into the locked file without closing the descriptor.
            var pidPayload = Encoding.UTF8.GetBytes($"pid={Environment.ProcessId}\n");
            RandomAccess.SetLength(handle, 0);
            RandomAccess.Write(handle, pidPayload, 0);

            logger?.LogInformation(
                "Acquired Linux single-instance lock '{LockName}' at '{LockFilePath}' (dev={DevMajor}:{DevMinor}, ino={Inode}).",
                options.LockName,
                lockFilePath,
                fdIdentity.DevMajor,
                fdIdentity.DevMinor,
                fdIdentity.Inode);

            var acquired = new LinuxSingleInstanceLock(options.LockName, lockFilePath, handle, fdIdentity);
            handle = null;
            return acquired;
        }
        catch (SingleInstanceLockException)
        {
            handle?.Dispose();
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            handle?.Dispose();
            throw new SingleInstanceLockException(
                $"Unable to open or lock '{lockFilePath}' for '{options.LockName}'.",
                ex);
        }
    }

    public LockIntegrityCheckResult VerifyIntegrity()
    {
        if (Volatile.Read(ref _disposed) != 0 || _handle.IsClosed || _handle.IsInvalid)
        {
            return LockIntegrityCheckResult.Invalid("Lock file handle is closed or invalid.");
        }

        if (!LinuxNativeInterop.TryStatxFd(_handle, out var fdIdentity, out int fdErrno))
        {
            return LockIntegrityCheckResult.Invalid($"Failed to statx held lock descriptor (errno={fdErrno}).");
        }

        if (!fdIdentity.SameDeviceAndInode(_acquiredIdentity))
        {
            return LockIntegrityCheckResult.Invalid(
                $"Held lock descriptor identity changed from ({_acquiredIdentity.DevMajor}:{_acquiredIdentity.DevMinor}, {_acquiredIdentity.Inode}) to ({fdIdentity.DevMajor}:{fdIdentity.DevMinor}, {fdIdentity.Inode}).");
        }

        if (!LinuxNativeInterop.TryStatxPathNoFollow(LockFilePath, out var pathIdentity, out int pathErrno))
        {
            return LockIntegrityCheckResult.Invalid(
                $"Lock file '{LockFilePath}' is missing or inaccessible (errno={pathErrno}).");
        }

        if (!pathIdentity.SameDeviceAndInode(_acquiredIdentity))
        {
            return LockIntegrityCheckResult.Invalid(
                $"Lock file '{LockFilePath}' was replaced externally: expected ({_acquiredIdentity.DevMajor}:{_acquiredIdentity.DevMinor}, {_acquiredIdentity.Inode}), observed ({pathIdentity.DevMajor}:{pathIdentity.DevMinor}, {pathIdentity.Inode}).");
        }

        return LockIntegrityCheckResult.Valid;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            // ADR-0003: NEVER unlink the lock file on release; closing the fd releases flock cleanly.
            _handle.Dispose();
        }
    }
}
