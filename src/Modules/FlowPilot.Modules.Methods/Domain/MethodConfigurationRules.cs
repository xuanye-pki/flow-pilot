using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodConfigurationRules
{
    public const string ScanModel = "Lambda 35 Peak";

    public static bool IsExecutableScan(MethodConfiguration? configuration) =>
        configuration is ScanMethodConfiguration
        {
            InstrumentModel: ScanModel,
            SchemaVersion: 1,
            ReferenceAcquisition: null,
            Acquisition.MeasurementMode: WavelengthScanMethodConstants.AbsorbanceMode or WavelengthScanMethodConstants.PercentTransmittanceMode,
            Use100Baseline: false,
            Use0Baseline: false
        } scan && (scan.Cycles is null or { Count: 1 }) && !MethodAccessoryRules.HasActiveSampleHandling(configuration);

    public static MethodValidationResult Validate(string? name, string? description, MethodConfiguration? configuration, bool draftOnly = false)
    {
        var issues = new List<MethodValidationIssue>();
        MpWavelengthScanMethodRules.ValidateMetadata(name, description, issues);
        if (configuration is null)
        {
            issues.Add(new("configuration", "MissingConfiguration", "必须提供方法配置。"));
            return new(false, null, null, issues);
        }

        if (configuration.SchemaVersion != 1)
            issues.Add(new("configuration.schemaVersion", "UnsupportedSchemaVersion", "不支持此方法配置版本。"));
        if (configuration.InstrumentModel is not ("Lambda 365+" or "Lambda 365" or ScanModel or "Lambda 45"))
            issues.Add(new("configuration.instrumentModel", "UnknownInstrumentModel", "不支持此仪器型号。"));
        if (configuration is ThermalDenaturationMethodConfiguration { InstrumentModel: ScanModel })
            issues.Add(new("configuration.methodType", "ThermalDenaturationUnavailable", "Lambda 35 Peak 不支持热变性。"));

        if (issues.Count > 0)
            return new(false, null, null, issues);

        MethodAccessoryRules.Validate(configuration, issues);
        MethodSampleTemplateRules.Validate(configuration, issues);
        MethodProcessingRules.Validate(configuration, issues);
        if (configuration is ScanMethodConfiguration scan)
        {
            MethodValidationResult result;
            string? mode;
            if (scan is { InstrumentModel: ScanModel, Acquisition: { } native, ReferenceAcquisition: null })
            {
                mode = native.MeasurementMode;
                result = MpWavelengthScanMethodRules.Validate(name, description, native,
                    allowIncompleteLampSetup: draftOnly, allowReferenceModes: true);
            }
            else if (scan is { Acquisition: null, ReferenceAcquisition: { } reference } &&
                     ReferenceScanRules.GetProfile(scan.InstrumentModel) is { } profile)
            {
                mode = reference.MeasurementMode;
                result = ReferenceScanRules.Validate(reference, profile);
            }
            else
            {
                issues.Add(new("configuration", "InvalidScanProfile", "扫描参数必须使用与目标型号匹配的配置，且不能混用两种配置。"));
                return new(false, null, null, issues);
            }

            if (mode is "E1" or "E2")
            {
                if (scan.Use100Baseline)
                    issues.Add(new("use100Baseline", "BaselineUnavailableInEnergyMode", "E1/E2 模式不支持 100%T / 0A 基线。"));
                if (scan.Use0Baseline)
                    issues.Add(new("use0Baseline", "BaselineUnavailableInEnergyMode", "E1/E2 模式不支持 0%T 基线。"));
            }
            var cyclesValid = ScanCycleRules.Validate(scan.Cycles, issues);
            var combined = issues.Count == 0 ? result : result with { IsValid = false, Issues = [.. result.Issues, .. issues] };
            return combined with { ScanPreview = ScanCycleRules.Estimate(scan, combined, cyclesValid) };
        }

        void Check(bool condition, string field, string message)
        {
            if (!condition)
                issues.Add(new($"configuration.{field}", "InvalidConfigurationField", message));
        }

        static bool ValidNm(decimal nm) => nm is >= 190 and <= 1100;

        void CheckWavelengths(IReadOnlyList<MethodWavelength>? wavelengths)
        {
            if (wavelengths is not { Count: > 0, Count: <= 1000 })
            {
                issues.Add(new("configuration.wavelengths", "InvalidWavelengthCount", "必须提供 1 到 1000 个离散波长。"));
                return;
            }
            // All four supported models at the pinned reference share this discrete range.
            var ids = new HashSet<Guid>();
            for (var i = 0; i < wavelengths.Count; i++)
            {
                var row = wavelengths[i];
                if (row is null || row.Id == Guid.Empty || !ids.Add(row.Id))
                    issues.Add(new($"configuration.wavelengths[{i}].id", "InvalidWavelengthRowId", $"第 {i + 1} 行必须具有独立标识。"));
                if (row is not null && !ValidNm(row.WavelengthNm))
                    issues.Add(new($"configuration.wavelengths[{i}].wavelengthNm", "InvalidDiscreteWavelength", $"第 {i + 1} 行波长须为 190–1100 nm。"));
            }
        }

        switch (configuration)
        {
            case ScanningQuantMethodConfiguration quant:
                Check(quant.Acquisition is { IntervalNm: > 0, SpeedNmPerMin: > 0 } acquisition &&
                    ValidNm(acquisition.StartWavelengthNm) && ValidNm(acquisition.EndWavelengthNm) &&
                    acquisition.StartWavelengthNm != acquisition.EndWavelengthNm,
                    "acquisition", "扫描配置必须提供有效波段、正采点间隔（nm）和正扫描速度（nm/min）。");
                Check(ValidNm(quant.AnalyticalWavelengthNm) && quant.Acquisition is { } a &&
                    quant.AnalyticalWavelengthNm >= Math.Min(a.StartWavelengthNm, a.EndWavelengthNm) &&
                    quant.AnalyticalWavelengthNm <= Math.Max(a.StartWavelengthNm, a.EndWavelengthNm),
                    "analyticalWavelengthNm", "定量波长必须在采集范围内。");
                break;
            case WavelengthProgramMethodConfiguration program:
                CheckWavelengths(program.Wavelengths);
                break;
            case WavelengthQuantMethodConfiguration quant:
                CheckWavelengths(quant.Wavelengths);
                Check(quant.AnalyticalWavelengthId != Guid.Empty &&
                    quant.Wavelengths?.Any(w => w?.Id == quant.AnalyticalWavelengthId) == true,
                    "analyticalWavelengthId", "定量波长必须引用当前方法的一项离散波长。");
                break;
            case TimeDriveMethodConfiguration time:
                Check(ValidNm(time.WavelengthNm), "wavelengthNm", "波长必须在 190 到 1100 nm 之间。");
                Check(time.DurationSeconds > 0, "durationSeconds", "时长必须大于 0 s。");
                Check(time.IntervalSeconds > 0 && time.IntervalSeconds <= time.DurationSeconds,
                    "intervalSeconds", "采样间隔必须大于 0 s 且不超过总时长。");
                Check(time.ResponseSeconds > 0 && time.ResponseSeconds <= time.IntervalSeconds,
                    "responseSeconds", "响应时间必须大于 0 s 且不超过采样间隔。");
                break;
            case ThermalDenaturationMethodConfiguration thermal:
                Check(ValidNm(thermal.WavelengthNm), "wavelengthNm", "波长必须在 190 到 1100 nm 之间。");
                Check(thermal.Ramp is { Count: > 0, Count: <= 100 }, "ramp", "必须提供 1 到 100 个温度阶段。");
                if (thermal.Ramp is { } ramp)
                {
                    var ids = new HashSet<Guid>();
                    for (var i = 0; i < ramp.Count; i++)
                        Check(ramp[i] is { RampRateCPerMin: > 0, HoldSeconds: null or >= 0 } stage &&
                            stage.Id != Guid.Empty && ids.Add(stage.Id), $"ramp[{i}]", "温度阶段必须有独立标识、正速率和非负保温时间。");
                }
                break;
        }

        return new(issues.Count == 0, null, null, issues);
    }
}
