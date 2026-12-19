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
    [property: JsonRequired] MpWavelengthScanParameters Acquisition)
    : MethodConfiguration(SchemaVersion, InstrumentModel);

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
