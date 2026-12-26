namespace FlowPilot.Tests.Support;

internal static class ShortTempDirectory
{
    // Windows Unix domain socket paths are limited to 108 bytes (sun_path),
    // so tests creating nested .sock files use a short unique directory under Path.GetTempPath().
    public static string Create(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid().ToString("N")[..12]}");
        Directory.CreateDirectory(path);
        return path;
    }
}
