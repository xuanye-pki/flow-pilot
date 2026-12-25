using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Ports;

internal interface IMethodRepository
{
    Task<DateTime> GetCurrentUtcTimestampAsync(CancellationToken ct = default);
    Task<MethodHeadState?> GetHeadAsync(Guid methodId, CancellationToken ct = default);
    Task<MethodHeadState?> LockForUpdateAndGetHeadAsync(Guid methodId, CancellationToken ct = default);
    Task<MethodHeadState?> LockForNoKeyUpdateAndGetHeadAsync(Guid methodId, CancellationToken ct = default);
    Task<MethodHeadState?> LockForShareAndGetHeadAsync(Guid methodId, CancellationToken ct = default);
    Task<bool> LockActiveForShareAsync(Guid methodId, CancellationToken ct = default);
    Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListRevisionSummariesAsync(Guid methodId, CancellationToken ct = default);
    Task<WavelengthScanMethodRevision> GetRevisionRequiredAsync(Guid revisionId, CancellationToken ct = default);

    Task<bool> TryInsertMethodAsync(InsertMethodRecord record, CancellationToken ct = default);
    Task UpsertDraftAsync(UpsertMethodDraftRecord record, CancellationToken ct = default);
    Task<MethodHeadState?> UpdateDraftHeadAsync(UpdateMethodDraftHeadRecord record, CancellationToken ct = default);
    Task<WavelengthScanMethodRevision> PublishRevisionAsync(PublishMethodRevisionRecord record, CancellationToken ct = default);
    Task<DateTimeOffset?> TryArchiveAsync(Guid methodId, MethodArchiveVersion expected, string actor, CancellationToken ct = default);
    Task<bool> TryRestoreAsync(Guid methodId, long expectedLibraryVersion, string name, Guid? folderId, string actor, CancellationToken ct = default);
    Task<bool> TryDeleteUnpublishedAsync(Guid methodId, long expectedLibraryVersion, CancellationToken ct = default);
    Task<MethodHeadState> UpdateFolderAsync(Guid methodId, Guid? folderId, string? updatedBy, CancellationToken ct = default);
    Task<bool> TryMoveWithVersionAsync(Guid methodId, long expectedLibraryVersion, Guid? folderId, string? actor, CancellationToken ct = default);
    Task<bool> TryReplaceDraftAsync(Guid methodId, long expectedLibraryVersion, long? expectedDraftVersion, Guid? revisionId, string? actor, CancellationToken ct = default);
    Task SetFavoriteAsync(Guid methodId, MethodVerifiedPrincipal owner, bool isFavorite, CancellationToken ct = default);
    Task<MethodHeadState> UpdateLifecycleStateAsync(Guid methodId, string toStatus, int toVersion, string actorName, CancellationToken ct = default);
    Task<MethodLifecycleEvent> AppendLifecycleEventAsync(AppendLifecycleEventRecord record, CancellationToken ct = default);
}
