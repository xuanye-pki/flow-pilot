namespace FlowPilot.DeviceHost.Storage;

public sealed class LocalStorageCapacityOptions
{
    /// <summary>
    /// Default multiplier applied to estimated scan payload + SQLite/WAL overhead (ADR-0005: 3x).
    /// </summary>
    public double EstimatedScanMarginMultiplier { get; set; } = 3.0;

    /// <summary>
    /// Default fixed safety margin in bytes (ADR-0005: 32 MiB).
    /// </summary>
    public long MinimumSafetyMarginBytes { get; set; } = 32L * 1024 * 1024;

    /// <summary>
    /// Estimated storage bytes per spectrum point (12-byte raw tuple + SQLite page/index/WAL overhead).
    /// </summary>
    public int BytesPerSpectrumPointEstimate { get; set; } = 64;
}

public sealed record StorageCapacityCheckResult(
    bool Sufficient,
    long AvailableBytes,
    long RequiredBytes,
    long EstimatedScanBytes,
    long UnackedBacklogBytes,
    long WalOverheadBytes,
    string? DiagnosticMessage);

public interface ILocalStorageSpaceMonitor
{
    long GetAvailableFreeBytes(string path);
}

public sealed class DriveInfoLocalStorageSpaceMonitor : ILocalStorageSpaceMonitor
{
    public static readonly DriveInfoLocalStorageSpaceMonitor Instance = new();

    public long GetAvailableFreeBytes(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);

        if (OperatingSystem.IsWindows())
        {
            var root = Path.GetPathRoot(fullPath)
                ?? throw new InvalidOperationException($"Cannot determine filesystem root for '{fullPath}'.");
            return new DriveInfo(root).AvailableFreeSpace;
        }

        // On Unix/Linux, resolve the nearest existing ancestor directory so DriveInfo queries
        // the mounted filesystem hosting the path (statvfs) rather than defaulting to "/".
        var candidate = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrEmpty(candidate) && !Directory.Exists(candidate))
        {
            candidate = Path.GetDirectoryName(candidate);
        }

        var driveTarget = !string.IsNullOrEmpty(candidate) ? candidate : "/";
        return new DriveInfo(driveTarget).AvailableFreeSpace;
    }
}

public static class LocalStorageCapacityEvaluator
{
    public static async Task<StorageCapacityCheckResult> EvaluatePreScanAsync(
        ISpoolStore spoolStore,
        ILocalStorageSpaceMonitor monitor,
        LocalStorageCapacityOptions options,
        int expectedPointCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spoolStore);
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(options);

        var clampedPoints = Math.Max(1, expectedPointCount);
        var estimatedScanBytes = (long)clampedPoints * Math.Max(12, options.BytesPerSpectrumPointEstimate);
        var unackedBacklogBytes = await spoolStore.GetTotalUnackedSpoolBytesAsync(cancellationToken).ConfigureAwait(false);
        var walOverheadBytes = spoolStore.GetDatabaseAndWalBytes();
        var multiplier = Math.Max(1.0, options.EstimatedScanMarginMultiplier);
        var minMargin = Math.Max(0L, options.MinimumSafetyMarginBytes);

        // Required space = (multiplier * estimatedScanBytes) + unackedBacklogBytes + SQLite/WAL overhead + minimum safety margin.
        var requiredBytes = checked((long)Math.Ceiling(estimatedScanBytes * multiplier) + unackedBacklogBytes + walOverheadBytes + minMargin);
        var availableBytes = monitor.GetAvailableFreeBytes(spoolStore.DatabasePath);

        if (availableBytes < requiredBytes)
        {
            return new StorageCapacityCheckResult(
                Sufficient: false,
                AvailableBytes: availableBytes,
                RequiredBytes: requiredBytes,
                EstimatedScanBytes: estimatedScanBytes,
                UnackedBacklogBytes: unackedBacklogBytes,
                WalOverheadBytes: walOverheadBytes,
                DiagnosticMessage:
                    $"Insufficient local storage space before scan: available={availableBytes} bytes, required={requiredBytes} bytes " +
                    $"(estimatedScan={estimatedScanBytes}, multiplier={multiplier:F1}x, unackedBacklog={unackedBacklogBytes}, walOverhead={walOverheadBytes}, safetyMargin={minMargin}).");
        }

        return new StorageCapacityCheckResult(
            Sufficient: true,
            AvailableBytes: availableBytes,
            RequiredBytes: requiredBytes,
            EstimatedScanBytes: estimatedScanBytes,
            UnackedBacklogBytes: unackedBacklogBytes,
            WalOverheadBytes: walOverheadBytes,
            DiagnosticMessage: null);
    }

    public static StorageCapacityCheckResult EvaluateInFlight(
        string databasePath,
        ILocalStorageSpaceMonitor monitor,
        LocalStorageCapacityOptions options,
        int incomingChunkBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(options);

        var multiplier = Math.Max(1.0, options.EstimatedScanMarginMultiplier);
        var minMargin = Math.Max(0L, options.MinimumSafetyMarginBytes);
        var requiredBytes = checked((long)Math.Ceiling(Math.Max(0, incomingChunkBytes) * multiplier) + minMargin);
        var availableBytes = monitor.GetAvailableFreeBytes(databasePath);

        if (availableBytes < requiredBytes)
        {
            return new StorageCapacityCheckResult(
                Sufficient: false,
                AvailableBytes: availableBytes,
                RequiredBytes: requiredBytes,
                EstimatedScanBytes: incomingChunkBytes,
                UnackedBacklogBytes: 0,
                WalOverheadBytes: 0,
                DiagnosticMessage:
                    $"Local storage space exhausted during active scan: available={availableBytes} bytes, required={requiredBytes} bytes.");
        }

        return new StorageCapacityCheckResult(
            Sufficient: true,
            AvailableBytes: availableBytes,
            RequiredBytes: requiredBytes,
            EstimatedScanBytes: incomingChunkBytes,
            UnackedBacklogBytes: 0,
            WalOverheadBytes: 0,
            DiagnosticMessage: null);
    }
}
