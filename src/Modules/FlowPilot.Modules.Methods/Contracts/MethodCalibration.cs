using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

// These values describe the draft only. A response is entered against a stable template row, not a runtime result.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodCalibrationSettings(
    [property: JsonRequired] string Type,
    [property: JsonRequired] string CurveType,
    bool ForceZero,
    [property: JsonRequired] string Factor,
    [property: JsonRequired] string Slope,
    [property: JsonRequired] string Intercept,
    bool ForceRecalibration,
    int RecalDays,
    bool CheckR2,
    [property: JsonRequired] string R2Limit,
    bool CheckStandardTolerance,
    [property: JsonRequired] string StandardTolerance,
    bool CheckControlTolerance,
    [property: JsonRequired] string ControlTolerance,
    bool AllowExtrapolation,
    string? StandardLevel,
    [property: JsonRequired] IReadOnlyList<MethodCalibrationStandard> Standards);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodCalibrationStandard(
    [property: JsonRequired] Guid RowId,
    string? Response,
    bool Excluded);

// An explicit prepared-copy command edit. Null clears a response, but omitted fields do not.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPreparedCalibrationEdit(
    [property: JsonRequired] Guid RowId,
    [property: JsonRequired] string? Response,
    [property: JsonRequired] bool Excluded);

// Explicit model-field intent; the only values are in the typed draft configuration.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPreparedCalibrationModelEdits(
    [property: JsonRequired] bool EditCurveType,
    [property: JsonRequired] bool EditForceZero,
    [property: JsonRequired] bool EditStandardLevel,
    [property: JsonRequired] bool EditFactor,
    [property: JsonRequired] bool EditSlope,
    [property: JsonRequired] bool EditIntercept);

public sealed record MethodCalibrationPreview(
    string Status,
    IReadOnlyList<double>? Coefficients,
    double? RSquared,
    bool? RSquaredMeetsLimit,
    IReadOnlyList<MethodCalibrationPoint> Points,
    IReadOnlyList<MethodCalibrationCoordinate> Curve);

public sealed record MethodCalibrationPoint(Guid RowId, double Concentration, double Response, double? Residual);
public sealed record MethodCalibrationCoordinate(double Concentration, double Response);
