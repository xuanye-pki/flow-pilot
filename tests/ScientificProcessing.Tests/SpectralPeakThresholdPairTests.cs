using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Domain;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class SpectralPeakThresholdPairTests
{
    private static readonly ISpectralFilterPreview SpectralFilterPreview = new SpectralFilterPreviewService();
    private static readonly SpectralPreviewPoint[] Absorbance =
        new[] { .2, .4, .75, .3, .02, .2, .7, .4, .2 }.Select((y, i) => new SpectralPreviewPoint(200 + i, y)).ToArray();

    [Fact]
    public void PairUsesActualOrdinateAtPeakStepAndLeavesRawAndDormantLegacyUntouched()
    {
        var raw = Absorbance.ToArray();
        var toTransmittance = Step("ConvertY", new() { ["unit"] = "%T" });
        var peak = Step("PeakTable", new()
        {
            ["start"] = "200",
            ["end"] = "208",
            ["threshold"] = "9.00000000000000000001",
            ["thresholdA"] = ".72",
            ["thresholdT"] = "98",
            ["refinePosition"] = "false",
        });

        var absorption = Preview(Absorbance, "A", [peak, toTransmittance]);
        Assert.Null(absorption.Issue);
        var aPeak = Assert.IsType<SpectralPreviewPeakTable>(absorption.PeakTable);
        Assert.Equal("A", aPeak.Basis.YUnit);
        Assert.Equal(peak.Id, aPeak.StepId);
        Assert.Equal(new SpectralPreviewPeakRow(202, .75, "Peak", "CurrentGridPoint"), Assert.Single(aPeak.Rows));
        Assert.False(aPeak.CanHighlight);
        Assert.Equal("%T", absorption.TransformOutput!.YUnit);

        var converted = Preview(Absorbance, "A", [toTransmittance, peak]);
        Assert.Null(converted.Issue);
        var tPeak = Assert.IsType<SpectralPreviewPeakTable>(converted.PeakTable);
        Assert.Equal("%T", tPeak.Basis.YUnit);
        Assert.Empty(tPeak.Rows);
        Assert.True(tPeak.CanHighlight);

        // The same recorded %T values and pair select the opposite local maximum from the A trace.
        var lowerT = peak with { Parameters = new Dictionary<string, string>(peak.Parameters) { ["thresholdT"] = "95" } };
        var nativeT = Preview(converted.Output!, "%T", [lowerT]);
        Assert.Null(nativeT.Issue);
        var nativePeak = Assert.IsType<SpectralPreviewPeakTable>(nativeT.PeakTable);
        Assert.Equal("%T", nativePeak.Basis.YUnit);
        var tRow = Assert.Single(nativePeak.Rows);
        Assert.Equal(204, tRow.X);
        Assert.Equal(100 * Math.Pow(10, -.02), tRow.Y);
        Assert.Equal(95.49926, Math.Round(tRow.Y, 5));
        Assert.Equal(.75, aPeak.Rows[0].Y);
        Assert.Equal(raw, Absorbance);
        Assert.Equal("9.00000000000000000001", peak.Parameters["threshold"]);
    }

    [Theory]
    [InlineData(null, "1", "thresholdA")]
    [InlineData(".1", null, "thresholdT")]
    [InlineData(".1", "", "thresholdT")]
    [InlineData("NaN", "1", "thresholdA")]
    [InlineData(".1", "Infinity", "thresholdT")]
    [InlineData(".1", "1\0", "thresholdT")]
    [InlineData(".1", "1,000", "thresholdT")]
    [InlineData("0.00000999999999999999999999999999999", "1", "thresholdA")]
    [InlineData("10.000000000000000000000000000001", "1", "thresholdA")]
    [InlineData(".1", "1.000000000000000000000000000001e2", "thresholdT")]
    [InlineData(".1", "0", "thresholdT")]
    [InlineData(".1", "-1", "thresholdT")]
    public void IncompleteOrInvalidPairDoesNotUseLegacyEvenWhenTheInvalidValueIsDormant(
        string? thresholdA, string? thresholdT, string invalidKey)
    {
        var parameters = new Dictionary<string, string> { ["threshold"] = ".1" };
        if (thresholdA is not null) parameters["thresholdA"] = thresholdA;
        if (thresholdT is not null) parameters["thresholdT"] = thresholdT;
        var peak = Step("PeakTable", parameters);
        foreach (var candidate in new[] { peak, peak with { Enabled = false } })
        {
            var refused = Preview(Absorbance, "A", [candidate]);
            Assert.Null(refused.Output);
            Assert.Null(refused.PeakTable);
            Assert.Equal("PreviewInvalidPeakTableParameter", refused.Issue?.Code);
            Assert.Equal(candidate.Id, refused.Issue?.StepId);
            Assert.Contains(invalidKey, refused.Issue!.Message);
        }
    }

    [Theory]
    [InlineData("1E-5", "+100.00")]
    [InlineData("10.0000", ".00001")]
    public void ExactInclusiveBoundsAndAllFifteenSupportedFieldsAreAdmitted(string thresholdA, string thresholdT)
    {
        var all = new Dictionary<string, string>
        {
            ["threshold"] = ".1", ["thresholdA"] = thresholdA, ["thresholdT"] = thresholdT,
            ["start"] = "200", ["end"] = "208", ["peaks"] = "true", ["bases"] = "false",
            ["refinePosition"] = "false", ["topCount"] = "10", ["xDecimals"] = "2", ["yDecimals"] = "4",
            ["xPrecisionMode"] = "SignificantFigure", ["yPrecisionMode"] = "DecimalPlace",
            ["xSignificantFigures"] = "6", ["ySignificantFigures"] = "5",
        };
        var peak = Step("PeakTable", all);
        var result = Preview(Absorbance, "A", [peak]);
        Assert.Null(result.Issue);
        Assert.Equal(6, result.PeakTable!.XSignificantFigures);
        Assert.Null(result.PeakTable.YSignificantFigures);
        Assert.Equal(4, result.PeakTable.YDecimals);

        var exceeded = Step("PeakTable", new(all) { ["notSupported"] = "0" });
        Assert.Equal("PreviewInvalidParameter", Preview(Absorbance, "A", [exceeded]).Issue?.Code);
    }

    [Fact]
    public void PublicPathRejectsPairEvenWhenDisabledOrAfterTheSelectedStepButKeepsLegacyPath()
    {
        var legacy = Step("PeakTable", new()
        {
            ["start"] = "200", ["end"] = "208", ["threshold"] = ".72", ["refinePosition"] = "false",
        });
        var normal = Public([legacy]);
        Assert.Equal(13, ISpectralFilterPreview.MaxParameters("PeakTable"));
        Assert.Null(normal.Issue);
        Assert.Equal(new SpectralPreviewPeakRow(202, .75, "Peak", "CurrentGridPoint"), Assert.Single(normal.PeakTable!.Rows));
        Assert.Equal(normal.PeakTable.Rows.ToArray(), Preview(Absorbance, "A", [legacy]).PeakTable!.Rows.ToArray());

        var peak = legacy with { Parameters = new Dictionary<string, string>(legacy.Parameters) { ["thresholdA"] = ".73", ["thresholdT"] = "80" } };
        var identity = Step("ConvertY", new() { ["unit"] = "A" });
        var wrongType = Step("ConvertY", new() { ["unit"] = "A", ["thresholdA"] = ".73", ["thresholdT"] = "80" }) with { Enabled = false };
        foreach (var refused in new[]
        {
            Public([peak]), Public([peak with { Enabled = false }]), Public([identity, peak], identity.Id),
            Preview(Absorbance, "A", [wrongType]),
        })
        {
            Assert.Equal("PreviewInvalidParameter", refused.Issue?.Code);
            Assert.Null(refused.Output);
            Assert.Null(refused.PeakTable);
        }

        static SpectralPreviewResult Public(SpectralPreviewStep[] steps, Guid? through = null) =>
            SpectralFilterPreview.Calculate(Absorbance, steps, through, xUnit: "nm", yUnit: "A", verifiedDatasetName: "Spectrum");
    }

    [Fact]
    public void PairNeedsNoLegacyThresholdAndCannotInferAnUnsupportedOrdinateOrRunAnInactiveStep()
    {
        var step = Step("PeakTable", new()
        {
            ["start"] = "200", ["end"] = "208", ["thresholdA"] = ".72", ["thresholdT"] = "98",
        });
        Assert.Single(Preview(Absorbance, "A", [step]).PeakTable!.Rows);
        var invalidUnits = Preview(Absorbance, "%R", [step]);
        Assert.Equal("PreviewUnsupportedTransformSource", invalidUnits.Issue?.Code);
        Assert.Null(invalidUnits.PeakTable);

        var inactive = Preview(Absorbance, "A", [step with { Enabled = false }]);
        Assert.Null(inactive.Issue);
        Assert.Null(inactive.PeakTable);
        Assert.Equal(Absorbance, inactive.Output!.ToArray());
    }

    private static SpectralPreviewStep Step(string type, Dictionary<string, string> parameters) =>
        new(Guid.NewGuid(), type, true, [], parameters);

    private static SpectralPreviewResult Preview(IReadOnlyList<SpectralPreviewPoint> input, string ordinate,
        SpectralPreviewStep[] steps) =>
        SpectralFilters.Preview(input, steps, null, default, "nm", ordinate, null, "Spectrum", allowPeakThresholdPair: true);
}
