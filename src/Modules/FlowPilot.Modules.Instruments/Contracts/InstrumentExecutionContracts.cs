using System.Data.Common;

namespace FlowPilot.Modules.Instruments.Contracts;

public static class InstrumentGateStates
{
    public const string Open = "Open";
    public const string BlockedReconciling = "BlockedReconciling";
    public const string BlockedCommunication = "BlockedCommunication";
    public const string BlockedOperatorConfirmation = "BlockedOperatorConfirmation";
    public const string BlockedUnknownOperation = "BlockedUnknownOperation";
}

public enum InstrumentOperationState
{
    Prepared = 0,
    Armed = 1,
    Running = 2,
    Completed = 3,
    Interrupted = 4,
    Failed = 5,
    Unknown = 6,
}

public sealed record InstrumentsPersistenceOptions
{
    public string ConnectionString { get; init; } = string.Empty;

    public string DefaultDeviceHostId { get; init; } = "host-1";

    public string DefaultInstrumentId { get; init; } = "inst-phoenix-1";

    public string DefaultInstrumentModel { get; init; } = "GA";

    public string DefaultInstrumentSerialNumber { get; init; } = "SIM-PHOENIX-0001";

    public string TransportMode { get; init; } = "uds";

    public bool UseManagedInstrumentSelection { get; init; }
}

public sealed record InstrumentRuntimeSnapshot(
    string InstrumentId,
    string DeviceHostId,
    long AuthorityEpoch,
    long HostGeneration,
    long ConnectionGeneration,
    Guid? ActiveOperationId,
    string GateState,
    string? GateReason,
    bool RequiresOperatorConfirmation,
    bool HasUnknownOperation,
    long Version,
    DateTimeOffset UpdatedAtUtc)
{
    public bool CanAcceptNewWork =>
        string.Equals(GateState, InstrumentGateStates.Open, StringComparison.Ordinal) &&
        !RequiresOperatorConfirmation &&
        !HasUnknownOperation &&
        ActiveOperationId is null;

    public bool CanSubmitConfirmation(
        DeviceHostSessionSnapshot hostSession,
        bool processRequiresOperatorConfirmation = false)
    {
        ArgumentNullException.ThrowIfNull(hostSession);

        var requiresConfirmation = RequiresOperatorConfirmation || processRequiresOperatorConfirmation;
        var hasUnknownOp = HasUnknownOperation;
        var dualStreamConnected = hostSession.ControlStreamConnected && hostSession.SpectrumStreamConnected;
        var hostConnectedAndIdle =
            hostSession.InstrumentLinkState == InstrumentLinkState.Connected &&
            string.Equals(hostSession.InstrumentState, "Idle", StringComparison.OrdinalIgnoreCase);
        var needsConfirmation =
            !string.Equals(GateState, InstrumentGateStates.Open, StringComparison.Ordinal) ||
            requiresConfirmation ||
            hasUnknownOp;

        return dualStreamConnected &&
               hostConnectedAndIdle &&
               !hostSession.RecoveryRevocationPending &&
               hostSession.BlockingReasons?.Any(reason => !reason.AllowsRecoveryConfirmation) != true &&
               !hostSession.RequiresReconciliation &&
               hostSession.PendingSpoolChunks == 0 &&
               string.IsNullOrWhiteSpace(hostSession.ActiveOperationId) &&
               !string.Equals(GateState, InstrumentGateStates.BlockedCommunication, StringComparison.Ordinal) &&
               !string.Equals(GateState, InstrumentGateStates.BlockedReconciling, StringComparison.Ordinal) &&
               ActiveOperationId is null &&
               needsConfirmation &&
               (requiresConfirmation ||
                hasUnknownOp ||
                hostSession.RequiresOperatorConfirmation ||
                string.Equals(GateState, InstrumentGateStates.BlockedOperatorConfirmation, StringComparison.Ordinal) ||
                string.Equals(GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal));
    }
}

public sealed record InstrumentOperationRecord(
    Guid OperationId,
    string InstrumentId,
    Guid DeviceCommandId,
    string ActionType,
    int ActionVersion,
    string SemanticDigest,
    long AuthorityEpoch,
    long HostGeneration,
    long ConnectionGeneration,
    InstrumentOperationState State,
    string? StatusDetail,
    long Version,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? ConnectionSessionId = null,
    string? AccessSessionId = null,
    bool RequiresRecoveryConfirmation = false);

public enum ArmOperationStatus
{
    Armed = 0,
    GateClosed = 1,
    InstrumentBusy = 2,
    UnknownOperationBlocking = 3,
    InstrumentNotFound = 4,
    IdempotencyConflict = 5,
}

public sealed record ArmOperationRequest(
    Guid OperationId,
    string InstrumentId,
    Guid DeviceCommandId,
    string ActionType,
    int ActionVersion,
    string SemanticDigest,
    string? ConnectionSessionId = null,
    string? AccessSessionId = null);

public sealed record ArmOperationResult(
    ArmOperationStatus Status,
    InstrumentOperationRecord? Operation,
    InstrumentRuntimeSnapshot? Runtime,
    string? DiagnosticMessage = null);

public enum AdvanceOperationStatus
{
    Updated = 0,
    RejectedStaleVersion = 1,
    RejectedStaleEpoch = 2,
    RejectedTerminalState = 3,
    NotFound = 4,
}

public sealed record AdvanceOperationStateRequest(
    Guid OperationId,
    InstrumentOperationState TargetState,
    long ExpectedVersion,
    long ExpectedAuthorityEpoch,
    long? HostGeneration = null,
    long? ConnectionGeneration = null,
    string? StatusDetail = null,
    bool RequiresRecoveryConfirmation = false);

public sealed record AdvanceOperationStateResult(
    AdvanceOperationStatus Status,
    InstrumentOperationRecord? Operation,
    string? DiagnosticMessage = null);

public enum TechnicalConfirmationStatus
{
    Confirmed = 0,
    RejectedStaleVersion = 1,
    BlockedByUnknownOperation = 2,
    BlockedByCommunicationDown = 3,
    BlockedByReconciling = 4,
    NotFound = 5,
    RejectedOperationSetMismatch = 6,
    RejectedNoPendingConfirmation = 7,
}

public sealed record TechnicalConfirmationRequest(
    string InstrumentId,
    string OperatorName,
    string Reason,
    long ExpectedRuntimeVersion,
    IReadOnlyList<Guid>? ConfirmedOperationIds = null);

public sealed record TechnicalConfirmationResult(
    TechnicalConfirmationStatus Status,
    Guid? ConfirmationId,
    InstrumentRuntimeSnapshot? Runtime,
    string? DiagnosticMessage = null,
    IReadOnlyList<Guid>? ConfirmedOperationIds = null,
    DateTimeOffset? ConfirmedAtUtc = null);

public sealed record ConfirmedOperationsBackfillResult(
    IReadOnlyList<Guid> ConfirmedOperationIds,
    Guid? LastConfirmationId = null,
    DateTimeOffset? LastConfirmedAtUtc = null);

public sealed record TechnicalConfirmationSummary(
    Guid ConfirmationId,
    string InstrumentId,
    string OperatorName,
    string Reason,
    long ExpectedRuntimeVersion,
    long ResultingRuntimeVersion,
    DateTimeOffset ConfirmedAtUtc,
    IReadOnlyList<Guid>? ConfirmedOperationIds = null);

public interface IInstrumentRuntimeService
{
    Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(
        bool openGateImmediately = false,
        CancellationToken cancellationToken = default);

    Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);

    Task<InstrumentOperationRecord?> GetOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);

    Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);

    Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        long? hostGeneration = null,
        long? connectionGeneration = null,
        CancellationToken cancellationToken = default);

    Task<InstrumentRuntimeSnapshot?> TryUpdateRecoveryGateAsync(
        InstrumentRuntimeSnapshot expected,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        long hostGeneration,
        long connectionGeneration,
        CancellationToken cancellationToken = default) => Task.FromResult<InstrumentRuntimeSnapshot?>(null);

    Task<ArmOperationResult> TryArmOperationAsync(
        ArmOperationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Controlled entry point allowing an already-open short transaction that has locked
    /// acquisition_requests/acquisitions to lock instrument_runtime -> instrument_operations
    /// in the fixed S1 row lock order (ADR-0005 / FT-07).
    /// </summary>
    Task<ArmOperationResult> TryArmOperationInTransactionAsync(
        DbConnection connection,
        DbTransaction transaction,
        ArmOperationRequest request,
        CancellationToken cancellationToken = default);

    Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(
        AdvanceOperationStateRequest request,
        CancellationToken cancellationToken = default);

    Task<TechnicalConfirmationResult> TryApplyTechnicalConfirmationAsync(
        TechnicalConfirmationRequest request,
        CancellationToken cancellationToken = default);

    Task<bool> ReleaseActiveOperationSlotAsync(
        string instrumentId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task MarkOperationRequiresRecoveryConfirmationAsync(
        Guid operationId,
        string? detail = null,
        CancellationToken cancellationToken = default);

    Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default);
}
