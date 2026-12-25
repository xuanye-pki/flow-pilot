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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Use100Baseline { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Use0Baseline { get; init; }

    /// <summary>Draft-only baseline collection mode and expiration policy; not yet wired into execution.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodBaselineCorrectionSettings? BaselineCorrection { get; init; }

    /// <summary>Draft-only output/report options; not yet wired into execution or report generation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodOutputOptionsSettings? OutputOptions { get; init; }

    /// <summary>Draft-only SOP title/content metadata; not yet wired into execution or report generation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodSopSettings? Sop { get; init; }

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
public sealed record MethodOpticsSettings(
    [property: JsonRequired] string MeasurementMode,
    [property: JsonRequired] decimal SlitBandwidthNm,
    [property: JsonRequired] bool UvLampEnabled,
    [property: JsonRequired] bool VisibleLampEnabled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LampSwitchWavelengthNm = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScanMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MpWavelengthScanParameters? Acquisition = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReferenceScanAcquisition? ReferenceAcquisition = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScanCycleSettings? Cycles = null)
    : MethodConfiguration(SchemaVersion, InstrumentModel);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodBaselineCorrectionSettings(
    [property: JsonRequired] string CollectionType,
    [property: JsonRequired] bool NeverExpire,
    [property: JsonRequired] string ExpireUnit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExpireTime = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodOutputOptionsSettings(
    [property: JsonRequired] string ReportTemplate,
    [property: JsonRequired] string PrintFreq,
    [property: JsonRequired] bool SaveToDb,
    [property: JsonRequired] string PrecisionMode,
    [property: JsonRequired] int DecimalPlaces,
    [property: JsonRequired] int SigFigs,
    [property: JsonRequired] bool LinearInterpolation);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSopSettings(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Content = null);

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
    [property: JsonRequired] decimal AnalyticalWavelengthNm,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScanningQuantSettings? Quant = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodCalibrationSettings? Calibration = null)
    : MethodConfiguration(SchemaVersion, InstrumentModel)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodOpticsSettings? Optics { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScanCycleSettings? Cycles { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScanningQuantSettings(
    [property: JsonRequired] string ComponentName,
    [property: JsonRequired] string ConcentrationUnit,
    [property: JsonRequired] string OrdinateMode,
    [property: JsonRequired] string SignalStartNm,
    string? SignalEndNm,
    [property: JsonRequired] string BaselineMode,
    string? BasePoint1Nm,
    string? BasePoint2Nm);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WavelengthProgramMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] IReadOnlyList<MethodWavelength> Wavelengths)
    : MethodConfiguration(SchemaVersion, InstrumentModel)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodOpticsSettings? Optics { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScanCycleSettings? Cycles { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WavelengthQuantMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] IReadOnlyList<MethodWavelength> Wavelengths,
    [property: JsonRequired] Guid AnalyticalWavelengthId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WavelengthQuantSettings? Quant = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodCalibrationSettings? Calibration = null)
    : MethodConfiguration(SchemaVersion, InstrumentModel)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodOpticsSettings? Optics { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScanCycleSettings? Cycles { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WavelengthQuantSettings(
    [property: JsonRequired] string ComponentName,
    [property: JsonRequired] string ConcentrationUnit,
    [property: JsonRequired] string OrdinateMode,
    [property: JsonRequired] string BaselineMode,
    Guid? SignalEndWavelengthId,
    Guid? BasePoint1WavelengthId,
    Guid? BasePoint2WavelengthId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimeDriveMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] decimal WavelengthNm,
    [property: JsonRequired] decimal DurationSeconds,
    [property: JsonRequired] decimal IntervalSeconds,
    [property: JsonRequired] decimal ResponseSeconds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DurationDisplayUnit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeDriveRateSettings? Rate = null)
    : MethodConfiguration(SchemaVersion, InstrumentModel)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodOpticsSettings? Optics { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimeDriveRateSettings(
    [property: JsonRequired] string Mode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? StartSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? EndSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? EndpointSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? BaselineStartSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? BaselineEndSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? EnzymeFactor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? SubstrateMolarMass = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? SubstratePathLengthCm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? SubstrateExtinction = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UseBaseline = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CalculateEnzyme = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CalculateSubstrate = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EndpointMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EnzymeName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EnzymeUnit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubstrateName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubstrateUnit = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalDenaturationMethodConfiguration(int SchemaVersion, string InstrumentModel,
    [property: JsonRequired] decimal WavelengthNm,
    [property: JsonRequired] IReadOnlyList<MethodThermalRampStage> Ramp)
    : MethodConfiguration(SchemaVersion, InstrumentModel)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<MethodWavelength>? Wavelengths { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MethodOpticsSettings? Optics { get; init; }
}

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
    [property: JsonRequired] decimal? HoldSeconds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? StartTemperatureC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? IntervalTemperatureC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ToleranceTemperatureC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? WaitSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Cycles = null);
