using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.Modules.ScientificData.Contracts.Storage;

public enum CommitOperationState
{
    Staging = 0,
    Sealing = 1,
    Committed = 2,
    ClosedFailed = 3,
}

public enum ChunkAckLevel
{
    None = 0,
    /// <summary>
    /// Proves that the chunk has been durably staged in ScientificData (chunks.bin + PostgreSQL),
    /// but does NOT authorize unconditional destruction of raw data before formal Artifact commit
    /// and retention obligation closure.
    /// </summary>
    StagingDurable = 1,
}

public enum ChunkReceiveStatus
{
    Accepted = 0,
    IdempotentReplay = 1,
    ConflictQuarantined = 2,
    RejectedContinuityViolation = 3,
    RejectedOperationNotStaging = 4,
    RejectedDigestMismatch = 5,
}

public enum SealAndPublishStatus
{
    Committed = 0,
    IdempotentReplay = 1,
    RejectedClosedFailed = 2,
    RejectedInvalidManifest = 3,
    RejectedChunkIntegrityMismatch = 4,
    RejectedNotFound = 5,
    RejectedConcurrencyConflict = 6,
    DeferredDurabilityUnavailable = 7,
}

public enum CloseFailedStatus
{
    ClosedFailed = 0,
    AlreadyClosedFailed = 1,
    RejectedAlreadyCommitted = 2,
    RequiresReconciliationPublishedFileExists = 3,
    RejectedConcurrencyConflict = 4,
    NotFound = 5,
}

public enum StagingCleanupStatus
{
    Cleaned = 0,
    AlreadyCleaned = 1,
    BlockedByRetentionObligation = 2,
    BlockedByOperationState = 3,
    BlockedPublishedFileMissing = 4,
    BlockedPublishedFileRequiresReconciliation = 5,
    NotFound = 6,
}

public sealed record SpectrumChunkPoint(double WavelengthNm, double SignalValue);

public sealed record BeginCommitOperationRequest(
    Guid CommitOperationId,
    Guid OperationId);

public sealed record CommitOperationSnapshot(
    Guid CommitOperationId,
    Guid OperationId,
    string ArtifactDatePartition,
    CommitOperationState State,
    Guid? ArtifactId,
    string? ContentSha256,
    string StagingRelativePath,
    long Version,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record ReceiveSpectrumChunkRequest(
    Guid CommitOperationId,
    Guid OperationId,
    string StreamId,
    int ChunkIndex,
    int StartIndex,
    IReadOnlyList<SpectrumChunkPoint> Points,
    string? ExpectedChunkSha256 = null);

public sealed record DurableChunkAck(
    Guid CommitOperationId,
    string StreamId,
    int ChunkIndex,
    int StartIndex,
    int PointCount,
    string ChunkSha256,
    long ByteOffset,
    int ByteLength,
    ChunkAckLevel AckLevel);

public sealed record ChunkReceiveResult(
    ChunkReceiveStatus Status,
    DurableChunkAck? Ack,
    string? DiagnosticMessage = null);

public sealed record SealSpectrumMetadata
{
    public string SpectrumId { get; init; } = string.Empty;

    public string Alias { get; init; } = string.Empty;

    public SpTechnique Technique { get; init; } = SpTechnique.UV;

    public bool IsCopyrighted { get; init; }

    public SpSavePermission SavePermission { get; init; } = SpSavePermission.Given;

    public bool IncludeEsChecksum { get; init; } = true;

    public string XDimensionName { get; init; } = "Wavelength";

    public SpUnitType XUnitType { get; init; } = SpUnitType.Nanometer;

    public string YDimensionName { get; init; } = "Absorbance";

    public SpUnitType YUnitType { get; init; } = SpUnitType.Absorbance;

    public IReadOnlyList<SpHistoryRecord> HistoryRecords { get; init; } = [];

    public IReadOnlyDictionary<string, IReadOnlyList<SpInstHeaderItem>> InstHeaders { get; init; } =
        new Dictionary<string, IReadOnlyList<SpInstHeaderItem>>(StringComparer.Ordinal);

    public IReadOnlyList<SpQcItem> QcItems { get; init; } = [];

    public IReadOnlyList<SpCustomField> CustomFields { get; init; } = [];

    public SpAcquisitionMetadata? AcquisitionMetadata { get; init; }
}

public sealed record SealAndPublishRequest(
    Guid CommitOperationId,
    string StreamId,
    bool IsPartial,
    SealSpectrumMetadata Metadata,
    int? ExpectedChunkCount = null,
    int? ExpectedPointCount = null);

public sealed record ArtifactRecord(
    Guid ArtifactId,
    Guid CommitOperationId,
    string FormatId,
    string RelativePath,
    string ContentSha256,
    long ByteLength,
    bool IsPartial,
    int PointCount,
    DateTimeOffset CreatedAtUtc);

public sealed record ArtifactCommitReceipt(
    ArtifactRecord Artifact,
    long CommitOperationVersion,
    bool IsIdempotentReplay);

public sealed record SealAndPublishResult(
    SealAndPublishStatus Status,
    ArtifactCommitReceipt? Receipt,
    string? DiagnosticMessage = null);

public sealed record CloseFailedRequest(
    Guid CommitOperationId,
    long? ExpectedVersion = null,
    string? Reason = null);

public sealed record CloseFailedResult(
    CloseFailedStatus Status,
    CommitOperationSnapshot? Operation,
    string? DiagnosticMessage = null);

public sealed record RawDataRetentionDecision(
    bool RetentionObligationSatisfied,
    string Reason);

public sealed record StagingCleanupRequest(
    Guid CommitOperationId,
    RawDataRetentionDecision RetentionDecision);

public sealed record StagingCleanupResult(
    StagingCleanupStatus Status,
    string? DiagnosticMessage = null);

public sealed record ReconciledOperationEntry(
    Guid CommitOperationId,
    Guid? ArtifactId,
    string Outcome,
    string? Detail = null);

public sealed record ReconciliationSummary(
    IReadOnlyList<ReconciledOperationEntry> Entries,
    IReadOnlyList<string> UncommittedPublishedFiles);
