using System.Security.Cryptography;
using System.Text;

namespace FlowPilot.HostRuntime;

public static class SingleInstanceLockIdentity
{
    public const string ServerLockName = "flowpilot-server";
    public const string DeviceHostLockPrefix = "flowpilot-devicehost-v1-";

    public static string ComputeDeviceHostLockName(string journalPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(journalPath);

        var canonicalPath = NormalizeCanonicalPath(journalPath);
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPath));
        var hashHex16 = Convert.ToHexStringLower(hashBytes, 0, 8);
        return DeviceHostLockPrefix + hashHex16;
    }

    public static bool IsDeviceHostLockName(string? lockName) =>
        !string.IsNullOrWhiteSpace(lockName) &&
        lockName.StartsWith(DeviceHostLockPrefix, StringComparison.Ordinal) &&
        lockName.Length == DeviceHostLockPrefix.Length + 16;

    public static string NormalizeCanonicalPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path.Trim());
        fullPath = Path.TrimEndingDirectorySeparator(fullPath);

        if (OperatingSystem.IsWindows())
        {
            fullPath = fullPath.ToUpperInvariant();
        }

        return fullPath;
    }

    public static string ResolveDefaultLockDirectory()
    {
        if (OperatingSystem.IsLinux())
        {
            const string systemRunRoot = "/run/flow-pilot";
            if (Directory.Exists(systemRunRoot))
            {
                return Path.Combine(systemRunRoot, "locks");
            }

            try
            {
                Directory.CreateDirectory(Path.Combine(systemRunRoot, "locks"));
                return Path.Combine(systemRunRoot, "locks");
            }
            catch (UnauthorizedAccessException)
            {
                // Non-root environment without systemd RuntimeDirectory=flow-pilot.
            }
            catch (IOException)
            {
                // Read-only /run without pre-provisioned runtime directory.
            }

            var xdgRuntimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrWhiteSpace(xdgRuntimeDir) &&
                !IsTempPath(xdgRuntimeDir))
            {
                return Path.Combine(xdgRuntimeDir, "flow-pilot", "locks");
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData) && !IsTempPath(localAppData))
            {
                return Path.Combine(localAppData, "flow-pilot", "locks");
            }

            throw new InvalidOperationException(
                "Unable to resolve a controlled non-temporary lock directory on Linux. Configure FlowPilot:Runtime:LockDirectory or provision /run/flow-pilot.");
        }

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "FlowPilot",
                "run");
        }

        throw new PlatformNotSupportedException("Flow Pilot single-instance locks are only supported on Linux and Windows.");
    }

    private static bool IsTempPath(string directoryPath)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        return string.Equals(normalized, "/tmp", StringComparison.Ordinal) ||
               normalized.StartsWith("/tmp/", StringComparison.Ordinal);
    }
}
