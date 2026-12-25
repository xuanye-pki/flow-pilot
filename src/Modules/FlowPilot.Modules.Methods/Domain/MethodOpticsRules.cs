using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodOpticsRules
{
    public static decimal? EffectiveLampSwitch(MethodOpticsSettings? optics) =>
        optics is { UvLampEnabled: true, VisibleLampEnabled: true } ? optics.LampSwitchWavelengthNm : null;

    public static void Validate(
        MethodOpticsSettings? optics,
        string instrumentModel,
        bool draftOnly,
        List<MethodValidationIssue> issues)
    {
        if (optics is null) return;

        const string path = "configuration.optics";
        void Check(bool valid, string field, string code, string message)
        {
            if (!valid) issues.Add(new($"{path}.{field}", code, message));
        }

        if (optics.MeasurementMode is null || optics.MeasurementMode.Contains('\0', StringComparison.Ordinal))
        {
            Check(false, "measurementMode", "UnsupportedMeasurementMode", "请选择有效的测量模式。");
        }
        else
        {
            Check(
                optics.MeasurementMode is
                    WavelengthScanMethodConstants.AbsorbanceMode or
                    WavelengthScanMethodConstants.PercentTransmittanceMode or
                    WavelengthScanMethodConstants.PercentReflectanceMode or
                    "E1" or "E2",
                "measurementMode",
                "UnsupportedMeasurementMode",
                "该仪器型号不支持所选测量模式。");
        }

        if (instrumentModel == MethodConfigurationRules.ScanModel)
        {
            var validSlit = optics.SlitBandwidthNm is 0.5m or 1m or 2m or 4m
                && MpWavelengthScanMethodRules.TryResolveSlitPositionIndex((double)optics.SlitBandwidthNm, out _);
            Check(validSlit, "slitBandwidthNm", "InvalidSlitBandwidth",
                "Lambda 35 Peak 仅支持 0.5、1.0、2.0 或 4.0 nm 狭缝带宽。");
        }
        else if (ReferenceScanRules.GetProfile(instrumentModel) is { } profile)
        {
            Check(profile.Slits.Contains(optics.SlitBandwidthNm),
                "slitBandwidthNm", "InvalidSlitBandwidth", "该仪器型号不支持所选狭缝带宽。");
        }

        var allowIncomplete = draftOnly && instrumentModel == MethodConfigurationRules.ScanModel;
        if (!allowIncomplete && !optics.UvLampEnabled && !optics.VisibleLampEnabled)
        {
            Check(false, "uvLampEnabled", "NoLampEnabled", "至少需启用一盏灯。");
        }

        if (!optics.UvLampEnabled || !optics.VisibleLampEnabled) return;

        if (instrumentModel == MethodConfigurationRules.ScanModel)
        {
            var validSwitch = optics.LampSwitchWavelengthNm is null
                ? allowIncomplete
                : optics.LampSwitchWavelengthNm is >= MpWavelengthScanMethodRules.MinLampSwitchWavelengthNm
                    and <= MpWavelengthScanMethodRules.MaxLampSwitchWavelengthNm
                    && decimal.Truncate(optics.LampSwitchWavelengthNm.Value) == optics.LampSwitchWavelengthNm.Value;
            Check(validSwitch, "lampSwitchWavelengthNm", "InvalidLampSwitchWavelength",
                $"双灯模式的切换波长须为 {MpWavelengthScanMethodRules.MinLampSwitchWavelengthNm}–{MpWavelengthScanMethodRules.MaxLampSwitchWavelengthNm} nm 之间的整数。");
        }
        else if (ReferenceScanRules.GetProfile(instrumentModel) is { } profile)
        {
            Check(
                optics.LampSwitchWavelengthNm is { } nm
                    && nm >= profile.MinLampSwitchWavelengthNm
                    && nm <= profile.MaxLampSwitchWavelengthNm
                    && decimal.Round(nm, 1) == nm,
                "lampSwitchWavelengthNm",
                "InvalidLampSwitchWavelength",
                $"双灯模式的切换波长须为 {profile.MinLampSwitchWavelengthNm}–{profile.MaxLampSwitchWavelengthNm} nm，最多一位小数。");
        }
    }
}
