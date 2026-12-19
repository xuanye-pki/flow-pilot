using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class ScanCycleRulesTests
{
    private static ScanMethodConfiguration Reference(ScanCycleSettings? cycles = null) =>
        new(1, "Lambda 365+", ReferenceAcquisition: ReferenceScanRules.GetProfile("Lambda 365+")!.Defaults, Cycles: cycles);

    [Theory]
    [InlineData(1, "Immediate", null, null, 25, false)]
    [InlineData(999, "Immediate", null, null, 24975, false)]
    [InlineData(3, "Immediate", 10d, "s", 75, false)]
    [InlineData(3, "Timed", 10d, "s", 75, true)]
    [InlineData(3, "Timed", 25d, "s", 75, true)]
    [InlineData(3, "Timed", 40d, "s", 105, false)]
    [InlineData(3, "Timed", 1d, "min", 145, false)]
    public void EstimateCountsStartIntervalsAndNoDelayAfterLastScan(
        int count, string mode, double? interval, string? unit, double expected, bool lowerBound)
    {
        var result = MethodConfigurationRules.Validate("Sample", null, Reference(new(count, mode, interval, unit)));
        Assert.True(result.IsValid); // An unattainable cadence is a preview lower-bound warning, not invalid optics.
        var preview = Assert.IsType<MethodScanPreview>(result.ScanPreview);
        Assert.Equal(25, preview.ScanSeconds);
        Assert.Equal(201, preview.PointsPerScan);
        Assert.Equal(expected, preview.TotalSeconds);
        Assert.Equal(lowerBound, preview.TotalIsLowerBound);
    }

    [Theory]
    [InlineData(0, "Immediate", null, null, "InvalidCycleCount")]
    [InlineData(1000, "Immediate", null, null, "InvalidCycleCount")]
    [InlineData(2, "Other", null, null, "InvalidCycleMode")]
    [InlineData(2, "Timed", null, "s", "InvalidCycleInterval")]
    [InlineData(2, "Timed", 0.9, "s", "InvalidCycleInterval")]
    [InlineData(2, "Timed", 2d, "h", "InvalidCycleUnit")]
    [InlineData(999, "Timed", 1e308, "min", "InvalidCycleInterval")]
    public void BadCyclesSuppressTotalWithoutInventingInvalidOptics(
        int count, string mode, double? interval, string? unit, string code)
    {
        var result = MethodConfigurationRules.Validate("Sample", null, Reference(new(count, mode, interval, unit)));
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Code == code && issue.Field.StartsWith("configuration.cycles."));
        var preview = Assert.IsType<MethodScanPreview>(result.ScanPreview);
        Assert.Equal(25, preview.ScanSeconds);
        Assert.Null(preview.TotalSeconds);
    }

    [Fact]
    public void BadOpticalRangeHidesPreviewAndLegacyNativeRevisionsRemainSingleScan()
    {
        var reference = Reference(new(3, "Timed", 40, "s"));
        var invalid = reference with { ReferenceAcquisition = reference.ReferenceAcquisition! with { EndWavelengthNm = 195 } };
        var failed = MethodConfigurationRules.Validate("Sample", null, invalid);
        Assert.Null(failed.ExpectedPointCount);
        Assert.Null(failed.ScanPreview);
        var native = new ScanMethodConfiguration(1, "Lambda 35 Peak", Acquisition: MpWavelengthScanMethodRules.DefaultParameters);
        var estimate = Assert.IsType<MethodScanPreview>(MethodConfigurationRules.Validate("Sample", null, native).ScanPreview);
        Assert.Equal(600, estimate.StartWavelengthNm);
        Assert.Equal(400, estimate.EndWavelengthNm);
        Assert.Equal(25, estimate.ScanSeconds);
        Assert.Equal(estimate.ScanSeconds, estimate.TotalSeconds);
        Assert.True(MethodConfigurationRules.IsExecutableScan(native));
        Assert.True(MethodConfigurationRules.IsExecutableScan(native with { Cycles = new(1, "Immediate") }));
        Assert.False(MethodConfigurationRules.IsExecutableScan(native with { Cycles = new(2, "Immediate") }));
    }
}
