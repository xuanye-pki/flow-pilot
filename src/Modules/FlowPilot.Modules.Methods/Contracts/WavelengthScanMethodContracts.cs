using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

public static class WavelengthScanMethodConstants
{
    public const string MpAcquisitionType = "MpWavelengthScan";
    public const string DefaultMethodType = "Scan";
    public const string AbsorbanceMode = "Absorbance";
    public const string PercentTransmittanceMode = "PercentTransmittance";
    public const string PercentReflectanceMode = "PercentReflectance";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MpWavelengthScanParameters(
    [property: JsonRequired] double StartWavelengthNm,
    [property: JsonRequired] double EndWavelengthNm,
    [property: JsonRequired] double IntervalNm,
    [property: JsonRequired] int ScanSpeedCode,
    [property: JsonRequired] string MeasurementMode,
    [property: JsonRequired] double SlitBandwidthNm,
    [property: JsonRequired] bool UvLampEnabled,
    [property: JsonRequired] bool VisibleLampEnabled,
    [property: JsonRequired] int? LampSwitchWavelengthNm);

public sealed record MethodValidationIssue(
    string Field,
    string Code,
    string Message)
{
    public string Severity => "error";
}

public sealed record MethodValidationResult(
    bool IsValid,
    int? ExpectedPointCount,
    decimal? EffectiveLampSwitchWavelengthNm,
    IReadOnlyList<MethodValidationIssue> Issues,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodScanPreview? ScanPreview = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodCalibrationPreview? CalibrationPreview = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<Guid, string>? EffectiveSampleConcentrations = null);

public sealed record MethodScanPreview(
    double StartWavelengthNm,
    double EndWavelengthNm,
    double ScanSeconds,
    double? TotalSeconds,
    bool TotalIsLowerBound,
    int PointsPerScan,
    decimal? LampSwitchWavelengthNm);

public sealed record WavelengthScanMethodRevisionSummary(
    Guid RevisionId,
    Guid MethodId,
    string MethodCode,
    string MethodName,
    string? AcquisitionType,
    int RevisionNumber,
    long DraftVersion,
    MpWavelengthScanParameters? Parameters,
    int? EffectiveLampSwitchWavelengthNm,
    int? ExpectedPointCount,
    double? ScanSpeedNmPerMin,
    string? ResultUnit,
    DateTimeOffset PublishedAtUtc,
    string MethodType = WavelengthScanMethodConstants.DefaultMethodType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsArchived = false,
    Guid? BaseRevisionId = null);

public sealed record WavelengthScanMethodSummary(
    Guid MethodId,
    string MethodCode,
    string Name,
    string? Description,
    string? AcquisitionType,
    long DraftVersion,
    int? LatestPublishedRevisionNumber,
    Guid? LatestPublishedRevisionId,
    DateTimeOffset? LatestPublishedAtUtc,
    bool HasUnpublishedChanges,
    DateTimeOffset UpdatedAtUtc,
    string MethodType = WavelengthScanMethodConstants.DefaultMethodType,
    Guid? FolderId = null,
    string? UpdatedBy = null,
    long LibraryVersion = 1,
    string LifecycleStatus = "draft",
    int MethodVersion = 1);

public sealed record WavelengthScanMethodDetail(
    Guid MethodId,
    string MethodCode,
    string Name,
    string? Description,
    string? AcquisitionType,
    long DraftVersion,
    MethodConfiguration Configuration,
    decimal? EffectiveLampSwitchWavelengthNm,
    bool HasUnpublishedChanges,
    WavelengthScanMethodRevisionSummary? LatestPublishedRevision,
    IReadOnlyList<WavelengthScanMethodRevisionSummary> Revisions,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string MethodType = WavelengthScanMethodConstants.DefaultMethodType,
    Guid? FolderId = null,
    string? UpdatedBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProcessingRevision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodDraftOrigin? Origin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ArchivedAtUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodWavelengthDecimalText>? WavelengthDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? LibraryVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodTimeDriveDecimalText>? TimeDriveDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScanningQuantDecimalText? ScanningQuantDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThermalDecimalText? ThermalDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SipperDecimalText? SipperDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AutoSamplerDecimalText? AutoSamplerDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PeltierDecimalText? PeltierDecimalText = null,
    // Preserve the original response shape when replaying receipts created before lifecycle tracking.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LifecycleStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MethodVersion = null);

public sealed record WavelengthScanMethodRevision(
    Guid RevisionId,
    Guid MethodId,
    string MethodCode,
    string MethodName,
    string? MethodDescription,
    string? AcquisitionType,
    int RevisionNumber,
    long DraftVersion,
    MpWavelengthScanParameters? Parameters,
    int? EffectiveLampSwitchWavelengthNm,
    int? ExpectedPointCount,
    double? ScanSpeedNmPerMin,
    string? ResultUnit,
    string SemanticDigest,
    DateTimeOffset PublishedAtUtc,
    string MethodType = WavelengthScanMethodConstants.DefaultMethodType,
    ScanRevisionPublication? Publication = null,
    MethodConfiguration? Configuration = null,
    Guid? BaseRevisionId = null);

public sealed record ScanRevisionPublication(
    MethodConfiguration Configuration,
    double ScanSpeedNmPerMin,
    string ResultUnit,
    string CapabilityVersion,
    string ValidationVersion,
    string? ProcessingAlgorithmVersion,
    IReadOnlyList<MethodRevisionResourceReference> ResourceReferences,
    string? PublishedBy,
    int? SlitPositionIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProcessingRevision = null);

public sealed record MethodRevisionResourceReference(
    string Purpose,
    string ResourceId,
    string Version,
    string ContentDigest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodWavelengthDecimalText(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Text);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodTimeDriveDecimalText(
    [property: JsonRequired] string Field, [property: JsonRequired] string Text);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalDecimalText(
    [property: JsonRequired] string WavelengthNm,
    [property: JsonRequired] IReadOnlyList<MethodThermalRampDecimalText> Ramp,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodWavelengthDecimalText>? Wavelengths = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodThermalRampDecimalText(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string TargetTemperatureC,
    [property: JsonRequired] string RampRateCPerMin,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HoldSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StartTemperatureC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IntervalTemperatureC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ToleranceTemperatureC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WaitSeconds = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateMethodDraftRequest(
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] string Name,
    [property: JsonRequired] MethodConfiguration Configuration,
    string? Description = null,
    Guid? FolderId = null,
    MethodDraftOrigin? Origin = null,
    CreateMethodFolderRequest? NewFolder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodWavelengthDecimalText>? WavelengthDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodTimeDriveDecimalText>? TimeDriveDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScanningQuantDecimalText? ScanningQuantDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThermalDecimalText? ThermalDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SipperDecimalText? SipperDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AutoSamplerDecimalText? AutoSamplerDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PeltierDecimalText? PeltierDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodPreparedCalibrationEdit>? PreparedCalibrationEdits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodPreparedQuantEdits? PreparedQuantEdits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodPreparedCalibrationModelEdits? PreparedCalibrationModelEdits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodPreparedWorkingCopySettingsEdits? PreparedWorkingCopySettingsEdits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodPreparedCalibrationEdit>? PreparedCalibrationAppends = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PreparedSampleTextEditsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PreparedSampleDisplayEditsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PreparedWaveDormantBaselineEditsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PreparedWaveDormantAnalyticalEditsVersion = null,
    string InstrumentTier = "mid-range");

// Copy intent only. Values come from the ordinary typed, validated configuration and exact optical companions.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPreparedQuantEdits(
    [property: JsonRequired] bool EditComponentName,
    [property: JsonRequired] bool EditScanStart,
    [property: JsonRequired] bool EditScanEnd,
    [property: JsonRequired] IReadOnlyList<Guid> WavelengthIds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodDraftOrigin(
    [property: JsonRequired] string Operation,
    [property: JsonRequired] Guid SourceMethodId,
    [property: JsonRequired] long SourceDraftVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveMethodDraftRequest(
    [property: JsonRequired] long ExpectedDraftVersion,
    [property: JsonRequired] string Name,
    [property: JsonRequired] MethodConfiguration Configuration,
    string? Description = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodWavelengthDecimalText>? WavelengthDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodTimeDriveDecimalText>? TimeDriveDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScanningQuantDecimalText? ScanningQuantDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThermalDecimalText? ThermalDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SipperDecimalText? SipperDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AutoSamplerDecimalText? AutoSamplerDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PeltierDecimalText? PeltierDecimalText = null,
    long? ExpectedLibraryVersion = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ValidateMethodDraftRequest(
    [property: JsonRequired] string Name,
    [property: JsonRequired] MethodConfiguration Configuration,
    string? Description = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodWavelengthDecimalText>? WavelengthDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodTimeDriveDecimalText>? TimeDriveDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScanningQuantDecimalText? ScanningQuantDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThermalDecimalText? ThermalDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SipperDecimalText? SipperDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AutoSamplerDecimalText? AutoSamplerDecimalText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PeltierDecimalText? PeltierDecimalText = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublishWavelengthScanMethodRequest(
    [property: JsonRequired] long ExpectedDraftVersion,
    [property: JsonRequired] Guid RequestId,
    long? ExpectedLibraryVersion = null);

public sealed record CreateWavelengthScanMethodResult(
    WavelengthScanMethodDetail? Method = null,
    IReadOnlyList<MethodValidationIssue>? Issues = null,
    bool RequestConflict = false,
    MethodDraftCreateConflict? Conflict = null);

public sealed record MethodDraftCreateConflict(string Code, string Message);

public sealed record SaveWavelengthScanMethodDraftResult(
    WavelengthScanMethodDetail? Method = null,
    WavelengthScanMethodDetail? CurrentMethod = null,
    IReadOnlyList<MethodValidationIssue>? Issues = null,
    bool NotFound = false,
    bool Archived = false);

public sealed record PublishWavelengthScanMethodResult(
    WavelengthScanMethodRevision? Revision = null,
    WavelengthScanMethodDetail? CurrentMethod = null,
    IReadOnlyList<MethodValidationIssue>? Issues = null,
    bool NotFound = false,
    bool RequestConflict = false,
    bool Archived = false);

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
    IReadOnlyList<Lambda35PeakMeasurementModeCapability> MeasurementModes,
    IReadOnlyList<int>? LinearCellChangerSlotCounts = null,
    ReferenceTemperatureCapability? ReferenceTemperature = null,
    ReferenceAutoSamplerCapability? ReferenceAutoSampler = null,
    ReferenceFluidicsCapability? ReferenceFluidics = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantDissolvedSolidPreparationVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantDissolvedAndDilutionPreparationVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ScanPeakThresholdPairVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantDissolvedSolidCloneVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantDissolvedAndDilutionCloneVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedSampleSaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedCalibrationSaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantManualConcentrationCopyVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantManualDormantCopyVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedQuantFieldsSaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedCompositionSaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedStandardControlSaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedWorkingCopySaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedWorkingCopySettingsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedCalibrationAppendVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedWaveAnalysisVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantManualDormantAnalyteSaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedWaveAnalysisTransitionsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantManualDormantSampleOpticsSaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantManualDormantScanSampleSaveAsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedSampleTextEditsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QuantPreparedSampleDisplayEditsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WaveDormantBaselineEditsVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WaveDormantAnalyticalEditsVersion = null);

public sealed record ReferenceScanSpeed(
    decimal SpeedNmPerMin,
    decimal MinIntervalNm,
    decimal MaxIntervalNm,
    IReadOnlyList<decimal>? IntervalsNm = null);

public sealed record ReferenceScanProfile(
    string TargetModel,
    ReferenceScanAcquisition Defaults,
    IReadOnlyList<ReferenceScanSpeed> Speeds,
    IReadOnlyList<decimal> Slits,
    decimal MinLampSwitchWavelengthNm,
    decimal MaxLampSwitchWavelengthNm,
    IReadOnlyList<int>? LinearCellChangerSlotCounts = null,
    ReferenceTemperatureCapability? ReferenceTemperature = null,
    ReferenceAutoSamplerCapability? ReferenceAutoSampler = null,
    ReferenceFluidicsCapability? ReferenceFluidics = null);

public interface IWavelengthScanMethods
{
    Lambda35PeakCapabilities GetLambda35PeakCapabilities();
    ReferenceScanProfile? GetReferenceScanProfile(string instrumentModel);
    MethodValidationResult ValidateDraft(ValidateMethodDraftRequest request, MethodPreparationSupport preparationSupport = MethodPreparationSupport.None, bool allowPeakThresholdPair = false);
    bool TryResolveSlitPositionIndex(double slitBandwidthNm, out int positionIndex);
    Task<IReadOnlyList<WavelengthScanMethodSummary>> ListAsync(string? query = null, CancellationToken ct = default);
    Task<MethodLibraryPage> BrowseLibraryAsync(MethodLibraryQuery query, MethodVerifiedPrincipal? owner, CancellationToken ct = default);
    Task<bool> SetFavoriteAsync(Guid methodId, MethodVerifiedPrincipal owner, bool isFavorite, CancellationToken ct = default);
    Task<CreateWavelengthScanMethodResult> CreateAsync(CreateMethodDraftRequest request, CancellationToken ct = default, string? updatedBy = null, MethodVerifiedPrincipal? principal = null, MethodPreparationSupport preparationSupport = MethodPreparationSupport.None, bool allowPeakThresholdPair = false, int preparedCopyVersion = 0, bool manualDormantCopy = false);
    Task<WavelengthScanMethodDetail?> ReadCreateReceiptAsync(Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default);
    Task<WavelengthScanMethodDetail?> GetMethodAsync(Guid methodId, CancellationToken ct = default);
    Task<SaveWavelengthScanMethodDraftResult> SaveDraftAsync(Guid methodId, SaveMethodDraftRequest request, CancellationToken ct = default, string? updatedBy = null, MethodPreparationSupport preparationSupport = MethodPreparationSupport.None, bool allowPeakThresholdPair = false);
    Task<MethodValidationResult?> ValidateMethodDraftAsync(Guid methodId, ValidateMethodDraftRequest? request = null, CancellationToken ct = default, MethodPreparationSupport preparationSupport = MethodPreparationSupport.None, bool allowPeakThresholdPair = false);
    Task<PublishWavelengthScanMethodResult> PublishAsync(Guid methodId, PublishWavelengthScanMethodRequest request, CancellationToken ct = default, string? updatedBy = null, MethodVerifiedPrincipal? principal = null, Func<string, bool>? validateEquation = null);
    Task<WavelengthScanMethodRevision?> ReadPublishReceiptAsync(Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default);
    Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListPublishedRevisionsAsync(CancellationToken ct = default);
    Task<WavelengthScanMethodRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default);
    Task<MethodProcessingRevision?> GetProcessingRevisionAsync(Guid methodId, string revision, CancellationToken ct = default);
    Task<IReadOnlyList<MethodFolderSummary>> ListFoldersAsync(CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderSummary>> CreateFolderAsync(CreateMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderSummary>> RenameFolderAsync(Guid folderId, RenameMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderSummary>> MoveFolderAsync(Guid folderId, MoveMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderDeleteImpact>> GetFolderDeleteImpactAsync(Guid folderId, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderDeleteImpact>> DeleteFolderAsync(Guid folderId, DeleteMethodFolderRequest request, CancellationToken ct = default, string? updatedBy = null);
    Task<bool> RestoreAsync(Guid id, RestoreMethodRequest request, string actor, CancellationToken ct);
    Task<bool> DeleteUnpublishedAsync(Guid id, long expectedLibraryVersion, CancellationToken ct);
    Task<bool> MoveManyAsync(MoveMethodsRequest request, string? actor, CancellationToken ct);
    Task<bool> EditRevisionAsync(Guid id, EditRevisionRequest request, string? actor, CancellationToken ct);
    Task<bool> DiscardDraftAsync(Guid id, DiscardDraftRequest request, string? actor, CancellationToken ct);
    Task<bool> IsMethodArchivedAsync(Guid methodId, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodArchiveSource>> GetArchiveSourceAsync(Guid methodId, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodArchiveReceipt>> ArchiveMethodAsync(Guid methodId, MethodArchiveVersion expected, string actor, CancellationToken ct = default);
    Task<MethodLibraryResult<WavelengthScanMethodSummary>> MoveMethodAsync(Guid methodId, MoveMethodRequest request, CancellationToken ct = default, string? updatedBy = null);
    Task<MethodLifecycleTransitionResult> TransitionLifecycleAsync(
        Guid methodId,
        MethodLifecycleTransitionRequest request,
        CancellationToken ct = default,
        string? authenticatedActorName = null,
        MethodVerifiedPrincipal? principal = null);
    Task<IReadOnlyList<MethodLifecycleEvent>?> ListLifecycleEventsAsync(Guid methodId, CancellationToken ct = default);
}
