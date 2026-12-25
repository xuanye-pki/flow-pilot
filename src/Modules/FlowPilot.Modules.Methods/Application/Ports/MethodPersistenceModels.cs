using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Ports;

internal sealed record MethodHeadState(
    Guid MethodId,
    string MethodCode,
    string Name,
    string? Description,
    string? AcquisitionType,
    string MethodType,
    long DraftVersion,
    long LibraryVersion,
    string LifecycleStatus,
    int MethodVersion,
    bool HasDraft,
    MethodConfiguration Configuration,
    string DraftConfigurationJson,
    Guid? LatestPublishedRevisionId,
    int? LatestPublishedRevisionNumber,
    long? LatestPublishedDraftVersion,
    DateTimeOffset? LatestPublishedAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    Guid? FolderId,
    string? UpdatedBy,
    MethodDraftOrigin? Origin,
    DateTimeOffset? ArchivedAtUtc)
{
    public WavelengthScanMethodSummary ToSummary() =>
        new(
            MethodId: MethodId,
            MethodCode: MethodCode,
            Name: Name,
            Description: Description,
            AcquisitionType: AcquisitionType,
            DraftVersion: DraftVersion,
            LatestPublishedRevisionNumber: LatestPublishedRevisionNumber,
            LatestPublishedRevisionId: LatestPublishedRevisionId,
            LatestPublishedAtUtc: LatestPublishedAtUtc,
            HasUnpublishedChanges: HasDraft,
            UpdatedAtUtc: UpdatedAtUtc,
            MethodType: MethodType,
            FolderId: FolderId,
            UpdatedBy: UpdatedBy,
            LibraryVersion: LibraryVersion,
            LifecycleStatus: LifecycleStatus,
            MethodVersion: MethodVersion);

    public WavelengthScanMethodDetail ToDetail(
        IReadOnlyList<WavelengthScanMethodRevisionSummary> revisions,
        bool projectDecimalText = true)
    {
        var detail = new WavelengthScanMethodDetail(
            MethodId: MethodId,
            MethodCode: MethodCode,
            Name: Name,
            Description: Description,
            AcquisitionType: AcquisitionType,
            DraftVersion: DraftVersion,
            Configuration: Configuration,
            EffectiveLampSwitchWavelengthNm: MethodWireAndValidationRules.ResolveEffectiveLampSwitchWavelengthNm(Configuration),
            HasUnpublishedChanges: HasDraft,
            LatestPublishedRevision: revisions.FirstOrDefault(),
            Revisions: revisions,
            CreatedAtUtc: CreatedAtUtc,
            UpdatedAtUtc: UpdatedAtUtc,
            MethodType: MethodType,
            FolderId: FolderId,
            UpdatedBy: UpdatedBy,
            ProcessingRevision: HasDraft ? MethodProcessingRules.Revision(Configuration.Processing) : LatestPublishedRevisionId?.ToString(),
            Origin: Origin,
            ArchivedAtUtc: ArchivedAtUtc,
            LibraryVersion: LibraryVersion,
            LifecycleStatus: LifecycleStatus,
            MethodVersion: MethodVersion);
        return projectDecimalText ? MethodWireAndValidationRules.ProjectDecimalWire(detail) : detail;
    }

    public MethodOriginHeadSnapshot ToOriginSnapshot() =>
        new(
            DraftVersion: DraftVersion,
            IsArchived: ArchivedAtUtc is not null,
            IsPublished: LatestPublishedRevisionId is not null,
            DraftConfigurationJson: DraftConfigurationJson);
}

internal sealed record MethodArchiveSource(
    Guid MethodId,
    string Name,
    MethodArchiveVersion Version,
    Guid[] PublishedMethodRevisionIds);

internal sealed record MethodCreateReceiptRecord(string ResponseJson, string RequestJson, byte[]? Digest);

internal sealed record MethodPublishReceiptRecord(
    Guid MethodId,
    long DraftVersion,
    Guid RevisionId,
    long? ExpectedLibraryVersion,
    byte[]? Digest);

internal sealed record MethodLifecycleEventRecord(MethodLifecycleEvent Event, byte[]? RequestDigest);

internal sealed record MethodFolderWriteOutcome(MethodFolderSummary? Folder = null, bool NameConflict = false);

internal sealed record InsertMethodRecord(
    Guid MethodId,
    string InstrumentModel,
    string? AcquisitionType,
    string MethodType,
    string Name,
    string? Description,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? FolderId,
    string? UpdatedBy,
    Guid? CopiedFromMethodId,
    long? CopiedFromDraftVersion,
    string? CopyOperation);

internal sealed record UpsertMethodDraftRecord(
    Guid MethodId,
    long DraftVersion,
    DateTimeOffset UpdatedAtUtc,
    string? UpdatedBy,
    string ConfigurationJson);

internal sealed record UpdateMethodDraftHeadRecord(
    Guid MethodId,
    long ExpectedDraftVersion,
    long? ExpectedLibraryVersion,
    string Name,
    string? Description,
    string MethodType,
    string? AcquisitionType,
    string InstrumentModel,
    string? UpdatedBy);

internal sealed record PublishMethodRevisionRecord(
    Guid RevisionId,
    Guid MethodId,
    string InstrumentModel,
    string? UpdatedBy,
    string MethodName,
    string? MethodDescription,
    string? AcquisitionType,
    string MethodType,
    long DraftVersion,
    long ExpectedDraftVersion,
    string? ParametersJson,
    int? EffectiveSwitchNm,
    int? ExpectedPointCount,
    string SemanticDigest,
    string? PublicationJson);

internal sealed record AppendLifecycleEventRecord(
    Guid EventId,
    Guid MethodId,
    string Action,
    string FromStatus,
    string ToStatus,
    int FromVersion,
    int ToVersion,
    long DraftVersion,
    Guid? RevisionId,
    string ActorName,
    string? ActorIssuer,
    string? ActorSubject,
    string AuthMode,
    string Reason,
    Guid? RequestId,
    byte[]? RequestDigest);
