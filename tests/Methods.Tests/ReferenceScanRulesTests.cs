using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class ReferenceScanRulesTests
{
    [Theory]
    [InlineData("Lambda 365+")]
    [InlineData("Lambda 365")]
    public void DefaultProfileHasNoProtocolProjectionAndValidOptics(string model)
    {
        var profile = Assert.IsType<ReferenceScanProfile>(ReferenceScanRules.GetProfile(model));
        var method = new ScanMethodConfiguration(1, model, ReferenceAcquisition: profile.Defaults) { Use100Baseline = true };
        var result = MethodConfigurationRules.Validate("Scan", null, method);
        Assert.True(result.IsValid);
        Assert.Equal(201, result.ExpectedPointCount);
        Assert.Equal(319.2m, result.EffectiveLampSwitchWavelengthNm);
        Assert.False(MethodConfigurationRules.IsExecutableScan(method));
    }

    [Fact]
    public void ReferenceProfileEnforcesWavelengthSpeedIntervalSlitAndEffectiveLampBounds()
    {
        Assert.Null(ReferenceScanRules.GetProfile("Lambda 45"));
        var profile = ReferenceScanRules.GetProfile("Lambda 365")!;
        var rejected = new ScanMethodConfiguration(1, "Lambda 45", ReferenceAcquisition: profile.Defaults);
        Assert.Contains(MethodConfigurationRules.Validate("Rejected", null, rejected).Issues,
            issue => issue.Code == "UnknownInstrumentModel");
        var defaults = profile.Defaults;
        var boundary = defaults with { StartWavelengthNm = 190, EndWavelengthNm = 1100, SpeedNmPerMin = 120,
            IntervalNm = 0.1m, LampSwitchWavelengthNm = 290 };
        Assert.True(ReferenceScanRules.Validate(boundary, profile).IsValid);
        Assert.True(ReferenceScanRules.Validate(boundary with { IntervalNm = 1, LampSwitchWavelengthNm = 370 }, profile).IsValid);
        var wrong = defaults with { StartWavelengthNm = 189.99m, EndWavelengthNm = 1100.01m, SpeedNmPerMin = 1919,
            SlitBandwidthNm = 3, LampSwitchWavelengthNm = 319.25m };
        Assert.Equal(new[] { "startWavelengthNm", "endWavelengthNm", "speedNmPerMin", "slitBandwidthNm", "lampSwitchWavelengthNm" },
            ReferenceScanRules.Validate(wrong, profile).Issues.Select(i => i.Field));
        Assert.Contains(ReferenceScanRules.Validate(boundary with { IntervalNm = 0.09m }, profile).Issues, i => i.Field == "intervalNm");
        Assert.Contains(ReferenceScanRules.Validate(boundary with { IntervalNm = 10.01m }, profile).Issues, i => i.Field == "intervalNm");
        var single = boundary with { VisibleLampEnabled = false, LampSwitchWavelengthNm = 405.5m };
        Assert.True(ReferenceScanRules.Validate(single, profile).IsValid);
        Assert.Null(ReferenceScanRules.Validate(single, profile).EffectiveLampSwitchWavelengthNm);
        Assert.Equal(405.5m, single.LampSwitchWavelengthNm);
        Assert.Contains(ReferenceScanRules.Validate(single with { UvLampEnabled = false }, profile).Issues, i => i.Code == "NoLampEnabled");
    }

    [Fact]
    public void NativeAndPhysicalShapesCannotBeMixedOrSwapped()
    {
        var native = MpWavelengthScanMethodRules.DefaultParameters;
        var reference = ReferenceScanRules.GetProfile("Lambda 365+")!.Defaults;
        var wrongConfigurations = new[]
        {
            new ScanMethodConfiguration(1, "Lambda 365+", Acquisition: native),
            new ScanMethodConfiguration(1, "Lambda 35 Peak", ReferenceAcquisition: reference),
            new ScanMethodConfiguration(1, "Lambda 35 Peak", native, reference),
            new ScanMethodConfiguration(1, "Lambda 365+"),
        };
        Assert.All(wrongConfigurations, method =>
        {
            var result = MethodConfigurationRules.Validate("Scan", null, method, draftOnly: true);
            Assert.False(result.IsValid);
            Assert.Equal("InvalidScanProfile", Assert.Single(result.Issues).Code);
            Assert.False(MethodConfigurationRules.IsExecutableScan(method));
        });
    }
}
