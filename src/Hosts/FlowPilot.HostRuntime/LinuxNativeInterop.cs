using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace FlowPilot.HostRuntime;

internal readonly record struct LinuxFileIdentity(uint DevMajor, uint DevMinor, ulong Inode, ushort Mode)
{
    private const ushort FileTypeMask = 0xF000;
    private const ushort SocketFileType = 0xC000;

    public bool IsSocket => (Mode & FileTypeMask) == SocketFileType;

    public bool SameDeviceAndInode(LinuxFileIdentity other) =>
        DevMajor == other.DevMajor &&
        DevMinor == other.DevMinor &&
        Inode == other.Inode;
}

[SupportedOSPlatform("linux")]
internal static partial class LinuxNativeInterop
{
    internal const int LockExclusive = 2; // LOCK_EX
    internal const int LockNonBlocking = 4; // LOCK_NB
    internal const int AtFdCwd = -100; // AT_FDCWD
    internal const int AtSymlinkNoFollow = 0x100; // AT_SYMLINK_NOFOLLOW
    internal const int AtEmptyPath = 0x1000; // AT_EMPTY_PATH
    internal const uint StatxType = 0x0001;
    internal const uint StatxIno = 0x0100;
    internal const int ErrnoEagain = 11; // EAGAIN / EWOULDBLOCK on Linux
    internal const int ErrnoEnoent = 2;
    internal const int ErrnoEacces = 13;

    // struct statx layout is architecture-independent (256 bytes, Linux 4.11+).
    private const int StatxBufferSize = 256;
    private const int OffsetStxMode = 28;
    private const int OffsetStxIno = 32;
    private const int OffsetStxDevMajor = 136;
    private const int OffsetStxDevMinor = 140;

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int FlockNative(int fd, int operation);

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int StatxNative(int dirfd, string pathname, int flags, uint mask, byte* statxbuf);

    internal static bool TryAcquireExclusiveFlock(SafeFileHandle handle, out int errno)
    {
        bool refAdded = false;
        try
        {
            handle.DangerousAddRef(ref refAdded);
            int fd = checked((int)handle.DangerousGetHandle());
            int rc = FlockNative(fd, LockExclusive | LockNonBlocking);
            if (rc == 0)
            {
                errno = 0;
                return true;
            }

            errno = Marshal.GetLastPInvokeError();
            return false;
        }
        finally
        {
            if (refAdded)
            {
                handle.DangerousRelease();
            }
        }
    }

    internal static unsafe bool TryStatxFd(SafeFileHandle handle, out LinuxFileIdentity identity, out int errno)
    {
        bool refAdded = false;
        try
        {
            handle.DangerousAddRef(ref refAdded);
            int fd = checked((int)handle.DangerousGetHandle());
            Span<byte> buffer = stackalloc byte[StatxBufferSize];
            buffer.Clear();

            fixed (byte* ptr = buffer)
            {
                int rc = StatxNative(fd, string.Empty, AtEmptyPath, StatxType | StatxIno, ptr);
                if (rc != 0)
                {
                    errno = Marshal.GetLastPInvokeError();
                    identity = default;
                    return false;
                }
            }

            identity = ParseStatx(buffer);
            errno = 0;
            return true;
        }
        finally
        {
            if (refAdded)
            {
                handle.DangerousRelease();
            }
        }
    }

    internal static unsafe bool TryStatxPathNoFollow(string path, out LinuxFileIdentity identity, out int errno)
    {
        Span<byte> buffer = stackalloc byte[StatxBufferSize];
        buffer.Clear();

        fixed (byte* ptr = buffer)
        {
            int rc = StatxNative(AtFdCwd, path, AtSymlinkNoFollow, StatxType | StatxIno, ptr);
            if (rc != 0)
            {
                errno = Marshal.GetLastPInvokeError();
                identity = default;
                return false;
            }
        }

        identity = ParseStatx(buffer);
        errno = 0;
        return true;
    }

    private static LinuxFileIdentity ParseStatx(ReadOnlySpan<byte> buffer)
    {
        ushort mode = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(OffsetStxMode, 2));
        ulong inode = BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(OffsetStxIno, 8));
        uint devMajor = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(OffsetStxDevMajor, 4));
        uint devMinor = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(OffsetStxDevMinor, 4));
        return new LinuxFileIdentity(devMajor, devMinor, inode, mode);
    }
}
