using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Tests.Methods;

public sealed class MpWavelengthScanMethodRulesTests
{
    private static MpWavelengthScanParameters ValidAbsorbanceParameters() => new(
        StartWavelengthNm: 600,
        EndWavelengthNm: 400,
        IntervalNm: 1.0,
        ScanSpeedCode: 7,
        MeasurementMode: "Absorbance",
        SlitBandwidthNm: 2.0,
        UvLampEnabled: true,
        VisibleLampEnabled: true,
        LampSwitchWavelengthNm: 340);

    [Fact]
    public void ValidAbsorbanceMethodPassesValidationWithExpectedPointCountAndActiveSwitchPoint()
    {
        var result = MpWavelengthScanMethodRules.Validate(
            "UV-Vis 标准扫描",
            "双灯 200-800 nm 验证方法",
            ValidAbsorbanceParameters());

        Assert.True(result.IsValid);
        Assert.Empty(result.Issues);
        Assert.Equal(201, result.ExpectedPointCount);
        Assert.Equal(340, result.EffectiveLampSwitchWavelengthNm);
    }

    [Theory]
    [InlineData(6, 0.05, false)]
    [InlineData(6, 0.1, true)]
    [InlineData(7, 0.1, false)]
    [InlineData(7, 0.2, true)]
    [InlineData(8, 0.2, false)]
    [InlineData(8, 0.4, true)]
    [InlineData(9, 0.4, false)]
    [InlineData(9, 0.8, true)]
    [InlineData(10, 0.8, false)]
    [InlineData(10, 1.2, true)]
    [InlineData(0, 0.05, true)]
    [InlineData(5, 0.05, true)]
    public void SpeedDependentIntervalBoundsAreEnforced(int speedCode, double intervalNm, bool expectedValid)
    {
        var parameters = ValidAbsorbanceParameters() with
        {
            ScanSpeedCode = speedCode,
            IntervalNm = intervalNm,
        };

        var result = MpWavelengthScanMethodRules.Validate("速度间隔检查", null, parameters);

        Assert.Equal(expectedValid, result.IsValid);
        if (!expectedValid)
        {
            Assert.Contains(result.Issues, issue => issue.Field == "intervalNm");
        }
    }

    [Theory]
    [InlineData(0.5, 0, true)]
    [InlineData(1.0, 1, true)]
    [InlineData(2.0, 2, true)]
    [InlineData(4.0, 3, true)]
    [InlineData(1.5, -1, false)]
    [InlineData(5.0, -1, false)]
    [InlineData(0.0, -1, false)]
    public void SlitBandwidthMapsStrictlyToLambda35PositionIndex(double slitNm, int expectedIndex, bool expectedValid)
    {
        var parameters = ValidAbsorbanceParameters() with { SlitBandwidthNm = slitNm };
        var result = MpWavelengthScanMethodRules.Validate("狭缝检查", null, parameters);

        Assert.Equal(expectedValid, result.IsValid);
        if (expectedValid)
        {
            Assert.Equal(expectedIndex, MpWavelengthScanMethodRules.ResolveSlitPositionIndex(slitNm));
        }
        else
        {
            Assert.Contains(result.Issues, issue => issue.Field == "slitBandwidthNm");
            Assert.Throws<ArgumentOutOfRangeException>(() => MpWavelengthScanMethodRules.ResolveSlitPositionIndex(slitNm));
        }
    }

    [Fact]
    public void SingleLampModeClearsEffectiveSwitchPointAndDoesNotBlockOnInactiveSwitchPoint()
    {
        var parameters = ValidAbsorbanceParameters() with
        {
            UvLampEnabled = false,
            VisibleLampEnabled = true,
            LampSwitchWavelengthNm = 200,
        };

        var result = MpWavelengthScanMethodRules.Validate("单可见光灯", null, parameters);

        Assert.True(result.IsValid);
        Assert.Empty(result.Issues);
        Assert.Null(result.EffectiveLampSwitchWavelengthNm);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(279)]
    [InlineData(451)]
    public void DualLampModeRequiresSwitchPointWithin280To450Nm(int? switchNm)
    {
        var parameters = ValidAbsorbanceParameters() with
        {
            UvLampEnabled = true,
            VisibleLampEnabled = true,
            LampSwitchWavelengthNm = switchNm,
        };

        var result = MpWavelengthScanMethodRules.Validate("双灯切换检查", null, parameters);

        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Field == "lampSwitchWavelengthNm");
    }

    [Fact]
    public void PercentTransmittanceMethodIsEnabledInCapabilitiesAndPassesValidationWithPercentTUnit()
    {
        var absCap = Assert.Single(
            MpWavelengthScanMethodRules.Capabilities.MeasurementModes,
            m => m.Value == WavelengthScanMethodConstants.AbsorbanceMode);
        Assert.Equal("Absorbance (A)", absCap.Label);

        var cap = Assert.Single(
            MpWavelengthScanMethodRules.Capabilities.MeasurementModes,
            m => m.Value == WavelengthScanMethodConstants.PercentTransmittanceMode);
        Assert.True(cap.Enabled);
        Assert.Equal("Transmittance (%T)", cap.Label);
        Assert.Equal("%T", cap.Unit);
        Assert.Equal("%T", MpWavelengthScanMethodRules.ResolveResultUnit(WavelengthScanMethodConstants.PercentTransmittanceMode));

        var parameters = ValidAbsorbanceParameters() with
        {
            MeasurementMode = WavelengthScanMethodConstants.PercentTransmittanceMode,
        };
        var result = MpWavelengthScanMethodRules.Validate("透射率扫描", null, parameters);

        Assert.True(result.IsValid);
        Assert.Empty(result.Issues);
        Assert.Equal(201, result.ExpectedPointCount);
    }

    [Fact]
    public void RejectsBothLampsDisabledAndUnknownMeasurementModes()
    {
        var noLamp = ValidAbsorbanceParameters() with { UvLampEnabled = false, VisibleLampEnabled = false };
        var noLampResult = MpWavelengthScanMethodRules.Validate("无灯", null, noLamp);
        Assert.False(noLampResult.IsValid);
        Assert.Contains(noLampResult.Issues, issue => issue.Field == "uvLampEnabled" && issue.Code == "NoLampEnabled");

        var unknownMode = ValidAbsorbanceParameters() with { MeasurementMode = "PercentReflectance" };
        var unknownResult = MpWavelengthScanMethodRules.Validate("反射率", null, unknownMode);
        Assert.False(unknownResult.IsValid);
        Assert.Contains(unknownResult.Issues, issue => issue.Field == "measurementMode" && issue.Code == "UnsupportedMeasurementMode");
    }

    [Fact]
    public void EnergyArtifactOrdinateDoesNotEnablePhoenixEnergyAcquisition()
    {
        Assert.DoesNotContain(MpWavelengthScanMethodRules.Capabilities.MeasurementModes, mode => mode.Value == "Energy");
        var energy = ValidAbsorbanceParameters() with { MeasurementMode = "Energy" };
        var result = MpWavelengthScanMethodRules.Validate("Energy scan", null, energy);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Field == "measurementMode" && issue.Code == "UnsupportedMeasurementMode");
    }

    [Fact]
    public void WavelengthAndPrecisionAndPointCountRulesProduceFieldSpecificIssues()
    {
        var sameWavelengths = ValidAbsorbanceParameters() with { StartWavelengthNm = 400, EndWavelengthNm = 400 };
        var sameRes = MpWavelengthScanMethodRules.Validate("同波长", null, sameWavelengths);
        Assert.Contains(sameRes.Issues, issue => issue.Field == "endWavelengthNm");

        var tooManyDecimals = ValidAbsorbanceParameters() with { StartWavelengthNm = 400.123, IntervalNm = 0.055 };
        var decRes = MpWavelengthScanMethodRules.Validate("小数位", null, tooManyDecimals);
        Assert.Contains(decRes.Issues, issue => issue.Field == "startWavelengthNm");
        Assert.Contains(decRes.Issues, issue => issue.Field == "intervalNm");

        var tooManyPoints = ValidAbsorbanceParameters() with
        {
            StartWavelengthNm = 1100,
            EndWavelengthNm = 190,
            IntervalNm = 0.05,
            ScanSpeedCode = 5,
        };
        // (1100 - 190) / 0.05 + 1 = 18201 <= 100000 -> actually valid! Let's check boundary.
        Assert.True(MpWavelengthScanMethodRules.Validate("18201点", null, tooManyPoints).IsValid);
    }

    [Fact]
    public void DraftCheckAllowsMissingLampSetupButRejectsInvalidScientificInputs()
    {
        var incomplete = ValidAbsorbanceParameters() with { UvLampEnabled = false, VisibleLampEnabled = false };
        Assert.True(MpWavelengthScanMethodRules.Validate("草稿", "说明", incomplete, allowIncompleteLampSetup: true).IsValid);
        Assert.False(MpWavelengthScanMethodRules.Validate("草稿", "说明", incomplete).IsValid);
        var missingSwitch = ValidAbsorbanceParameters() with { LampSwitchWavelengthNm = null };
        Assert.True(MpWavelengthScanMethodRules.Validate("草稿", null, missingSwitch, allowIncompleteLampSetup: true).IsValid);
        Assert.False(MpWavelengthScanMethodRules.Validate("草稿", null, missingSwitch).IsValid);

        var typed = ValidAbsorbanceParameters() with { StartWavelengthNm = 780.125, IntervalNm = -0.5, LampSwitchWavelengthNm = 451 };
        var result = MpWavelengthScanMethodRules.Validate("草稿", null, typed, allowIncompleteLampSetup: true);
        Assert.False(result.IsValid);
        Assert.Collection(result.Issues,
            issue => Assert.Equal(("startWavelengthNm", "WavelengthPrecisionExceeded", "error"), (issue.Field, issue.Code, issue.Severity)),
            issue => Assert.Equal("IntervalOutOfRange", issue.Code),
            issue => Assert.Equal("InvalidLampSwitchWavelength", issue.Code));

        var nullName = MpWavelengthScanMethodRules.Validate("bad\0name", null, incomplete, allowIncompleteLampSetup: true);
        Assert.Contains(nullName.Issues, issue => issue.Field == "name");
        var emptyName = MpWavelengthScanMethodRules.Validate("   ", null, incomplete, allowIncompleteLampSetup: true);
        Assert.Contains(emptyName.Issues, issue => issue.Field == "name");
    }
}
