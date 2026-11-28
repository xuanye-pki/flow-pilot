namespace FlowPilot.Modules.Instruments.Contracts;

public sealed record DeviceHostRegistration(
    string DeviceHostId,
    string? AllowedClientCertThumbprint = null,
    string? AllowedClientCertSubject = null,
    bool Enabled = true);

public interface IDeviceHostRegistry
{
    DeviceHostRegistration? GetAuthorizedHost();
}

public interface IDeviceHostGateObserver
{
    void OnCommunicationDisconnected(string reason);
    void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState);
}

public sealed record DeviceHardwareIdentity(
    string SerialNumber,
    string Model,
    string FirmwareVersion,
    string HardwareVersion);

public sealed record DeviceHostSessionSnapshot(
    string? DeviceHostId,
    string? HostSessionId,
    long HostGeneration,
    string? ConnectionSessionId,
    long ConnectionGeneration,
    long AccessGeneration,
    long AuthorityEpoch,
    bool ControlStreamConnected,
    bool SpectrumStreamConnected,
    string? ControlConnectionId,
    string? SpectrumConnectionId,
    bool CanAcceptNewOrdinaryWork,
    bool RequiresReconciliation,
    bool RequiresOperatorConfirmation,
    DeviceHardwareIdentity? HardwareIdentity,
    string? LastGateReason,
    string? AccessSessionId = null);

public enum DeviceCommandStatus
{
    Unspecified = 0,
    Accepted = 1,
    IdempotentReplay = 2,
    SemanticConflict = 3,
    StaleGeneration = 4,
    JournalWriteFailed = 5,
    InstrumentBusy = 6,
    InstrumentDisconnected = 7,
    Rejected = 8,
    StalePermit = 9,
}

public enum DeviceOperationState
{
    Unspecified = 0,
    PreInvokeJournaled = 1,
    InFlight = 2,
    Completed = 3,
    Interrupted = 4,
    Failed = 5,
    Unknown = 6,
    NotExecuted = 7,
    SemanticConflict = 8,
}

public enum DeviceStopStatus
{
    Unspecified = 0,
    Stopped = 1,
    AlreadyCompleted = 2,
    TargetNotFound = 3,
    TimedOutIsolated = 4,
    StopLogDegradedStopped = 5,
    Failed = 6,
}

public sealed record PassiveScanCommandRequest(
    string OperationId,
    string DeviceCommandId,
    string ActionType,
    string ActionVersion,
    string SemanticDigest,
    double StartWavelengthNm,
    double EndWavelengthNm,
    double IntervalNm,
    uint ScanSpeedCode,
    string? ExpectedConnectionSessionId = null,
    string? ExpectedAccessSessionId = null,
    long? AuthorityEpoch = null);

public sealed record DeviceCommandDispatchResult(
    string OperationId,
    string DeviceCommandId,
    DeviceCommandStatus Status,
    long HostGeneration,
    long ConnectionGeneration,
    DeviceOperationState ExecutionState,
    uint ObservedPoints,
    string? Detail);

public sealed record DeviceStopRequest(
    string StopOperationId,
    string TargetOperationId,
    string Reason,
    bool PriorityUrgent = true);

public sealed record DeviceStopResult(
    string StopOperationId,
    string TargetOperationId,
    DeviceStopStatus Status,
    bool EvidenceGap,
    uint ObservedPoints,
    string? Detail);

public sealed record DeviceOperationQueryResult(
    string OperationId,
    bool Found,
    string? DeviceCommandId,
    string? SemanticDigest,
    long HostGeneration,
    long ConnectionGeneration,
    DeviceOperationState ExecutionState,
    uint ObservedPoints,
    uint UnackedChunkCount,
    bool EvidenceGap,
    string? Detail);

public sealed record DeviceSpoolChunk(
    string OperationId,
    string StreamId,
    uint ChunkIndex,
    uint StartPointIndex,
    uint PointCount,
    byte[] Payload,
    string ChunkDigest,
    bool IsFinalChunk);

public sealed record DeviceSpoolBatchResult(
    string OperationId,
    string StreamId,
    IReadOnlyList<DeviceSpoolChunk> Chunks,
    bool HasMore,
    uint TotalUnackedRemaining);

public sealed record DeviceSpoolAckResult(
    string OperationId,
    string StreamId,
    bool Accepted,
    uint DeletedCount,
    string? Detail);

public sealed record DeviceHostLiveSessionState(
    bool Reachable,
    bool InstrumentConnected,
    uint PendingSpoolChunks,
    string? ActiveOperationId,
    string? Detail = null);

/// <summary>
/// Clean business port owned by FlowPilot.Modules.Instruments (zero gRPC/Protobuf/SDK types).
/// Implemented by FlowPilot.Server.DeviceHostAdapter.
/// </summary>
public interface IDeviceHostGateway
{
    DeviceHostSessionSnapshot GetSessionSnapshot();

    Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(
        CancellationToken cancellationToken = default);

    Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(
        PassiveScanCommandRequest request,
        CancellationToken cancellationToken = default);

    Task<DeviceStopResult> DispatchStopAsync(
        DeviceStopRequest request,
        CancellationToken cancellationToken = default);

    Task<DeviceOperationQueryResult> QueryOperationAsync(
        string operationId,
        CancellationToken cancellationToken = default);

    Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        uint maxChunks = 64,
        uint maxBytes = 1024 * 1024,
        CancellationToken cancellationToken = default);

    Task<DeviceSpoolAckResult> AckSpoolRangeAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        uint toChunkIndexInclusive,
        CancellationToken cancellationToken = default);

    void MarkReconciliationRequired(string reason);

    void MarkReconciliationCompleted();

    bool ConfirmRecoveryAndReopenAcceptance(string operatorName, string reason, long? authorityEpoch = null);
}
