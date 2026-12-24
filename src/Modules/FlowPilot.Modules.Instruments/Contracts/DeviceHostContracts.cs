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
    void OnCommunicationDisconnected(string reason, bool runtimeAlreadySynced)
        => OnCommunicationDisconnected(reason);
    void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState);
    void OnHostStatusChanged(DeviceHostSessionSnapshot snapshot) { }
    void OnInstrumentTelemetryChanged(DeviceHostSessionSnapshot snapshot) { }
}

public enum InstrumentLinkState
{
    Unspecified = 0,
    Connected = 1,
    ReconnectingFast = 2,
    OfflineRetrying = 3,
    PollingTimeoutHold = 4,
    HardwareIdentityMismatch = 5,
    NotSelected = 6,
}

public enum HostBlockingReasonCode
{
    Unspecified = 0,
    InstrumentReconnecting = 1,
    InstrumentOffline = 2,
    InstrumentPollingTimeoutHold = 3,
    InstrumentNotIdle = 4,
    HardwareIdentityMismatch = 5,
    ActiveOperationInProgress = 6,
    PendingSpoolBacklog = 7,
    UnconfirmedUnknownOperation = 8,
    RecoveryConfirmationRequired = 9,
    InsufficientStorageSpace = 10,
    ConfirmationSyncPending = 11,
    ShuttingDown = 12,
    InstrumentNotSelected = 13,
}

public sealed record HostBlockingReason(
    HostBlockingReasonCode Code,
    string Summary,
    string NextStep)
{
    public bool AllowsRecoveryConfirmation => Code is
        HostBlockingReasonCode.ConfirmationSyncPending or
        HostBlockingReasonCode.RecoveryConfirmationRequired or
        HostBlockingReasonCode.UnconfirmedUnknownOperation;
}

public static class HostStatusCodeFormatter
{
    public static string ToWireCode(InstrumentLinkState state) => ToScreamingSnakeCase(state);

    public static string ToWireCode(HostBlockingReasonCode code) => ToScreamingSnakeCase(code);

    private static string ToScreamingSnakeCase<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        var name = Enum.GetName(value);
        if (string.IsNullOrEmpty(name))
        {
            return "UNSPECIFIED";
        }

        var sb = new System.Text.StringBuilder(name.Length + 6);
        for (var i = 0; i < name.Length; i++)
        {
            var ch = name[i];
            if (i > 0 && char.IsUpper(ch) && !char.IsUpper(name[i - 1]))
            {
                sb.Append('_');
            }

            sb.Append(char.ToUpperInvariant(ch));
        }

        return sb.ToString();
    }
}

public sealed record DeviceHardwareIdentity(
    string SerialNumber,
    string Model,
    string FirmwareVersion,
    string HardwareVersion);

public sealed record DeviceInstrumentTelemetry(
    double? WavelengthNm = null,
    int? SampleAdc = null,
    int? ReferenceAdc = null,
    double? SlitWidthNm = null,
    bool? UvLampOn = null,
    bool? VisibleLampOn = null,
    int? CellChangerPosition = null,
    string? CellChangerModel = null,
    string? MeasurementMode = null,
    DateTimeOffset? ObservedAtUtc = null);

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
    string? AccessSessionId = null,
    InstrumentLinkState InstrumentLinkState = InstrumentLinkState.Unspecified,
    string InstrumentState = "Unknown",
    uint? InstrumentErrorCode = null,
    bool CanExecuteNewScan = false,
    IReadOnlyList<HostBlockingReason>? BlockingReasons = null,
    uint PendingSpoolChunks = 0,
    string? ActiveOperationId = null,
    long RecoveryRevision = 0,
    bool RecoveryRevocationPending = false,
    string? SelectedInstrumentId = null,
    DeviceInstrumentTelemetry? Telemetry = null)
{
    public bool IsSameRecoverySession(DeviceHostSessionSnapshot other) =>
        ControlStreamConnected && SpectrumStreamConnected &&
        other.ControlStreamConnected && other.SpectrumStreamConnected &&
        !RecoveryRevocationPending && !other.RecoveryRevocationPending &&
        RecoveryRevision == other.RecoveryRevision &&
        HostSessionId == other.HostSessionId &&
        AccessSessionId == other.AccessSessionId &&
        SelectedInstrumentId == other.SelectedInstrumentId &&
        ConnectionSessionId == other.ConnectionSessionId &&
        AuthorityEpoch == other.AuthorityEpoch;
}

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

public sealed record OpticalSetupCommandParameters(
    int SlitPositionIndex,
    double SlitBandwidthNm,
    bool UvLampEnabled,
    bool VisibleLampEnabled,
    int? LampSwitchWavelengthNm,
    string MeasurementMode);

public sealed record DeviceOpticalVerificationEvidence(
    string Stage,
    string? BlockingReason,
    bool SlitApplied,
    int? VerifiedSlitPositionIndex,
    double? VerifiedSlitBandwidthNm,
    bool LampsApplied,
    bool? VerifiedUvLampEnabled,
    bool? VerifiedVisibleLampEnabled,
    bool LampSwitchApplied,
    int? VerifiedLampSwitchWavelengthNm,
    bool SpeedApplied,
    uint? VerifiedScanSpeedCode,
    bool ReadinessVerified,
    bool BaselineOrReferenceVerified,
    IReadOnlyList<string> UnverifiedFields,
    DateTimeOffset? ObservedAtUtc);

public enum DeviceAutoZeroMode
{
    Sample = 0,
    Percent100 = 1,
    Percent0 = 2,
}

public sealed record AutoZeroCommandRequest(
    string OperationId,
    string DeviceCommandId,
    string ActionType,
    string ActionVersion,
    string SemanticDigest,
    DeviceAutoZeroMode Mode = DeviceAutoZeroMode.Percent100,
    string? ExpectedConnectionSessionId = null,
    string? ExpectedAccessSessionId = null,
    long? AuthorityEpoch = null);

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
    long? AuthorityEpoch = null,
    OpticalSetupCommandParameters? OpticalSetup = null,
    string? SampleLabel = null);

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
    string? Detail,
    bool RequiresRecoveryConfirmation = false,
    DeviceOpticalVerificationEvidence? OpticalEvidence = null);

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
    string? Detail = null,
    InstrumentLinkState InstrumentLinkState = InstrumentLinkState.Unspecified,
    bool CanExecuteNewScan = false,
    IReadOnlyList<HostBlockingReason>? BlockingReasons = null,
    string InstrumentState = "Unknown",
    IReadOnlyList<Guid>? LocalRecoveryOperationIds = null);

public sealed record RebuildInstrumentSessionResult(
    bool Accepted,
    bool Succeeded,
    string? ConnectionSessionId,
    long ConnectionGeneration,
    InstrumentLinkState InstrumentLinkState,
    string? Detail);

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

    Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(
        AutoZeroCommandRequest request,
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

    bool TryReopenAcceptanceAfterReconciliation(DeviceHostSessionSnapshot reconciledSession, long authorityEpoch) => false;

    bool TryMarkRecoveryReadyForConfirmation(DeviceHostSessionSnapshot reconciledSession) => false;

    bool SynchronizeRecoveryAcceptance(
        DeviceHostSessionSnapshot reconciledSession,
        long authorityEpoch,
        TechnicalConfirmationSummary? confirmation) => false;

    Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(
        string? reason = null,
        CancellationToken cancellationToken = default);
}
