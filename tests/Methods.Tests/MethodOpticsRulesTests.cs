using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodOpticsRulesTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("Lambda 35 Peak", 2, 340, true)]
    [InlineData("Lambda 35 Peak", 2, 280, true)]
    [InlineData("Lambda 35 Peak", 2, 450, true)]
    [InlineData("Lambda 35 Peak", 2, 319.5, false)]
    [InlineData("Lambda 35 Peak", 5, 340, false)]
    [InlineData("Lambda 365", 1, 319.2, true)]
    [InlineData("Lambda 365+", 20, 290, true)]
    [InlineData("Lambda 365+", 0.5, 370, true)]
    [InlineData("Lambda 365+", 1, 319.25, false)]
    [InlineData("Lambda 365+", 4, 319.2, false)]
    public void ValidatesOpticsByInstrumentModel(string model, decimal slit, decimal lampSwitch, bool expectedValid)
    {
        var method = new WavelengthProgramMethodConfiguration(1, model, [new(Guid.NewGuid(), 260)])
        {
            Optics = new("Absorbance", slit, true, true, lampSwitch),
        };

        var result = MethodConfigurationRules.Validate("Optics test", null, method);
        Assert.Equal(expectedValid, result.IsValid);
        if (expectedValid)
            Assert.Equal(lampSwitch, result.EffectiveLampSwitchWavelengthNm);
    }

    [Fact]
    public void BlocksBaselinesInEnergyModeAndValidatesBaselineCorrectionAcrossNonScanTypes()
    {
        var program = new WavelengthProgramMethodConfiguration(1, "Lambda 365+", [new(Guid.NewGuid(), 260)])
        {
            Optics = new("E1", 1, true, true, 319.2m),
            Use100Baseline = true,
            Use0Baseline = true,
            BaselineCorrection = new("AlwaysTaskStart", NeverExpire: false, ExpireUnit: "hours", ExpireTime: null),
        };

        var energyResult = MethodConfigurationRules.Validate("Energy program", null, program);
        Assert.False(energyResult.IsValid);
        Assert.Contains(energyResult.Issues, i => i.Field == "use100Baseline" && i.Code == "BaselineUnavailableInEnergyMode");
        Assert.Contains(energyResult.Issues, i => i.Field == "use0Baseline" && i.Code == "BaselineUnavailableInEnergyMode");
        Assert.DoesNotContain(energyResult.Issues, i => i.Code == "MissingBaselineExpireTime");

        var missingExpire = program with
        {
            Optics = program.Optics! with { MeasurementMode = "Absorbance" },
            Use100Baseline = false,
            Use0Baseline = false,
        };
        var missingResult = MethodConfigurationRules.Validate("Program", null, missingExpire);
        Assert.False(missingResult.IsValid);
        Assert.Contains(missingResult.Issues, i => i.Field == "configuration.baselineCorrection.expireTime" && i.Code == "MissingBaselineExpireTime");
    }

    [Fact]
    public void SupportsCyclesOnQuantAndProgramAndRejectsCyclesOnTimeDriveAndThermal()
    {
        var cycles = new ScanCycleSettings(3, "Timed", 40, "s");
        var scanningQuant = new ScanningQuantMethodConfiguration(
            1, "Lambda 365+", new(200, 400, 1, 480), 260)
        {
            Optics = new("Absorbance", 1, true, true, 319.2m),
            Cycles = cycles,
        };
        var sqResult = MethodConfigurationRules.Validate("SQ", null, scanningQuant);
        Assert.True(sqResult.IsValid);
        var preview = Assert.IsType<MethodScanPreview>(sqResult.ScanPreview);
        Assert.Equal(201, preview.PointsPerScan);
        Assert.Equal(25, preview.ScanSeconds);
        Assert.Equal(105, preview.TotalSeconds);
        Assert.False(preview.TotalIsLowerBound);
        Assert.Equal(319.2m, preview.LampSwitchWavelengthNm);
        Assert.False(MethodConfigurationRules.IsExecutableScan(scanningQuant));

        var program = new WavelengthProgramMethodConfiguration(1, "Lambda 365+", [new(Guid.NewGuid(), 260)])
        {
            Cycles = new(2, "Timed", 0.5, "s"),
        };
        var programResult = MethodConfigurationRules.Validate("WP", null, program);
        Assert.False(programResult.IsValid);
        Assert.Contains(programResult.Issues, i => i.Field == "configuration.cycles.interval");

        var waveId = Guid.NewGuid();
        var waveQuant = new WavelengthQuantMethodConfiguration(
            1, "Lambda 365+", [new(waveId, 260)], waveId) { Cycles = cycles };
        Assert.True(MethodConfigurationRules.Validate("WQ", null, waveQuant).IsValid);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodConfiguration>(
            """{"methodType":"TimeDrive","schemaVersion":1,"instrumentModel":"Lambda 365+","wavelengthNm":340,"durationSeconds":60,"intervalSeconds":1,"responseSeconds":0.5,"cycles":{"count":2,"mode":"Immediate"}}""",
            WebJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodConfiguration>(
            """{"methodType":"ThermalDenaturation","schemaVersion":1,"instrumentModel":"Lambda 365+","wavelengthNm":260,"ramp":[],"cycles":{"count":2,"mode":"Immediate"}}""",
            WebJson));
    }

    [Fact]
    public void ValidatesThermalMultiWavelengthAndDecimalWireAndKeepsLegacyOmitted()
    {
        var w1 = new MethodWavelength(Guid.NewGuid(), 260.125m);
        var w2 = new MethodWavelength(Guid.NewGuid(), 280.5m);
        var stage = new MethodThermalRampStage(Guid.NewGuid(), 95, 1, 0, 25, 1, 0.2m, 0, 1);

        var legacy = new ThermalDenaturationMethodConfiguration(1, "Lambda 365+", 260.125m, [stage]);
        var legacyJson = JsonSerializer.Serialize<MethodConfiguration>(legacy, WebJson);
        Assert.DoesNotContain("\"wavelengths\"", legacyJson);
        Assert.DoesNotContain("\"optics\"", legacyJson);
        Assert.DoesNotContain("\"use100Baseline\"", legacyJson);
        Assert.DoesNotContain("\"use0Baseline\"", legacyJson);
        Assert.DoesNotContain("\"baselineCorrection\"", legacyJson);
        Assert.True(MethodConfigurationRules.Validate("Legacy", null, legacy).IsValid);

        var multi = legacy with
        {
            Wavelengths = [w1, w2],
            Optics = new("Absorbance", 1, true, true, 319.2m),
        };
        Assert.True(MethodConfigurationRules.Validate("Multi", null, multi).IsValid);

        var mismatch = multi with { WavelengthNm = 280.5m };
        Assert.Contains(
            MethodConfigurationRules.Validate("Mismatch", null, mismatch).Issues,
            i => i.Field == "configuration.wavelengthNm");

        var duplicateId = multi with { Wavelengths = [w1, w2 with { Id = w1.Id }] };
        Assert.Contains(
            MethodConfigurationRules.Validate("Dup", null, duplicateId).Issues,
            i => i.Field == "configuration.wavelengths[1].id");

        var outOfRange = multi with { Wavelengths = [w1, w2 with { WavelengthNm = 1200 }] };
        Assert.Contains(
            MethodConfigurationRules.Validate("Range", null, outOfRange).Issues,
            i => i.Field == "configuration.wavelengths[1].wavelengthNm");

        var projected = ThermalDecimalWire.Project(new(
            Guid.NewGuid(), "m", "t", null, null, 1, multi, null, true, null, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "ThermalDenaturation"));
        Assert.NotNull(projected.ThermalDecimalText?.Wavelengths);
        Assert.Equal(2, projected.ThermalDecimalText!.Wavelengths!.Count);

        var read = ThermalDecimalWire.Read(multi, projected.ThermalDecimalText);
        Assert.Null(read.Issue);
        var badWaveText = projected.ThermalDecimalText with
        {
            Wavelengths = [new(w1.Id, "261"), new(w2.Id, "280.5")],
        };
        Assert.Equal("configuration.wavelengths[0].wavelengthNm", ThermalDecimalWire.Read(multi, badWaveText).Issue?.Field);
    }

    [Fact]
    public void AllowsDuplicateNumericWavelengthsWithDistinctIds()
    {
        var program = new WavelengthProgramMethodConfiguration(1, "Lambda 365+", [
            new(Guid.NewGuid(), 260m),
            new(Guid.NewGuid(), 260m),
        ]);
        Assert.True(MethodConfigurationRules.Validate("Dup values", null, program).IsValid);
    }
}
