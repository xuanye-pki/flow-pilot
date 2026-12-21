using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

// Intent only: existing validated configuration and optical companions own every value.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPreparedWorkingCopySettingsEdits(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodPreparedCalibrationSettingsEdits? Calibration = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodPreparedScanSettingsEdits? Scan = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodPreparedWavelengthSettingsEdits? Wavelength = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPreparedCalibrationSettingsEdits(
    [property: JsonRequired] bool EditType,
    [property: JsonRequired] bool EditR2Limit,
    [property: JsonRequired] bool EditStandardTolerance,
    [property: JsonRequired] bool EditControlTolerance);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPreparedScanSettingsEdits(
    [property: JsonRequired] bool EditInterval,
    [property: JsonRequired] bool EditSpeed,
    [property: JsonRequired] bool EditOrdinateMode,
    [property: JsonRequired] bool EditSignalStart,
    [property: JsonRequired] bool EditSignalEnd,
    [property: JsonRequired] bool EditBaselineMode,
    [property: JsonRequired] bool EditBasePoint1,
    [property: JsonRequired] bool EditBasePoint2);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPreparedWavelengthSettingsEdits(
    [property: JsonRequired] bool EditAnalyticalWavelengthId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodPreparedWaveAnalysisEdits? Analysis = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPreparedWaveAnalysisEdits(
    [property: JsonRequired] bool EditBaselineMode,
    [property: JsonRequired] bool EditBasePoint1,
    [property: JsonRequired] bool EditBasePoint2,
    [property: JsonRequired] bool EditOrdinateMode,
    [property: JsonRequired] bool EditSignalEnd);
