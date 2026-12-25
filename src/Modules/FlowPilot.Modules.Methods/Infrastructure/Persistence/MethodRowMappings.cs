using FlowPilot.Modules.Methods.Application;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Infrastructure.Persistence;

internal static class MethodRowMappings
{
    public const string MethodColumns = """
        method_id AS MethodId,
        method_code AS MethodCode,
        name AS Name,
        description AS Description,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        draft_version AS DraftVersion,
        library_version AS LibraryVersion,
        lifecycle_status AS LifecycleStatus,
        method_version AS MethodVersion,
        draft_configuration::text AS DraftConfigurationJson,
        has_draft AS HasDraft,
        latest_published_revision_id AS LatestPublishedRevisionId,
        latest_published_revision_number AS LatestPublishedRevisionNumber,
        latest_published_draft_version AS LatestPublishedDraftVersion,
        latest_published_at_utc AS LatestPublishedAtUtc,
        created_at_utc AS CreatedAtUtc,
        updated_at_utc AS UpdatedAtUtc,
        folder_id AS FolderId,
        updated_by AS UpdatedBy,
        copied_from_method_id AS CopiedFromMethodId,
        copied_from_draft_version AS CopiedFromDraftVersion,
        copy_operation AS CopyOperation,
        archived_at_utc AS ArchivedAtUtc
        """;

    public const string RevisionSummaryColumns = """
        revision_id AS RevisionId,
        method_id AS MethodId,
        method_id::text AS MethodCode,
        method_name AS MethodName,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        revision_number AS RevisionNumber,
        draft_version AS DraftVersion,
        (configuration || jsonb_build_object('instrumentModel', instrument_model))::text AS ConfigurationJson,
        base_revision_id AS BaseRevisionId,
        parameters::text AS ParametersJson,
        effective_lamp_switch_wavelength_nm AS EffectiveLampSwitchWavelengthNm,
        expected_point_count AS ExpectedPointCount,
        publication::text AS PublicationJson,
        published_at_utc AS PublishedAtUtc,
        EXISTS (
            SELECT 1 FROM method_heads m
            WHERE m.method_id = method_revisions.method_id AND m.archived_at_utc IS NOT NULL
        ) AS IsArchived
        """;

    public const string RevisionFullColumns = """
        revision_id AS RevisionId,
        method_id AS MethodId,
        method_id::text AS MethodCode,
        method_name AS MethodName,
        method_description AS MethodDescription,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        revision_number AS RevisionNumber,
        draft_version AS DraftVersion,
        (configuration || jsonb_build_object('instrumentModel', instrument_model))::text AS ConfigurationJson,
        base_revision_id AS BaseRevisionId,
        parameters::text AS ParametersJson,
        effective_lamp_switch_wavelength_nm AS EffectiveLampSwitchWavelengthNm,
        expected_point_count AS ExpectedPointCount,
        publication::text AS PublicationJson,
        semantic_digest AS SemanticDigest,
        published_at_utc AS PublishedAtUtc
        """;

    public const string FolderColumns =
        "folder_id AS FolderId, parent_folder_id AS ParentFolderId, name AS Name, library_version AS LibraryVersion";

    public const string FolderSubtree = """
        WITH RECURSIVE descendants(folder_id) AS (
            SELECT folder_id FROM method_folders WHERE folder_id = @FolderId
            UNION
            SELECT f.folder_id FROM method_folders f JOIN descendants d ON f.parent_folder_id = d.folder_id
        )
        """;

    public const string LifecycleEventColumns = """
        event_id AS EventId,
        method_id AS MethodId,
        action AS Action,
        from_status AS FromStatus,
        to_status AS ToStatus,
        from_version AS FromVersion,
        to_version AS ToVersion,
        draft_version AS DraftVersion,
        revision_id AS RevisionId,
        actor_name AS ActorName,
        auth_mode AS AuthMode,
        reason AS Reason,
        request_id AS RequestId,
        created_at_utc AS CreatedAtUtc
        """;

    public static DateTimeOffset ToUtcOffset(DateTime dt) =>
        new(DateTime.SpecifyKind(dt, DateTimeKind.Utc));

    public static MethodHeadState ToHeadState(MethodRow row) =>
        new(
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            Name: row.Name,
            Description: row.Description,
            AcquisitionType: row.AcquisitionType,
            MethodType: row.MethodType,
            DraftVersion: row.DraftVersion,
            LibraryVersion: row.LibraryVersion,
            LifecycleStatus: row.LifecycleStatus,
            MethodVersion: row.MethodVersion,
            HasDraft: row.HasDraft,
            Configuration: MethodCommandDigest.Deserialize<MethodConfiguration>(row.DraftConfigurationJson),
            DraftConfigurationJson: row.DraftConfigurationJson,
            LatestPublishedRevisionId: row.LatestPublishedRevisionId,
            LatestPublishedRevisionNumber: row.LatestPublishedRevisionNumber,
            LatestPublishedDraftVersion: row.LatestPublishedDraftVersion,
            LatestPublishedAtUtc: row.LatestPublishedAtUtc is { } dt ? ToUtcOffset(dt) : null,
            CreatedAtUtc: ToUtcOffset(row.CreatedAtUtc),
            UpdatedAtUtc: ToUtcOffset(row.UpdatedAtUtc),
            FolderId: row.FolderId,
            UpdatedBy: row.UpdatedBy,
            Origin: row.CopyOperation is { } operation &&
                    row.CopiedFromMethodId is { } sourceId &&
                    row.CopiedFromDraftVersion is { } sourceVersion
                ? new MethodDraftOrigin(operation, sourceId, sourceVersion)
                : null,
            ArchivedAtUtc: row.ArchivedAtUtc is { } archived ? ToUtcOffset(archived) : null);

    public static WavelengthScanMethodSummary ToSummary(MethodRow row) =>
        new(
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            Name: row.Name,
            Description: row.Description,
            AcquisitionType: row.AcquisitionType,
            DraftVersion: row.DraftVersion,
            LatestPublishedRevisionNumber: row.LatestPublishedRevisionNumber,
            LatestPublishedRevisionId: row.LatestPublishedRevisionId,
            LatestPublishedAtUtc: row.LatestPublishedAtUtc is { } dt ? ToUtcOffset(dt) : null,
            HasUnpublishedChanges: row.HasDraft,
            UpdatedAtUtc: ToUtcOffset(row.UpdatedAtUtc),
            MethodType: row.MethodType,
            FolderId: row.FolderId,
            UpdatedBy: row.UpdatedBy,
            LibraryVersion: row.LibraryVersion,
            LifecycleStatus: row.LifecycleStatus,
            MethodVersion: row.MethodVersion);

    public static WavelengthScanMethodRevisionSummary ToRevisionSummary(RevisionSummaryRow row)
    {
        var parameters = row.ParametersJson is null ? null : MethodCommandDigest.Deserialize<MpWavelengthScanParameters>(row.ParametersJson);
        var publication = row.PublicationJson is { } json ? MethodCommandDigest.Deserialize<ScanRevisionPublication>(json) : null;
        return new(
            RevisionId: row.RevisionId,
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            MethodName: row.MethodName,
            AcquisitionType: row.AcquisitionType,
            RevisionNumber: row.RevisionNumber,
            DraftVersion: row.DraftVersion,
            Parameters: parameters,
            EffectiveLampSwitchWavelengthNm: row.EffectiveLampSwitchWavelengthNm,
            ExpectedPointCount: row.ExpectedPointCount,
            ScanSpeedNmPerMin: publication?.ScanSpeedNmPerMin,
            ResultUnit: publication?.ResultUnit,
            PublishedAtUtc: ToUtcOffset(row.PublishedAtUtc),
            MethodType: row.MethodType,
            IsArchived: row.IsArchived,
            BaseRevisionId: row.BaseRevisionId);
    }

    public static WavelengthScanMethodRevision ToRevision(RevisionRow row)
    {
        var parameters = row.ParametersJson is null ? null : MethodCommandDigest.Deserialize<MpWavelengthScanParameters>(row.ParametersJson);
        var publication = row.PublicationJson is { } json ? MethodCommandDigest.Deserialize<ScanRevisionPublication>(json) : null;
        return new(
            RevisionId: row.RevisionId,
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            MethodName: row.MethodName,
            MethodDescription: row.MethodDescription,
            AcquisitionType: row.AcquisitionType,
            RevisionNumber: row.RevisionNumber,
            DraftVersion: row.DraftVersion,
            Parameters: parameters,
            EffectiveLampSwitchWavelengthNm: row.EffectiveLampSwitchWavelengthNm,
            ExpectedPointCount: row.ExpectedPointCount,
            ScanSpeedNmPerMin: publication?.ScanSpeedNmPerMin,
            ResultUnit: publication?.ResultUnit,
            SemanticDigest: row.SemanticDigest,
            PublishedAtUtc: ToUtcOffset(row.PublishedAtUtc),
            MethodType: row.MethodType,
            Publication: publication,
            Configuration: MethodCommandDigest.Deserialize<MethodConfiguration>(row.ConfigurationJson),
            BaseRevisionId: row.BaseRevisionId);
    }

    public static MethodLifecycleEvent ToLifecycleEvent(LifecycleEventRow row) =>
        new(
            EventId: row.EventId,
            MethodId: row.MethodId,
            Action: row.Action,
            FromStatus: row.FromStatus,
            ToStatus: row.ToStatus,
            FromVersion: row.FromVersion,
            ToVersion: row.ToVersion,
            DraftVersion: row.DraftVersion,
            RevisionId: row.RevisionId,
            ActorName: row.ActorName,
            AuthMode: row.AuthMode,
            Reason: row.Reason,
            RequestId: row.RequestId,
            CreatedAtUtc: ToUtcOffset(row.CreatedAtUtc));

    internal sealed class MethodRow
    {
        public string LifecycleStatus { get; init; } = "draft";
        public int MethodVersion { get; init; } = 1;
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string Name { get; init; } = "";
        public string? Description { get; init; }
        public string? AcquisitionType { get; init; }
        public string MethodType { get; init; } = "";
        public long DraftVersion { get; init; }
        public long LibraryVersion { get; init; }
        public bool HasDraft { get; set; }
        public string DraftConfigurationJson { get; set; } = "";
        public Guid? LatestPublishedRevisionId { get; init; }
        public int? LatestPublishedRevisionNumber { get; init; }
        public long? LatestPublishedDraftVersion { get; init; }
        public DateTime? LatestPublishedAtUtc { get; init; }
        public DateTime? ArchivedAtUtc { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public DateTime UpdatedAtUtc { get; init; }
        public Guid? FolderId { get; init; }
        public string? UpdatedBy { get; init; }
        public Guid? CopiedFromMethodId { get; init; }
        public long? CopiedFromDraftVersion { get; init; }
        public string? CopyOperation { get; init; }
        public bool IsFavorite { get; init; }
        public string? InstrumentModel { get; init; }
    }

    internal sealed class RevisionSummaryRow
    {
        public Guid RevisionId { get; init; }
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string MethodName { get; init; } = "";
        public string? AcquisitionType { get; init; }
        public string MethodType { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public string? ParametersJson { get; init; }
        public string ConfigurationJson { get; init; } = "";
        public Guid? BaseRevisionId { get; init; }
        public int? EffectiveLampSwitchWavelengthNm { get; init; }
        public string? PublicationJson { get; init; }
        public int? ExpectedPointCount { get; init; }
        public DateTime PublishedAtUtc { get; init; }
        public bool IsArchived { get; init; }
    }

    internal sealed class RevisionRow
    {
        public Guid RevisionId { get; init; }
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string MethodName { get; init; } = "";
        public string? MethodDescription { get; init; }
        public string? AcquisitionType { get; init; }
        public string MethodType { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public string? ParametersJson { get; init; }
        public string ConfigurationJson { get; init; } = "";
        public Guid? BaseRevisionId { get; init; }
        public int? EffectiveLampSwitchWavelengthNm { get; init; }
        public string? PublicationJson { get; init; }
        public int? ExpectedPointCount { get; init; }
        public string SemanticDigest { get; init; } = "";
        public DateTime PublishedAtUtc { get; init; }
    }

    internal sealed class LifecycleEventRow
    {
        public Guid EventId { get; init; }
        public Guid MethodId { get; init; }
        public string Action { get; init; } = "";
        public string FromStatus { get; init; } = "";
        public string ToStatus { get; init; } = "";
        public int FromVersion { get; init; }
        public int ToVersion { get; init; }
        public long DraftVersion { get; init; }
        public Guid? RevisionId { get; init; }
        public string ActorName { get; init; } = "";
        public string AuthMode { get; init; } = "";
        public string Reason { get; init; } = "";
        public Guid? RequestId { get; init; }
        public byte[]? RequestDigest { get; init; }
        public DateTime CreatedAtUtc { get; init; }
    }

    internal sealed record MethodArchiveRow(
        string Name,
        long DraftVersion,
        long LibraryVersion,
        Guid? FolderId,
        Guid? LatestPublishedRevisionId,
        DateTime? ArchivedAtUtc,
        bool IsReadOnly);

    internal sealed record CreationReceiptRow(string ResponseJson, string RequestJson, byte[]? Digest);

    internal sealed record PublishReceiptRow(
        Guid MethodId,
        long DraftVersion,
        Guid RevisionId,
        long? ExpectedLibraryVersion,
        byte[]? Digest);
}
