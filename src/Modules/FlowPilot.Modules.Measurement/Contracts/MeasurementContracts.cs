using System.Data.Common;

namespace FlowPilot.Modules.Measurement.Contracts;

public enum AcquisitionState
{
    Accepted = 0,
    Armed = 1,
    Running = 2,
    Completing = 3,
    Completed = 4,
    Interrupted = 5,
    Failed = 6,
    Unknown = 7,
    Rejected = 8,
}

public enum SpectrumCoverageState
{
    None = 0,
    Partial = 1,
    Full = 2,
}

public sealed record MeasurementPersistenceOptions
{
    public string ConnectionString { get; init; } = string.Empty;

    public string DefaultInstrumentId { get; init; } = "inst-phoenix-1";
}

public sealed record MeasurementAdvancementOptions
{
    public TimeSpan RescanInterval { get; init; } = TimeSpan.FromSeconds(2);

    public int PageLimit { get; init; } = 50;

    public TimeSpan ActivePollDelay { get; init; } = TimeSpan.FromMilliseconds(50);

    public bool EnableBackgroundWorker { get; init; } = true;
}

public sealed record OpticalVerificationEvidence(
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

public sealed record PassiveScanMethodSnapshot(
    double StartWavelengthNm,
    double EndWavelengthNm,
    double IntervalNm,
    uint ScanSpeedCode,
    int ExpectedPointCount,
    string ActionType,
    int ActionVersion,
    string SemanticDigest,
    string SourceKind = "Manual",
    Guid? MethodId = null,
    string? MethodCode = null,
    string? MethodName = null,
    Guid? MethodRevisionId = null,
    int? MethodRevisionNumber = null,
    double? ScanSpeedNmPerMin = null,
    string MeasurementMode = "Absorbance",
    string ResultUnit = "A",
    double? SlitBandwidthNm = null,
    int? SlitPositionIndex = null,
    bool? UvLampEnabled = null,
    bool? VisibleLampEnabled = null,
    int? LampSwitchWavelengthNm = null,
    int? EffectiveLampSwitchWavelengthNm = null,
    MethodPublicationSnapshot? MethodPublication = null);

// Publication evidence from Methods, independent of the acquisition action and any processing configuration.
public sealed record MethodPublicationSnapshot(
    long DraftVersion,
    DateTimeOffset PublishedAtUtc,
    string SourceSemanticDigest,
    string? MethodDescription,
    string AcquisitionType,
    int? ConfigurationSchemaVersion,
    string? InstrumentModel,
    string? CapabilityVersion,
    string? ValidationVersion,
    string? PublishedBy,
    int? PublishedSlitPositionIndex = null);

public sealed record StartAcquisitionRequest(
    string IdempotencyKey,
    string? InstrumentId,
    double StartWavelengthNm,
    double EndWavelengthNm,
    double IntervalNm,
    uint ScanSpeedCode = 7,
    string? SampleLabel = null,
    Guid? MethodRevisionId = null);

public sealed record RecoveryConfirmationInfo(
    Guid ConfirmationId,
    string OperatorName,
    string Reason,
    DateTimeOffset ConfirmedAtUtc);

public sealed record AcquisitionRecord(
    Guid AcquisitionId,
    Guid RequestId,
    string InstrumentId,
    Guid? OperationId,
    string? SampleLabel,
    PassiveScanMethodSnapshot MethodSnapshot,
    SpectrumCoverageState CoverageState,
    int ReceivedPointCount,
    int ExpectedPointCount,
    Guid? ArtifactId,
    AcquisitionState State,
    string? FailureReason,
    long Version,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    RecoveryConfirmationInfo? RecoveryConfirmation = null,
    Guid? MethodId = null,
    string? MethodCode = null,
    string? MethodName = null,
    Guid? MethodRevisionId = null,
    int? MethodRevisionNumber = null,
    string MeasurementMode = "Absorbance",
    string ResultUnit = "A",
    OpticalVerificationEvidence? DeviceEvidence = null);

public enum StartAcquisitionStatus
{
    Accepted = 0,
    IdempotentReplay = 1,
    InvalidParameters = 2,
    GateClosed = 3,
    InstrumentBusy = 4,
    UnknownOperationBlocking = 5,
    IdempotencyConflict = 6,
    InstrumentNotFound = 7,
    MethodRevisionNotFound = 8,
    MethodRevisionNotPublished = 9,
}

public sealed record StartAcquisitionResult(
    StartAcquisitionStatus Status,
    AcquisitionRecord? Acquisition,
    string? ErrorMessage = null);

public enum StopAcquisitionStatus
{
    StopRequested = 0,
    AlreadyTerminal = 1,
    NotFound = 2,
    DeviceUnavailable = 3,
    Failed = 4,
}

public sealed record StopAcquisitionResult(
    StopAcquisitionStatus Status,
    AcquisitionRecord? Acquisition,
    string? Detail = null);

public sealed record AcquisitionListResult(
    IReadOnlyList<AcquisitionRecord> Items,
    int TotalCount);

public sealed record SpectrumPointDto(
    double WavelengthNm,
    double SignalValue);

public sealed record AcquisitionSpectrumResult(
    Guid AcquisitionId,
    Guid? ArtifactId,
    bool IsPartial,
    int PointCount,
    string XUnit,
    string YUnit,
    IReadOnlyList<SpectrumPointDto> Points);

public sealed record ArtifactDownloadResult(
    Guid ArtifactId,
    string FileName,
    string ContentSha256,
    byte[] Content);

/// <summary>
/// Seam A (FT-01): in-memory wakeup signal dispatcher for the single Server background advancement loop.
/// Production default wakes the Channel; tests may drop signals to deterministically verify PeriodicTimer recovery.
/// </summary>
public interface ISignalDispatcher
{
    ValueTask SignalWorkAvailableAsync(string reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional notification hook for real-time updates (ticket #24 SignalR plugs in here; default is NoOp).
/// </summary>
public interface IAcquisitionEventPublisher
{
    ValueTask PublishAcquisitionUpdatedAsync(AcquisitionRecord acquisition, CancellationToken cancellationToken = default);

    ValueTask PublishSpectrumChunkStagedAsync(
        Guid acquisitionId,
        int startIndex,
        IReadOnlyList<SpectrumPointDto> points,
        int totalReceivedPoints,
        string? yUnit = null,
        CancellationToken cancellationToken = default);

    ValueTask PublishSystemStatusChangedAsync(
        string instrumentId,
        string gateState,
        string? reason,
        CancellationToken cancellationToken = default);

    ValueTask PublishInstrumentTelemetryUpdatedAsync(
        string instrumentId,
        object? telemetry,
        CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}

public interface IMeasurementAcquisitionService
{
    Task<StartAcquisitionResult> StartAcquisitionAsync(
        StartAcquisitionRequest request,
        CancellationToken cancellationToken = default);

    Task<StopAcquisitionResult> StopAcquisitionAsync(
        Guid acquisitionId,
        string? reason = null,
        CancellationToken cancellationToken = default);

    Task<AcquisitionRecord?> GetAcquisitionAsync(
        Guid acquisitionId,
        CancellationToken cancellationToken = default);

    Task<AcquisitionRecord?> GetAcquisitionByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<AcquisitionListResult> ListAcquisitionsAsync(
        int limit = 50,
        int offset = 0,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, AcquisitionRecord>> GetAcquisitionsByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default);

    Task<AcquisitionSpectrumResult?> GetSpectrumAsync(
        Guid acquisitionId,
        CancellationToken cancellationToken = default);

    Task<ArtifactDownloadResult?> GetArtifactDownloadAsync(
        Guid acquisitionId,
        CancellationToken cancellationToken = default);

    Task<int> AdvancePendingAcquisitionsOnceAsync(CancellationToken cancellationToken = default);
}

// ============================================================================
// Consumer Ports declared by Measurement and implemented by Server.Integration
// ============================================================================

public enum PortArmStatus
{
    Armed = 0,
    GateClosed = 1,
    InstrumentBusy = 2,
    UnknownOperationBlocking = 3,
    InstrumentNotFound = 4,
    IdempotencyConflict = 5,
}

public sealed record ArmInstrumentOperationCommand(
    Guid OperationId,
    string InstrumentId,
    Guid DeviceCommandId,
    string ActionType,
    int ActionVersion,
    string SemanticDigest);

public sealed record ArmInstrumentOperationOutcome(
    PortArmStatus Status,
    long AuthorityEpoch,
    long OperationVersion,
    string? DiagnosticMessage = null);

public enum PortDispatchStatus
{
    Accepted = 0,
    IdempotentReplay = 1,
    RejectedNotExecuted = 2,
    TransientCommunicationError = 3,
}

public sealed record DispatchInstrumentScanCommand(
    Guid OperationId,
    Guid DeviceCommandId,
    string ActionType,
    int ActionVersion,
    string SemanticDigest,
    double StartWavelengthNm,
    double EndWavelengthNm,
    double IntervalNm,
    uint ScanSpeedCode,
    string? ExpectedConnectionSessionId = null,
    string? ExpectedAccessSessionId = null,
    long AuthorityEpoch = 0,
    int? SlitPositionIndex = null,
    double? SlitBandwidthNm = null,
    bool? UvLampEnabled = null,
    bool? VisibleLampEnabled = null,
    int? LampSwitchWavelengthNm = null,
    string? MeasurementMode = null,
    string? SampleLabel = null);

public sealed record DispatchInstrumentScanOutcome(
    PortDispatchStatus Status,
    long HostGeneration,
    long ConnectionGeneration,
    string? Detail = null);

public enum PortStopStatus
{
    Stopped = 0,
    AlreadyCompleted = 1,
    TargetNotFound = 2,
    TimedOutIsolated = 3,
    StopLogDegradedStopped = 4,
    DeviceUnavailable = 5,
    Failed = 6,
}

public sealed record StopInstrumentScanCommand(
    Guid StopOperationId,
    Guid TargetOperationId,
    string Reason);

public sealed record StopInstrumentScanOutcome(
    PortStopStatus Status,
    bool EvidenceGap,
    uint ObservedPoints,
    string? Detail = null);

public enum PortOperationExecutionState
{
    Prepared = 0,
    Armed = 1,
    Running = 2,
    Completed = 3,
    Interrupted = 4,
    Failed = 5,
    Unknown = 6,
    NotExecuted = 7,
}

public sealed record QueryInstrumentOperationOutcome(
    bool Reachable,
    bool Found,
    PortOperationExecutionState ExecutionState,
    long HostGeneration,
    long ConnectionGeneration,
    uint ObservedPoints,
    uint UnackedChunkCount,
    bool EvidenceGap,
    string? Detail = null,
    bool RequiresRecoveryConfirmation = false,
    OpticalVerificationEvidence? DeviceEvidence = null);

public sealed record InstrumentOperationEvidence(
    Guid OperationId,
    string InstrumentId,
    Guid DeviceCommandId,
    long AuthorityEpoch,
    long HostGeneration,
    long ConnectionGeneration,
    PortOperationExecutionState State,
    long Version,
    string? StatusDetail,
    string? ConnectionSessionId = null,
    string? AccessSessionId = null);

public sealed record AdvanceInstrumentOperationCommand(
    Guid OperationId,
    PortOperationExecutionState TargetState,
    long ExpectedVersion,
    long ExpectedAuthorityEpoch,
    long? HostGeneration = null,
    long? ConnectionGeneration = null,
    string? StatusDetail = null,
    bool RequiresRecoveryConfirmation = false);

public sealed record AdvanceInstrumentOperationOutcome(
    bool Updated,
    string? DiagnosticMessage = null);

public sealed record DecodedSpoolChunk(
    string StreamId,
    uint ChunkIndex,
    uint StartPointIndex,
    uint PointCount,
    IReadOnlyList<SpectrumPointDto> Points,
    bool IsFinalChunk);

public sealed record FetchSpoolBatchOutcome(
    bool Reachable,
    IReadOnlyList<DecodedSpoolChunk> Chunks,
    bool HasMore,
    uint TotalUnackedRemaining,
    string? Detail = null);

public sealed record AckSpoolRangeOutcome(
    bool Accepted,
    uint DeletedCount,
    string? Detail = null);

public sealed record ReconciliationCompletionOutcome(
    bool Transitioned,
    string? GateState = null,
    string? GateReason = null);

public interface IAcquisitionInstrumentPort
{
    string? GetReconciliationInstrumentId(string defaultInstrumentId) => defaultInstrumentId;

    Task<ArmInstrumentOperationOutcome> TryArmOperationInTransactionAsync(
        DbConnection connection,
        DbTransaction transaction,
        ArmInstrumentOperationCommand command,
        CancellationToken cancellationToken = default);

    Task<InstrumentOperationEvidence?> GetOperationEvidenceAsync(
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<DispatchInstrumentScanOutcome> DispatchScanAsync(
        DispatchInstrumentScanCommand command,
        CancellationToken cancellationToken = default);

    Task<StopInstrumentScanOutcome> DispatchStopAsync(
        StopInstrumentScanCommand command,
        CancellationToken cancellationToken = default);

    Task<QueryInstrumentOperationOutcome> QueryOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<FetchSpoolBatchOutcome> FetchSpoolChunksAsync(
        Guid operationId,
        string streamId,
        uint fromChunkIndex,
        uint maxChunks = 64,
        uint maxBytes = 1024 * 1024,
        string? measurementMode = null,
        CancellationToken cancellationToken = default);

    Task<AckSpoolRangeOutcome> AckSpoolRangeAsync(
        Guid operationId,
        string streamId,
        uint fromChunkIndex,
        uint toChunkIndexInclusive,
        CancellationToken cancellationToken = default);

    Task<ReconciliationCompletionOutcome> TryCompleteReconciliationAsync(
        string instrumentId,
        bool hasPendingAcquisitions,
        CancellationToken cancellationToken = default);

    Task<AdvanceInstrumentOperationOutcome> AdvanceOperationStateAsync(
        AdvanceInstrumentOperationCommand command,
        CancellationToken cancellationToken = default);

    Task<bool> ReleaseActiveOperationSlotAsync(
        string instrumentId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, RecoveryConfirmationInfo>> GetRecoveryConfirmationsByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default);
}

public sealed record StageChunkCommand(
    Guid CommitOperationId,
    Guid OperationId,
    string StreamId,
    int ChunkIndex,
    int StartIndex,
    IReadOnlyList<SpectrumPointDto> Points);

public sealed record StageChunkOutcome(
    bool DurableAckGranted,
    bool ConflictQuarantined,
    int PointCount,
    string? DiagnosticMessage = null);

public sealed record PublishArtifactCommand(
    Guid CommitOperationId,
    Guid AcquisitionId,
    Guid OperationId,
    string InstrumentId,
    string StreamId,
    bool IsPartial,
    string? SampleLabel,
    PassiveScanMethodSnapshot MethodSnapshot,
    DateTimeOffset AcquiredAtUtc);

public sealed record PublishArtifactOutcome(
    bool Committed,
    Guid? ArtifactId,
    int PointCount,
    bool IsPartial,
    string? ContentSha256,
    string? DiagnosticMessage = null,
    bool PublicationDeferred = false);

public sealed record ReadSpectrumOutcome(
    Guid? ArtifactId,
    bool IsPartial,
    string XUnit,
    string YUnit,
    IReadOnlyList<SpectrumPointDto> Points);

public sealed record ArtifactPublicationReadiness(
    bool IsReady,
    string? Reason = null);

public interface IAcquisitionScientificDataPort
{
    Task<ArtifactPublicationReadiness> GetArtifactPublicationReadinessAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ArtifactPublicationReadiness(IsReady: true));

    Task EnsureCommitOperationAsync(
        Guid commitOperationId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<StageChunkOutcome> StageChunkAsync(
        StageChunkCommand command,
        CancellationToken cancellationToken = default);

    Task<PublishArtifactOutcome> SealAndPublishAsync(
        PublishArtifactCommand command,
        CancellationToken cancellationToken = default);

    Task CloseFailedAsync(
        Guid commitOperationId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<ReadSpectrumOutcome?> ReadArtifactSpectrumAsync(
        Guid artifactId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SpectrumPointDto>> ReadStagedSpectrumPointsAsync(
        Guid commitOperationId,
        string streamId,
        CancellationToken cancellationToken = default);

    Task<ArtifactDownloadResult?> ReadArtifactBytesAsync(
        Guid artifactId,
        CancellationToken cancellationToken = default);
}

public enum MethodRevisionLookupStatus
{
    Published = 0,
    DraftOnly = 1,
    NotFound = 2,
}

public sealed record MethodRevisionLookupOutcome(
    MethodRevisionLookupStatus Status,
    Guid? RevisionId = null,
    Guid? MethodId = null,
    string? MethodCode = null,
    string? MethodName = null,
    int? RevisionNumber = null,
    double StartWavelengthNm = 0,
    double EndWavelengthNm = 0,
    double IntervalNm = 0,
    uint ScanSpeedCode = 7,
    double ScanSpeedNmPerMin = 0,
    string MeasurementMode = "Absorbance",
    string ResultUnit = "A",
    double SlitBandwidthNm = 2.0,
    int SlitPositionIndex = 2,
    bool UvLampEnabled = true,
    bool VisibleLampEnabled = true,
    int? LampSwitchWavelengthNm = null,
    int? EffectiveLampSwitchWavelengthNm = null,
    int ExpectedPointCount = 0,
    MethodPublicationSnapshot? MethodPublication = null);

public interface IMethodRevisionLookupPort
{
    Task<MethodRevisionLookupOutcome> LookupRevisionAsync(
        Guid revisionId,
        CancellationToken cancellationToken = default);
}
