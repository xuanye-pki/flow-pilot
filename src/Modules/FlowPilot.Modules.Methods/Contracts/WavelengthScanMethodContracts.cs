namespace FlowPilot.Modules.Methods.Contracts;

public static class WavelengthScanMethodConstants
{
    public const string MpAcquisitionType = "MpWavelengthScan";
    public const string DefaultMethodType = "Scan";
    public const string AbsorbanceMode = "Absorbance";
    public const string PercentTransmittanceMode = "PercentTransmittance";
}

public sealed record MpWavelengthScanParameters(
    double StartWavelengthNm,
    double EndWavelengthNm,
    double IntervalNm,
    int ScanSpeedCode,
    string MeasurementMode,
    double SlitBandwidthNm,
    bool UvLampEnabled,
    bool VisibleLampEnabled,
    int? LampSwitchWavelengthNm);

public sealed record MethodValidationIssue(
    string Field,
    string Code,
    string Message);

public sealed record MethodValidationResult(
    bool IsValid,
    int? ExpectedPointCount,
    int? EffectiveLampSwitchWavelengthNm,
    IReadOnlyList<MethodValidationIssue> Issues);

public sealed record WavelengthScanMethodRevisionSummary(
    Guid RevisionId,
    Guid MethodId,
    string MethodCode,
    string MethodName,
    string AcquisitionType,
    int RevisionNumber,
    long DraftVersion,
    MpWavelengthScanParameters Parameters,
    int? EffectiveLampSwitchWavelengthNm,
    int ExpectedPointCount,
    double ScanSpeedNmPerMin,
    string ResultUnit,
    DateTimeOffset PublishedAtUtc,
    string MethodType = WavelengthScanMethodConstants.DefaultMethodType);

public sealed record WavelengthScanMethodSummary(
    Guid MethodId,
    string MethodCode,
    string Name,
    string? Description,
    string AcquisitionType,
    long DraftVersion,
    int? LatestPublishedRevisionNumber,
    Guid? LatestPublishedRevisionId,
    DateTimeOffset? LatestPublishedAtUtc,
    bool HasUnpublishedChanges,
    DateTimeOffset UpdatedAtUtc,
    string MethodType = WavelengthScanMethodConstants.DefaultMethodType,
    Guid? FolderId = null,
    string? UpdatedBy = null);

public sealed record WavelengthScanMethodDetail(
    Guid MethodId,
    string MethodCode,
    string Name,
    string? Description,
    string AcquisitionType,
    long DraftVersion,
    MpWavelengthScanParameters DraftParameters,
    int? EffectiveLampSwitchWavelengthNm,
    bool HasUnpublishedChanges,
    WavelengthScanMethodRevisionSummary? LatestPublishedRevision,
    IReadOnlyList<WavelengthScanMethodRevisionSummary> Revisions,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string MethodType = WavelengthScanMethodConstants.DefaultMethodType,
    Guid? FolderId = null,
    string? UpdatedBy = null);

public sealed record WavelengthScanMethodRevision(
    Guid RevisionId,
    Guid MethodId,
    string MethodCode,
    string MethodName,
    string? MethodDescription,
    string AcquisitionType,
    int RevisionNumber,
    long DraftVersion,
    MpWavelengthScanParameters Parameters,
    int? EffectiveLampSwitchWavelengthNm,
    int ExpectedPointCount,
    double ScanSpeedNmPerMin,
    string ResultUnit,
    string SemanticDigest,
    DateTimeOffset PublishedAtUtc,
    string MethodType = WavelengthScanMethodConstants.DefaultMethodType);

public sealed record CreateWavelengthScanMethodRequest(
    string? Name = null,
    string? Description = null,
    MpWavelengthScanParameters? Parameters = null,
    string? MethodType = null,
    Guid? FolderId = null);

public sealed record SaveWavelengthScanMethodDraftRequest(
    long ExpectedDraftVersion,
    string Name,
    string? Description,
    MpWavelengthScanParameters Parameters);

public sealed record ValidateWavelengthScanMethodRequest(
    string Name,
    string? Description,
    MpWavelengthScanParameters Parameters);

public sealed record PublishWavelengthScanMethodRequest(long ExpectedDraftVersion);

public sealed record CreateWavelengthScanMethodResult(
    WavelengthScanMethodDetail? Method = null,
    IReadOnlyList<MethodValidationIssue>? Issues = null);

public sealed record SaveWavelengthScanMethodDraftResult(
    WavelengthScanMethodDetail? Method = null,
    WavelengthScanMethodDetail? CurrentMethod = null,
    IReadOnlyList<MethodValidationIssue>? Issues = null,
    bool NotFound = false);

public sealed record PublishWavelengthScanMethodResult(
    WavelengthScanMethodRevision? Revision = null,
    WavelengthScanMethodDetail? CurrentMethod = null,
    IReadOnlyList<MethodValidationIssue>? Issues = null,
    bool NotFound = false);

public sealed record Lambda35PeakSpeedCapability(
    int Code,
    double SpeedNmPerMin,
    double MinIntervalNm,
    double MaxIntervalNm,
    string Label);

public sealed record Lambda35PeakSlitCapability(
    double BandwidthNm,
    int ProtocolPositionIndex,
    string Label);

public sealed record Lambda35PeakMeasurementModeCapability(
    string Value,
    string Label,
    string Unit,
    bool Enabled);

public sealed record Lambda35PeakCapabilities(
    string TargetModel,
    string AcquisitionType,
    double MinWavelengthNm,
    double MaxWavelengthNm,
    int WavelengthMaxDecimals,
    double MinIntervalNm,
    double MaxIntervalNm,
    int IntervalMaxDecimals,
    int MaxExpectedPointCount,
    int MinLampSwitchWavelengthNm,
    int MaxLampSwitchWavelengthNm,
    int DefaultLampSwitchWavelengthNm,
    IReadOnlyList<Lambda35PeakSpeedCapability> Speeds,
    IReadOnlyList<Lambda35PeakSlitCapability> Slits,
    IReadOnlyList<Lambda35PeakMeasurementModeCapability> MeasurementModes);

public interface IWavelengthScanMethods
{
    Lambda35PeakCapabilities GetLambda35PeakCapabilities();
    MethodValidationResult ValidateDraft(ValidateWavelengthScanMethodRequest request);
    bool TryResolveSlitPositionIndex(double slitBandwidthNm, out int positionIndex);
    Task<IReadOnlyList<WavelengthScanMethodSummary>> ListAsync(string? query = null, CancellationToken ct = default);
    Task<CreateWavelengthScanMethodResult> CreateAsync(CreateWavelengthScanMethodRequest request, CancellationToken ct = default, string? updatedBy = null);
    Task<WavelengthScanMethodDetail?> GetMethodAsync(Guid methodId, CancellationToken ct = default);
    Task<SaveWavelengthScanMethodDraftResult> SaveDraftAsync(Guid methodId, SaveWavelengthScanMethodDraftRequest request, CancellationToken ct = default, string? updatedBy = null);
    Task<MethodValidationResult?> ValidateMethodDraftAsync(Guid methodId, ValidateWavelengthScanMethodRequest? request = null, CancellationToken ct = default);
    Task<PublishWavelengthScanMethodResult> PublishAsync(Guid methodId, PublishWavelengthScanMethodRequest request, CancellationToken ct = default, string? updatedBy = null);
    Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListPublishedRevisionsAsync(CancellationToken ct = default);
    Task<WavelengthScanMethodRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default);
    Task<IReadOnlyList<MethodFolderSummary>> ListFoldersAsync(CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderSummary>> CreateFolderAsync(CreateMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderSummary>> RenameFolderAsync(Guid folderId, RenameMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderSummary>> MoveFolderAsync(Guid folderId, MoveMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<WavelengthScanMethodSummary>> MoveMethodAsync(Guid methodId, MoveMethodRequest request, CancellationToken ct = default, string? updatedBy = null);
}
