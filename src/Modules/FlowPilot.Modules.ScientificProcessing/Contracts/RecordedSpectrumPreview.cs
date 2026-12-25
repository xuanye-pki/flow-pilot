namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record RecordedSpectrumPreviewRequest(
    Guid AcquisitionId,
    IReadOnlyList<SpectralPreviewStep> Steps,
    Guid? ThroughStepId,
    bool AcceptsPeakThresholdPair);

public sealed record RecordedSpectrumAcquisition(
    Guid AcquisitionId,
    Guid? ArtifactId,
    Guid? OperationId,
    string InstrumentId,
    string ActionType,
    string ResultUnit,
    bool IsCompleted,
    bool IsFullCoverage,
    int ReceivedPointCount);

public sealed record RecordedLegacySpectrum(
    Guid? ArtifactId,
    bool IsPartial,
    int PointCount,
    string XUnit,
    string YUnit,
    IReadOnlyList<SpectralPreviewPoint> Points);

public sealed record RecordedSpectrumPin(
    Guid AcquisitionId,
    Guid ArtifactId,
    string FormatId,
    string ContentSha256);

public sealed record RecordedSpectrumReferenceEvidence(
    Guid StepId,
    Guid AcquisitionId,
    Guid ArtifactId,
    string FormatId,
    string ContentSha256,
    double? DifferenceFactor);

public sealed record RecordedSpectrumPreviewPayload(
    Guid AcquisitionId,
    Guid ArtifactId,
    string XUnit,
    string YUnit,
    IReadOnlyList<SpectralPreviewPoint> Raw,
    IReadOnlyList<SpectralPreviewPoint>? Output,
    bool RawOverlayCompatible,
    SpectralPreviewIssue? Issue,
    IReadOnlyList<RecordedSpectrumReferenceEvidence>? References,
    SpectralPreviewOutputInfo? TransformOutput,
    SpectralPreviewPeakTable? PeakTable);

public enum RecordedSpectrumPreviewStatus
{
    Ok,
    PeakThresholdPairUnsupported,
    InvalidRequest,
    SpectrumNotFound,
    SpectrumIncomplete,
    TransformSourceUnavailable,
}

public sealed record RecordedSpectrumPreviewResult(
    RecordedSpectrumPreviewStatus Status,
    RecordedSpectrumPreviewPayload? Payload = null,
    bool UsedPeakThresholdPair = false,
    bool NoStore = false);

public interface IRecordedSpectrumPreviewSource
{
    string PrimaryDatasetName { get; }
    Task<RecordedSpectrumAcquisition?> GetAcquisitionAsync(Guid acquisitionId, CancellationToken ct);
    Task<RecordedSpectrumPin?> FindPrimaryPinAsync(Guid acquisitionId, Guid artifactId, CancellationToken ct);
    Task<RecordedLegacySpectrum?> ReadLegacySpectrumAsync(Guid acquisitionId, CancellationToken ct);
    Task<SpectralPreviewReferenceInput> ReadVerifiedArtifactAsync(
        RecordedSpectrumPin pin,
        RecordedSpectrumAcquisition acquisition,
        bool requireOwnedPrimary,
        CancellationToken ct);
}

public interface IRecordedSpectrumPreview
{
    Task<RecordedSpectrumPreviewResult> PreviewAsync(
        RecordedSpectrumPreviewRequest request,
        IRecordedSpectrumPreviewSource source,
        CancellationToken ct = default);
}
