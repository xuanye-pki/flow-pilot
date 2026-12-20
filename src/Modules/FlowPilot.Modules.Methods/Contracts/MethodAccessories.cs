using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodAccessories(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LinearCellChangerSettings? LinearCellChanger = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LegacyAutoSamplerSettings? LegacyAutoSampler = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodPeltierSettings? Peltier = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodSipperSettings? Sipper = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodStirrerSettings? Stirrer = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinearCellChangerSettings(
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] int SlotCount,
    [property: JsonRequired] IReadOnlyList<int> EnabledSlots,
    [property: JsonRequired] bool AutozeroEveryCell,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AutozeroCell = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LegacyAutoSamplerSettings(
    [property: JsonRequired] bool Enabled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Model = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TrayPositions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AutozeroPosition = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ProbeDepthMm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Flush = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? FillSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PurgeSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? DelaySeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description = null);

// Exact companion for method defaults, not the separate sample-row override strings.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AutoSamplerDecimalText(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProbeDepthMm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FillSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PurgeSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DelaySeconds = null);

// Reference editor choices only. This does not identify a connected device or prove execution.
public sealed record ReferenceAutoSamplerModel(string Model, IReadOnlyList<int> TrayPositions);
public sealed record ReferenceAutoSamplerCapability(
    IReadOnlyList<ReferenceAutoSamplerModel> Models,
    decimal MinProbeDepthMm,
    decimal MaxProbeDepthMm,
    decimal MinDurationSeconds,
    decimal MaxDurationSeconds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodPeltierSettings(
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] string Kind,
    decimal? TargetTemperatureC = null,
    string? Description = null,
    RoutinePeltierSettings? Routine = null,
    PtckPeltierSettings? Ptck = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RoutinePeltierSettings(
    [property: JsonRequired] bool TemperatureControl,
    [property: JsonRequired] bool ExternalProbe);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PtckPeltierSettings(
    decimal? ErrorRangeC = null,
    string? Monitor = null,
    bool DisplayBlock = false,
    bool DisplayProbe1 = false,
    bool DisplayProbe2 = false,
    bool Predicted = false,
    PtckTemperatureCorrection? Correction = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PtckTemperatureCorrection(
    decimal? StartC = null,
    decimal? EndC = null,
    decimal? IntervalC = null,
    decimal? ErrorRangeC = null,
    string? Probe = null,
    bool Precise = false,
    decimal? RateCPerMin = null,
    decimal? HoldMinutes = null,
    decimal? WaitMinutes = null);

// Exact companion for Peltier method defaults. It does not carry Routine per-sample strings.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PeltierDecimalText(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetTemperatureC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PtckDecimalText? Ptck = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PtckDecimalText(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorRangeC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PtckCorrectionDecimalText? Correction = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PtckCorrectionDecimalText(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StartC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EndC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IntervalC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorRangeC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RateCPerMin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HoldMinutes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WaitMinutes = null);

// Intended reference editor settings only; not a connected instrument capability.
public sealed record ReferenceTemperatureCapability(string ControllerKind, IReadOnlyList<int> LinkedCellChangerSlotCounts);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSipperSettings(
    [property: JsonRequired] bool Enabled,
    bool? Flush = null,
    bool? PromptBeforeFlushing = null,
    decimal? FillSeconds = null,
    decimal? PurgeSeconds = null,
    decimal? DelaySeconds = null,
    decimal? PumpSpeedRpm = null,
    string? Description = null);

// Exact companion for these four method-level default values only, not per-sample overrides.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SipperDecimalText(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FillSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PurgeSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DelaySeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PumpSpeedRpm = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodStirrerSettings(
    [property: JsonRequired] bool Enabled,
    string? Speed = null,
    string? Description = null);

// Independent, reference editor-only pump capability. Absence cannot be inferred from another accessory.
public sealed record ReferenceSipperPumpSpeed(decimal MinRpm, decimal MaxRpm);
public sealed record ReferenceFluidicsCapability(
    bool SipperAvailable, ReferenceSipperPumpSpeed? SipperPumpSpeed, IReadOnlyList<string> StirrerSpeeds);
