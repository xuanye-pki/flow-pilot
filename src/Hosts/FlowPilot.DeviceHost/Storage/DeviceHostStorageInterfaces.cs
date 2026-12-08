namespace FlowPilot.DeviceHost.Storage;

public sealed record LocalCliInterventionRecord(
    long InterventionId,
    string StopOperationId,
    string TargetOperationId,
    string Action,
    string Reason,
    string LocalUser,
    int CallerPid,
    string MachineName,
    DateTimeOffset RecordedUtc);

public sealed record ConfirmedRecoveryOperationRecord(
    string OperationId,
    string ConfirmationId,
    DateTimeOffset ConfirmedUtc);

/// <summary>
/// Seam B contract for DeviceHost pre-invoke Command Journal persistence and recovery metadata.
/// Production uses <see cref="DeviceHostStore"/> directly (or wrapped in <see cref="NoOpCommandJournalDecorator"/>);
/// tests may inject a narrow decorator to simulate journal write failures without test-mode flags.
/// </summary>
public interface ICommandJournal
{
    string DatabasePath { get; }
    long HostGeneration { get; }
    long ConnectionGeneration { get; }
    string HostSessionId { get; }
    string ConnectionSessionId { get; }
    bool HasUnreconciledState { get; }
    bool RequiresRecoveryConfirmationFlag => HasUnreconciledState;
    IReadOnlyList<string> RecoveredUnknownOperationIds { get; }
    IReadOnlyList<string> PendingSpoolOperationIds { get; }

    Task<(long ConnectionGeneration, string ConnectionSessionId)> IncrementConnectionGenerationAsync(
        CancellationToken cancellationToken = default);

    Task<PreInvokeJournalResult> TryJournalPreInvokeAsync(
        string operationId,
        string deviceCommandId,
        string actionType,
        string actionVersion,
        string semanticDigest,
        long? expectedHostGeneration = null,
        CancellationToken cancellationToken = default);

    Task<PreInvokeJournalResult> TryJournalStopAsync(
        string stopOperationId,
        string targetOperationId,
        string reason,
        string? technicalOriginSummary = null,
        CancellationToken cancellationToken = default);

    Task TransitionOperationStateAsync(
        string operationId,
        JournalExecutionState newState,
        uint? observedPoints = null,
        bool? evidenceGap = null,
        string? detail = null,
        CancellationToken cancellationToken = default,
        bool? requiresRecoveryConfirmation = null);

    Task TransitionOperationStateWithEvidenceAsync(
        string operationId,
        JournalExecutionState newState,
        string? opticalEvidenceJson,
        uint? observedPoints = null,
        bool? evidenceGap = null,
        string? detail = null,
        CancellationToken cancellationToken = default,
        bool? requiresRecoveryConfirmation = null) =>
        TransitionOperationStateAsync(
            operationId, newState, observedPoints, evidenceGap, detail, cancellationToken, requiresRecoveryConfirmation);

    Task UpdateOperationOpticalEvidenceAsync(
        string operationId,
        string opticalEvidenceJson,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task<CommandJournalRecord?> GetOperationAsync(
        string operationId,
        CancellationToken cancellationToken = default);

    Task<CommandJournalRecord?> GetCommandAsync(
        string deviceCommandId,
        CancellationToken cancellationToken = default);

    Task<bool> HasPendingInFlightCommandsAsync(
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<IReadOnlyList<SemanticConflictRecord>> GetSemanticConflictsAsync(
        string deviceCommandId,
        CancellationToken cancellationToken = default);

    Task RecordLocalCliInterventionAsync(
        LocalCliInterventionRecord intervention,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalCliInterventionRecord>> GetLocalCliInterventionsAsync(
        string? targetOperationId = null,
        CancellationToken cancellationToken = default);

    Task MarkRequiresRecoveryConfirmationAsync(
        string reason,
        CancellationToken cancellationToken = default);

    Task ClearRecoveryConfirmationAsync(
        CancellationToken cancellationToken = default);

    Task RecordConfirmedRecoveryOperationsAsync(
        IReadOnlyList<string> operationIds,
        string confirmationId,
        DateTimeOffset confirmedUtc,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ConfirmedRecoveryOperationRecord>> GetConfirmedRecoveryOperationsAsync(
        CancellationToken cancellationToken = default);

    Task<int> PurgeSettledHistoryAsync(
        DateTimeOffset olderThanUtc,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Seam B contract for DeviceHost local chunked Spool persistence and Durable ACK pruning.
/// Production uses <see cref="DeviceHostStore"/> directly (or wrapped in <see cref="NoOpSpoolStoreDecorator"/>);
/// tests may inject a narrow decorator to simulate in-flight spool write failures without test-mode flags.
/// </summary>
public interface ISpoolStore
{
    string DatabasePath { get; }

    Task AppendSpoolChunkAsync(
        string operationId,
        string streamId,
        uint chunkIndex,
        uint startPointIndex,
        uint pointCount,
        byte[] payload,
        string chunkDigest,
        bool isFinalChunk,
        CancellationToken cancellationToken = default);

    Task<SpoolChunkBatch> FetchSpoolChunksAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        int maxChunks,
        int maxBytes,
        CancellationToken cancellationToken = default);

    Task<uint> AckSpoolRangeAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        uint toChunkIndexInclusive,
        CancellationToken cancellationToken = default);

    Task<uint> CountTotalUnackedSpoolChunksAsync(CancellationToken cancellationToken = default);

    Task<uint> CountUnackedSpoolChunksForOperationAsync(
        string operationId,
        CancellationToken cancellationToken = default);

    Task<long> GetTotalUnackedSpoolBytesAsync(CancellationToken cancellationToken = default);

    long GetDatabaseAndWalBytes();

    Task<WalCheckpointResult> CheckpointTruncateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Production-default NoOp pass-through decorator for <see cref="ICommandJournal"/> (Seam B).
/// </summary>
public sealed class NoOpCommandJournalDecorator(ICommandJournal inner) : ICommandJournal
{
    private readonly ICommandJournal _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public string DatabasePath => _inner.DatabasePath;
    public long HostGeneration => _inner.HostGeneration;
    public long ConnectionGeneration => _inner.ConnectionGeneration;
    public string HostSessionId => _inner.HostSessionId;
    public string ConnectionSessionId => _inner.ConnectionSessionId;
    public bool HasUnreconciledState => _inner.HasUnreconciledState;
    public bool RequiresRecoveryConfirmationFlag => _inner.RequiresRecoveryConfirmationFlag;
    public IReadOnlyList<string> RecoveredUnknownOperationIds => _inner.RecoveredUnknownOperationIds;
    public IReadOnlyList<string> PendingSpoolOperationIds => _inner.PendingSpoolOperationIds;

    public Task<(long ConnectionGeneration, string ConnectionSessionId)> IncrementConnectionGenerationAsync(CancellationToken cancellationToken = default)
        => _inner.IncrementConnectionGenerationAsync(cancellationToken);

    public Task<PreInvokeJournalResult> TryJournalPreInvokeAsync(
        string operationId,
        string deviceCommandId,
        string actionType,
        string actionVersion,
        string semanticDigest,
        long? expectedHostGeneration = null,
        CancellationToken cancellationToken = default)
        => _inner.TryJournalPreInvokeAsync(operationId, deviceCommandId, actionType, actionVersion, semanticDigest, expectedHostGeneration, cancellationToken);

    public Task<PreInvokeJournalResult> TryJournalStopAsync(
        string stopOperationId,
        string targetOperationId,
        string reason,
        string? technicalOriginSummary = null,
        CancellationToken cancellationToken = default)
        => _inner.TryJournalStopAsync(stopOperationId, targetOperationId, reason, technicalOriginSummary, cancellationToken);

    public Task TransitionOperationStateAsync(
        string operationId,
        JournalExecutionState newState,
        uint? observedPoints = null,
        bool? evidenceGap = null,
        string? detail = null,
        CancellationToken cancellationToken = default,
        bool? requiresRecoveryConfirmation = null)
        => _inner.TransitionOperationStateAsync(operationId, newState, observedPoints, evidenceGap, detail, cancellationToken, requiresRecoveryConfirmation);

    public Task TransitionOperationStateWithEvidenceAsync(
        string operationId,
        JournalExecutionState newState,
        string? opticalEvidenceJson,
        uint? observedPoints = null,
        bool? evidenceGap = null,
        string? detail = null,
        CancellationToken cancellationToken = default,
        bool? requiresRecoveryConfirmation = null)
        => _inner.TransitionOperationStateWithEvidenceAsync(operationId, newState, opticalEvidenceJson, observedPoints, evidenceGap, detail, cancellationToken, requiresRecoveryConfirmation);

    public Task UpdateOperationOpticalEvidenceAsync(
        string operationId,
        string opticalEvidenceJson,
        CancellationToken cancellationToken = default)
        => _inner.UpdateOperationOpticalEvidenceAsync(operationId, opticalEvidenceJson, cancellationToken);

    public Task<CommandJournalRecord?> GetOperationAsync(string operationId, CancellationToken cancellationToken = default)
        => _inner.GetOperationAsync(operationId, cancellationToken);

    public Task<CommandJournalRecord?> GetCommandAsync(string deviceCommandId, CancellationToken cancellationToken = default)
        => _inner.GetCommandAsync(deviceCommandId, cancellationToken);

    public Task<bool> HasPendingInFlightCommandsAsync(CancellationToken cancellationToken = default)
        => _inner.HasPendingInFlightCommandsAsync(cancellationToken);

    public Task<IReadOnlyList<SemanticConflictRecord>> GetSemanticConflictsAsync(string deviceCommandId, CancellationToken cancellationToken = default)
        => _inner.GetSemanticConflictsAsync(deviceCommandId, cancellationToken);

    public Task RecordLocalCliInterventionAsync(LocalCliInterventionRecord intervention, CancellationToken cancellationToken = default)
        => _inner.RecordLocalCliInterventionAsync(intervention, cancellationToken);

    public Task<IReadOnlyList<LocalCliInterventionRecord>> GetLocalCliInterventionsAsync(string? targetOperationId = null, CancellationToken cancellationToken = default)
        => _inner.GetLocalCliInterventionsAsync(targetOperationId, cancellationToken);

    public Task MarkRequiresRecoveryConfirmationAsync(string reason, CancellationToken cancellationToken = default)
        => _inner.MarkRequiresRecoveryConfirmationAsync(reason, cancellationToken);

    public Task ClearRecoveryConfirmationAsync(CancellationToken cancellationToken = default)
        => _inner.ClearRecoveryConfirmationAsync(cancellationToken);

    public Task RecordConfirmedRecoveryOperationsAsync(
        IReadOnlyList<string> operationIds,
        string confirmationId,
        DateTimeOffset confirmedUtc,
        CancellationToken cancellationToken = default)
        => _inner.RecordConfirmedRecoveryOperationsAsync(operationIds, confirmationId, confirmedUtc, cancellationToken);

    public Task<IReadOnlyList<ConfirmedRecoveryOperationRecord>> GetConfirmedRecoveryOperationsAsync(
        CancellationToken cancellationToken = default)
        => _inner.GetConfirmedRecoveryOperationsAsync(cancellationToken);

    public Task<int> PurgeSettledHistoryAsync(DateTimeOffset olderThanUtc, CancellationToken cancellationToken = default)
        => _inner.PurgeSettledHistoryAsync(olderThanUtc, cancellationToken);
}

/// <summary>
/// Production-default NoOp pass-through decorator for <see cref="ISpoolStore"/> (Seam B).
/// </summary>
public sealed class NoOpSpoolStoreDecorator(ISpoolStore inner) : ISpoolStore
{
    private readonly ISpoolStore _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public string DatabasePath => _inner.DatabasePath;

    public Task AppendSpoolChunkAsync(
        string operationId,
        string streamId,
        uint chunkIndex,
        uint startPointIndex,
        uint pointCount,
        byte[] payload,
        string chunkDigest,
        bool isFinalChunk,
        CancellationToken cancellationToken = default)
        => _inner.AppendSpoolChunkAsync(operationId, streamId, chunkIndex, startPointIndex, pointCount, payload, chunkDigest, isFinalChunk, cancellationToken);

    public Task<SpoolChunkBatch> FetchSpoolChunksAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        int maxChunks,
        int maxBytes,
        CancellationToken cancellationToken = default)
        => _inner.FetchSpoolChunksAsync(operationId, streamId, fromChunkIndex, maxChunks, maxBytes, cancellationToken);

    public Task<uint> AckSpoolRangeAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        uint toChunkIndexInclusive,
        CancellationToken cancellationToken = default)
        => _inner.AckSpoolRangeAsync(operationId, streamId, fromChunkIndex, toChunkIndexInclusive, cancellationToken);

    public Task<uint> CountTotalUnackedSpoolChunksAsync(CancellationToken cancellationToken = default)
        => _inner.CountTotalUnackedSpoolChunksAsync(cancellationToken);

    public Task<uint> CountUnackedSpoolChunksForOperationAsync(string operationId, CancellationToken cancellationToken = default)
        => _inner.CountUnackedSpoolChunksForOperationAsync(operationId, cancellationToken);

    public Task<long> GetTotalUnackedSpoolBytesAsync(CancellationToken cancellationToken = default)
        => _inner.GetTotalUnackedSpoolBytesAsync(cancellationToken);

    public long GetDatabaseAndWalBytes() => _inner.GetDatabaseAndWalBytes();

    public Task<WalCheckpointResult> CheckpointTruncateAsync(CancellationToken cancellationToken = default)
        => _inner.CheckpointTruncateAsync(cancellationToken);
}
