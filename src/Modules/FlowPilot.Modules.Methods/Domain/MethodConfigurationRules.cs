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
        } scan && (scan.Cycles is null or { Count: 1 }) && !MethodAccessoryRules.HasActiveSampleHandling(configuration)
            && !MethodPeltierRules.HasActiveTemperature(configuration)
            && !MethodFluidicRules.HasActiveFluidics(configuration);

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
        if (configuration.InstrumentModel is not ("Lambda 365+" or "Lambda 365" or ScanModel))
            issues.Add(new("configuration.instrumentModel", "UnknownInstrumentModel", "不支持此仪器型号。"));
        if (configuration is ThermalDenaturationMethodConfiguration thermalConfiguration &&
            !MethodThermalRampRules.SupportsOfflineConfiguration(thermalConfiguration.InstrumentModel))
            issues.Add(new("configuration.methodType", "ThermalDenaturationUnavailable", "Lambda 35 Peak 不支持热变性。"));

        if (issues.Count > 0)
            return new(false, null, null, issues);

        MethodAccessoryRules.Validate(configuration, issues);
        MethodPeltierRules.Validate(configuration, issues);
        MethodFluidicRules.Validate(configuration, issues);
        var preparedConcentrations = MethodSamplePreparationRules.EffectiveConcentrations(configuration, issues);
        MethodSampleTemplateRules.Validate(configuration, issues, draftOnly);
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
            MethodDraftMetadataRules.Validate(scan, mode, issues);
            var cyclesValid = ScanCycleRules.Validate(scan.Cycles, issues);
            var combined = issues.Count == 0 ? result : result with { IsValid = false, Issues = [.. result.Issues, .. issues] };
            return combined with { ScanPreview = ScanCycleRules.Estimate(scan, combined, cyclesValid) };
        }

        var optics = configuration switch
        {
            ScanningQuantMethodConfiguration q => q.Optics,
            WavelengthProgramMethodConfiguration p => p.Optics,
            WavelengthQuantMethodConfiguration q => q.Optics,
            TimeDriveMethodConfiguration t => t.Optics,
            ThermalDenaturationMethodConfiguration th => th.Optics,
            _ => null,
        };
        MethodOpticsRules.Validate(optics, configuration.InstrumentModel, draftOnly, issues);
        var opticsMode = optics?.MeasurementMode;
        if (opticsMode is "E1" or "E2")
        {
            if (configuration.Use100Baseline)
                issues.Add(new("use100Baseline", "BaselineUnavailableInEnergyMode", "E1/E2 模式不支持 100%T / 0A 基线。"));
            if (configuration.Use0Baseline)
                issues.Add(new("use0Baseline", "BaselineUnavailableInEnergyMode", "E1/E2 模式不支持 0%T 基线。"));
        }
        MethodDraftMetadataRules.Validate(configuration, scanMeasurementMode: opticsMode, issues);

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
            // All three supported models at the pinned reference share this discrete range.
            // Duplicate numeric values with distinct IDs are permitted; batch entry skips duplicates.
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

        MethodCalibrationSettings? calibration = null;
        MethodScanPreview? scanPreview = null;
        switch (configuration)
        {
            case ScanningQuantMethodConfiguration quant:
                ScanningQuantRules.Validate(quant, issues);
                var quantCyclesValid = ScanCycleRules.Validate(quant.Cycles, issues);
                scanPreview = ScanCycleRules.EstimateScanningQuant(quant, quantCyclesValid, issues);
                calibration = quant.Calibration;
                break;
            case WavelengthProgramMethodConfiguration program:
                CheckWavelengths(program.Wavelengths);
                ScanCycleRules.Validate(program.Cycles, issues);
                break;
            case WavelengthQuantMethodConfiguration quant:
                CheckWavelengths(quant.Wavelengths);
                WavelengthQuantRules.Validate(quant, issues);
                ScanCycleRules.Validate(quant.Cycles, issues);
                calibration = quant.Calibration;
                break;
            case TimeDriveMethodConfiguration time:
                var count = TimeDriveRules.Validate(time, issues);
                return new(issues.Count == 0, count, MethodOpticsRules.EffectiveLampSwitch(time.Optics), issues);
            case ThermalDenaturationMethodConfiguration thermal:
                if (thermal.Wavelengths is not null)
                {
                    CheckWavelengths(thermal.Wavelengths);
                    if (thermal.Wavelengths.Count > 0 && thermal.Wavelengths[0] is { } first && thermal.WavelengthNm != first.WavelengthNm)
                        Check(false, "wavelengthNm", "热变性主波长必须与首个波长一致。");
                }
                else
                {
                    Check(ValidNm(thermal.WavelengthNm), "wavelengthNm", "波长必须在 190 到 1100 nm 之间。");
                }
                MethodThermalRampRules.Validate(thermal.Ramp, issues);
                break;
        }

        var effectiveLampSwitch = MethodOpticsRules.EffectiveLampSwitch(optics);
        if (calibration is not null)
        {
            var standards = configuration.SampleTemplate?.Rows?.Where(row => row is { Type: "Standard" }).ToArray() ?? [];
            MethodCalibrationRules.Validate(calibration, standards, issues);
            if (issues.Count == 0 && !draftOnly)
                return new(true, null, effectiveLampSwitch, issues,
                    ScanPreview: scanPreview,
                    CalibrationPreview: MethodCalibrationRules.Preview(calibration, standards, preparedConcentrations),
                    EffectiveSampleConcentrations: MethodSamplePreparationRules.Project(preparedConcentrations));
        }

        return new(issues.Count == 0, null, effectiveLampSwitch, issues,
            ScanPreview: scanPreview,
            EffectiveSampleConcentrations: !draftOnly ? MethodSamplePreparationRules.Project(preparedConcentrations) : null);
    }
}
