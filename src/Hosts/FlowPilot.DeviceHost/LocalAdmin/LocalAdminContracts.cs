namespace FlowPilot.DeviceHost.LocalAdmin;

/// <summary>
/// Best-effort technical origin metadata captured by the local UDS CLI.
/// Explicitly NOT product Audit Trail or e-signature (EXT-01 is out of scope for S1).
/// </summary>
public sealed record LocalAdminTechnicalOrigin(
    string LocalUser,
    int CallerPid,
    string MachineName,
    string CliCommand,
    DateTimeOffset TimestampUtc)
{
    public string ToSummaryString() =>
        $"LocalCliTechnicalOrigin(user={LocalUser},pid={CallerPid},host={MachineName},utc={TimestampUtc:O})";
}

public sealed record LocalAdminRequest(
    string Action,
    string? OperationId = null,
    string? StopOperationId = null,
    string? TargetOperationId = null,
    string? TargetHostSessionId = null,
    string? Reason = null,
    LocalAdminTechnicalOrigin? TechnicalOrigin = null);

public sealed record LocalAdminBlockingReason(
    string Code,
    string Summary,
    string NextStep);

public sealed record LocalAdminSessionInfo(
    string HostSessionId,
    long HostGeneration,
    string ConnectionSessionId,
    long ConnectionGeneration,
    bool InstrumentConnected,
    string InstrumentLinkState,
    string InstrumentState,
    bool CanAcceptNewOrdinaryWork,
    bool CanExecuteNewScan,
    bool HasUnreconciledState,
    string? ActiveOperationId,
    uint PendingSpoolChunks,
    IReadOnlyList<LocalAdminBlockingReason> BlockingReasons);

public sealed record LocalAdminOperationInfo(
    string OperationId,
    bool Found,
    string? DeviceCommandId,
    long HostGeneration,
    long ConnectionGeneration,
    string ExecutionState,
    uint ObservedPoints,
    uint UnackedChunkCount,
    bool EvidenceGap,
    string? Detail);

public sealed record LocalAdminStopInfo(
    string StopOperationId,
    string TargetOperationId,
    string Status,
    bool EvidenceGap,
    uint ObservedPoints,
    bool RecoveryGateTriggered,
    string? Detail);

public sealed record LocalAdminResponse(
    bool Succeeded,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    LocalAdminSessionInfo? Session = null,
    LocalAdminOperationInfo? Operation = null,
    LocalAdminStopInfo? StopResult = null);
