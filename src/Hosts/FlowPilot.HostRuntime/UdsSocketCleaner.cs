using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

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
public static partial class UdsSocketCleaner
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

        var fullSocketPath = Path.GetFullPath(socketPath);
        if (!VerifySocketForCleanup(fullSocketPath))
        {
            return UdsCleanupResult.NotPresent;
        }

        File.Delete(fullSocketPath);
        return UdsCleanupResult.RemovedStaleSocket;
    }

    /// <summary>Returns false for an absent path and rejects any existing entry that is not a Unix socket.</summary>
    public static unsafe bool VerifySocketForCleanup(string fullSocketPath)
    {
        if (OperatingSystem.IsLinux())
        {
            if (!LinuxNativeInterop.TryStatxPathNoFollow(fullSocketPath, out var identity, out int errno))
            {
                if (errno == LinuxNativeInterop.ErrnoEnoent)
                {
                    return false;
                }

                throw new IOException($"Failed to inspect UDS path '{fullSocketPath}' before cleanup (errno={errno}).");
            }

            if (!identity.IsSocket)
            {
                throw new InvalidOperationException(
                    $"Refusing to delete '{fullSocketPath}': path exists and is not a Unix domain socket (mode=0x{identity.Mode:X4}).");
            }

            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            if (Path.GetFileName(fullSocketPath).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("The UDS file name contains invalid characters.", nameof(fullSocketPath));
            }

            WindowsFindData entry = default;
            var search = FindFirstFile(fullSocketPath, &entry);
            if (search == new IntPtr(-1))
            {
                int error = Marshal.GetLastPInvokeError();
                if (error is 2 or 3) // ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND
                {
                    return false;
                }

                throw new IOException($"Failed to inspect UDS path '{fullSocketPath}' before cleanup.", new Win32Exception(error));
            }

            FindClose(search);
            const uint afUnixReparseTag = 0x80000023;
            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.ReparsePoint ||
                entry.ReparseTag != afUnixReparseTag)
            {
                throw new InvalidOperationException(
                    $"Refusing to delete '{fullSocketPath}': file is not an AF_UNIX socket reparse point.");
            }

            return true;
        }

        throw new PlatformNotSupportedException("UDS cleanup is only supported on Linux and Windows.");
    }

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial IntPtr FindFirstFile(string fileName, WindowsFindData* findData);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(IntPtr search);

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WindowsFindData
    {
        public FileAttributes Attributes;
        public FILETIME CreationTime;
        public FILETIME LastAccessTime;
        public FILETIME LastWriteTime;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint ReparseTag;
        public uint Reserved;
        public fixed ushort FileName[260];
        public fixed ushort AlternateFileName[14];
    }
}
