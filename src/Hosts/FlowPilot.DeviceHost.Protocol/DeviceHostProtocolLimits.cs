namespace FlowPilot.DeviceHost.Protocol;

/// <summary>
/// Explicit bounded limits for Server–DeviceHost dual-stream gRPC communication (ADR-0002 / ADR-0005).
/// </summary>
public static class DeviceHostProtocolLimits
{
    public const int MaxMessageBytes = 2 * 1024 * 1024;
    public const int MaxChunkBytes = 256 * 1024;
    public const int MaxBatchChunks = 64;
    public const int MaxBatchBytes = 1024 * 1024;
    public const int MaxInFlightRequests = 64;
    public const int PerStreamQueueCapacity = 256;

    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan HeartbeatLostTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ControlRequestTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ChunkFetchTimeout = TimeSpan.FromSeconds(15);
}
