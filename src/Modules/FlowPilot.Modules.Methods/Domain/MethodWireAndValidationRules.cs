using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodWireAndValidationRules
{
    public static readonly MethodValidationIssue PeakThresholdPairClientIssue = new(
        "configuration.processing",
        MethodPeakThresholdPair.ClientUnsupportedCode,
        MethodPeakThresholdPair.ClientUnsupportedMessage);

    public static readonly MethodValidationIssue InvalidInstrumentTierIssue = new(
        "instrumentTier",
        "InvalidInstrumentTier",
        "仪器档次与型号不匹配。");

    public static Lambda35PeakCapabilities GetLambda35PeakCapabilities() =>
        MpWavelengthScanMethodRules.Capabilities with
        {
            LinearCellChangerSlotCounts = MethodAccessoryRules.CellCounts(MethodConfigurationRules.ScanModel),
            ReferenceAutoSampler = MethodAutoSamplerRules.GetCapability(MethodConfigurationRules.ScanModel),
            ReferenceFluidics = MethodFluidicRules.GetCapability(MethodConfigurationRules.ScanModel),
            QuantDissolvedSolidPreparationVersion = 1,
            QuantDissolvedAndDilutionPreparationVersion = 1,
            QuantDissolvedSolidCloneVersion = 1,
            QuantDissolvedAndDilutionCloneVersion = 1,
            QuantPreparedSampleSaveAsVersion = 1,
            QuantPreparedCalibrationSaveAsVersion = 2,
            QuantManualConcentrationCopyVersion = 1,
            QuantManualDormantCopyVersion = 1,
            QuantManualDormantScanSampleSaveAsVersion = 1,
            QuantPreparedSampleTextEditsVersion = 1,
            QuantPreparedSampleDisplayEditsVersion = 1,
            WaveDormantBaselineEditsVersion = 1,
            WaveDormantAnalyticalEditsVersion = 1,
            QuantPreparedQuantFieldsSaveAsVersion = 3,
            QuantPreparedCompositionSaveAsVersion = 4,
            QuantPreparedStandardControlSaveAsVersion = 5,
            QuantPreparedWorkingCopySaveAsVersion = 6,
            QuantPreparedWorkingCopySettingsVersion = 1,
            QuantPreparedCalibrationAppendVersion = 1,
            QuantPreparedWaveAnalysisVersion = 1,
            QuantManualDormantAnalyteSaveAsVersion = 1,
            QuantPreparedWaveAnalysisTransitionsVersion = 1,
            QuantManualDormantSampleOpticsSaveAsVersion = 1,
        };

    public static ReferenceScanProfile? GetReferenceScanProfile(string instrumentModel) =>
        ReferenceScanRules.GetProfile(instrumentModel) is { } profile
            ? profile with
            {
                LinearCellChangerSlotCounts = MethodAccessoryRules.CellCounts(instrumentModel),
                ReferenceTemperature = MethodPeltierRules.GetCapability(instrumentModel),
                ReferenceAutoSampler = MethodAutoSamplerRules.GetCapability(instrumentModel),
                ReferenceFluidics = MethodFluidicRules.GetCapability(instrumentModel),
            }
            : null;

    public static WavelengthScanMethodDetail ProjectDecimalWire(WavelengthScanMethodDetail detail)
    {
        detail = WavelengthDecimalWire.Project(detail);
        detail = TimeDriveDecimalWire.Project(detail);
        detail = ScanningQuantDecimalWire.Project(detail);
        detail = ThermalDecimalWire.Project(detail);
        detail = SipperDecimalWire.Project(detail);
        detail = AutoSamplerDecimalWire.Project(detail);
        return PeltierDecimalWire.Project(detail);
    }

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) ReadDecimalWire(
        MethodConfiguration configuration,
        IReadOnlyList<MethodWavelengthDecimalText>? wavelengths,
        IReadOnlyList<MethodTimeDriveDecimalText>? timeDrive,
        ScanningQuantDecimalText? scanningQuant,
        ThermalDecimalText? thermal,
        SipperDecimalText? sipper,
        AutoSamplerDecimalText? sampler,
        PeltierDecimalText? peltier)
    {
        var (normalized, issue) = WavelengthDecimalWire.Read(configuration, wavelengths);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = TimeDriveDecimalWire.Read(normalized, timeDrive);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = ScanningQuantDecimalWire.Read(normalized, scanningQuant);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = ThermalDecimalWire.Read(normalized, thermal);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = SipperDecimalWire.Read(normalized, sipper);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = AutoSamplerDecimalWire.Read(normalized, sampler);
        return issue is null ? PeltierDecimalWire.Read(normalized, peltier) : (normalized, issue);
    }

    public static MethodValidationResult ValidateDraft(
        ValidateMethodDraftRequest request,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Configuration is { SampleTemplate: { } template } &&
            MethodSamplePreparationRules.ClientIssue(template, preparationSupport) is { } unsupported)
            return new(false, null, null, [unsupported]);
        var (configuration, precisionIssue) = ReadDecimalWire(
            request.Configuration,
            request.WavelengthDecimalText,
            request.TimeDriveDecimalText,
            request.ScanningQuantDecimalText,
            request.ThermalDecimalText,
            request.SipperDecimalText,
            request.AutoSamplerDecimalText,
            request.PeltierDecimalText);
        if (!allowPeakThresholdPair && configuration is { } submitted && MethodPeakThresholdPair.HasAny(submitted.Processing))
            return new(false, null, null, [PeakThresholdPairClientIssue]);
        return precisionIssue is null
            ? MethodConfigurationRules.Validate(request.Name?.Trim(), request.Description?.Trim(), configuration)
            : new(false, null, null, [precisionIssue]);
    }

    public static MethodValidationIssue? ValidateCatalogInstrumentTier(
        MethodConfiguration? configuration,
        string instrumentTier,
        IReadOnlyList<MethodInstrumentProduct>? catalog)
    {
        if (configuration is not null && catalog is not null &&
            catalog.Any(p => p.Model == configuration.InstrumentModel && p.Tier != instrumentTier))
        {
            return InvalidInstrumentTierIssue;
        }

        return null;
    }

    public static MethodValidationIssue? ValidateSupportedInstrumentTier(string instrumentTier) =>
        instrumentTier != "mid-range" ? InvalidInstrumentTierIssue : null;

    public static decimal? ResolveEffectiveLampSwitchWavelengthNm(MethodConfiguration configuration) =>
        configuration switch
        {
            ScanMethodConfiguration { Acquisition: { } scan } => MpWavelengthScanMethodRules.ResolveEffectiveLampSwitchWavelengthNm(scan),
            ScanMethodConfiguration { ReferenceAcquisition: { } scan } => ReferenceScanRules.EffectiveLampSwitch(scan),
            ScanningQuantMethodConfiguration quant => MethodOpticsRules.EffectiveLampSwitch(quant.Optics),
            WavelengthProgramMethodConfiguration program => MethodOpticsRules.EffectiveLampSwitch(program.Optics),
            WavelengthQuantMethodConfiguration quant => MethodOpticsRules.EffectiveLampSwitch(quant.Optics),
            TimeDriveMethodConfiguration time => MethodOpticsRules.EffectiveLampSwitch(time.Optics),
            ThermalDenaturationMethodConfiguration thermal => MethodOpticsRules.EffectiveLampSwitch(thermal.Optics),
            _ => null,
        };

    public static MethodConfiguration WithProcessing(MethodConfiguration configuration) =>
        configuration with { Processing = configuration.Processing ?? new([], []) };
}
