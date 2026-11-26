namespace FlowPilot.DeviceHost.Storage;

/// <summary>
/// Verifies and secures local directory permissions before opening DeviceHost SQLite storage (ADR-0003).
/// </summary>
public static class LocalDirectoryPermissionGuard
{
    public static void EnsureSecureDirectory(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException($"Cannot determine parent directory for '{fullPath}'.");
        }

        if (!Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(
                    directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        if (OperatingSystem.IsLinux())
        {
            var mode = File.GetUnixFileMode(directory);
            if ((mode & UnixFileMode.OtherWrite) != 0)
            {
                throw new UnauthorizedAccessException(
                    $"Refusing to use world-writable directory '{directory}' (mode={mode}) for DeviceHost SQLite storage.");
            }
        }
    }
}
