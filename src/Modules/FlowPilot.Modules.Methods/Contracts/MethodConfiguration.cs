using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "methodType")]
[JsonDerivedType(typeof(ScanMethodConfiguration), "Scan")]
[JsonDerivedType(typeof(ScanningQuantMethodConfiguration), "ScanningQuant")]
[JsonDerivedType(typeof(WavelengthProgramMethodConfiguration), "WavelengthProgram")]
[JsonDerivedType(typeof(WavelengthQuantMethodConfiguration), "WavelengthQuant")]
[JsonDerivedType(typeof(TimeDriveMethodConfiguration), "TimeDrive")]
[JsonDerivedType(typeof(ThermalDenaturationMethodConfiguration), "ThermalDenaturation")]
public abstract record MethodConfiguration(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string InstrumentModel)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodSampleTemplate? SampleTemplate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodProcessingConfiguration? Processing { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodAccessories? Accessories { get; init; }

    [JsonIgnore]
    public string Type => this switch
    {
        ScanMethodConfiguration => "Scan",
        ScanningQuantMethodConfiguration => "ScanningQuant",
        WavelengthProgramMethodConfiguration => "WavelengthProgram",
        WavelengthQuantMethodConfiguration => "WavelengthQuant",
        TimeDriveMethodConfiguration => "TimeDrive",
        ThermalDenaturationMethodConfiguration => "ThermalDenaturation",
        _ => throw new InvalidOperationException("Unknown method configuration type."),
    };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScanMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MpWavelengthScanParameters? Acquisition = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReferenceScanAcquisition? ReferenceAcquisition = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Use100Baseline = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Use0Baseline = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScanCycleSettings? Cycles = null)
    : MethodConfiguration(SchemaVersion, InstrumentModel);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScanCycleSettings(
    [property: JsonRequired] int Count,
    [property: JsonRequired] string Mode,
    double? Interval = null,
    string? Unit = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReferenceScanAcquisition(
    [property: JsonRequired] decimal StartWavelengthNm,
    [property: JsonRequired] decimal EndWavelengthNm,
    [property: JsonRequired] decimal IntervalNm,
    [property: JsonRequired] decimal SpeedNmPerMin,
    [property: JsonRequired] string MeasurementMode,
    [property: JsonRequired] decimal SlitBandwidthNm,
    [property: JsonRequired] bool UvLampEnabled,
    [property: JsonRequired] bool VisibleLampEnabled,
    [property: JsonRequired] decimal? LampSwitchWavelengthNm);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScanningQuantMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] ContinuousWavelengthSettings Acquisition,
    [property: JsonRequired] decimal AnalyticalWavelengthNm)
    : MethodConfiguration(SchemaVersion, InstrumentModel);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WavelengthProgramMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] IReadOnlyList<MethodWavelength> Wavelengths)
    : MethodConfiguration(SchemaVersion, InstrumentModel);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WavelengthQuantMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] IReadOnlyList<MethodWavelength> Wavelengths,
    [property: JsonRequired] Guid AnalyticalWavelengthId)
    : MethodConfiguration(SchemaVersion, InstrumentModel);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimeDriveMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] decimal WavelengthNm,
    [property: JsonRequired] decimal DurationSeconds,
    [property: JsonRequired] decimal IntervalSeconds,
    [property: JsonRequired] decimal ResponseSeconds)
    : MethodConfiguration(SchemaVersion, InstrumentModel);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalDenaturationMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] decimal WavelengthNm,
    [property: JsonRequired] IReadOnlyList<MethodThermalRampStage> Ramp)
    : MethodConfiguration(SchemaVersion, InstrumentModel);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ContinuousWavelengthSettings(
    [property: JsonRequired] decimal StartWavelengthNm,
    [property: JsonRequired] decimal EndWavelengthNm,
    [property: JsonRequired] decimal IntervalNm,
    [property: JsonRequired] decimal SpeedNmPerMin);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodWavelength(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] decimal WavelengthNm);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodThermalRampStage(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] decimal TargetTemperatureC,
    [property: JsonRequired] decimal RampRateCPerMin,
    [property: JsonRequired] decimal? HoldSeconds);
