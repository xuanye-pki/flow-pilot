using System.Globalization;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Domain;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class MethodEquationGeometryTests
{
    [Theory]
    [InlineData("chianti-1")]
    [InlineData("chianti-2")]
    [InlineData("pinot-grigio")]
    [InlineData("pinot-nero")]
    [InlineData("vermentino")]
    public void RepositoryWineReplaySpectraPreserveNativeDescendingGeometry(string sample)
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "wine-analysis", sample + ".csv"));
        Assert.Equal("wavelength_nm,absorbance_reconstructed,absorbance_digitized", lines[0]);
        var points = lines.Skip(1).Select(line =>
        {
            var fields = line.Split(',');
            Assert.Equal(3, fields.Length);
            return new SpectralPreviewPoint(double.Parse(fields[0], CultureInfo.InvariantCulture),
                double.Parse(fields[1], CultureInfo.InvariantCulture));
        }).ToArray();

        AssertGeometry(new("nm", "A", points), 401, 780, 380, 1);
    }

    [Fact]
    public void PinnedIndependentAscendingFixtureAndExactIrregularDescendingPoints()
    {
        // Spectrum UV 95cca4f tests/processing.test.ts:1719–1723, 1758–1762
        // independently expects this geometry via MetaD. These tests do not expose MetaD.
        AssertGeometry(new("nm", "A", [new(250, 2), new(260, 2), new(270, 2)]), 3, 250, 270, 10);
        AssertGeometry(new("nm", "%T", [new(270.000049, 45), new(260.000049, 50), new(251.000049, 52)]),
            3, 270.000049, 251.000049, 10);
    }

    [Fact]
    public void SinglePointKeepsGeometryOtherThanIntervalUndefined()
    {
        var one = new SpectralPreviewReference("nm", "A", [new(280.000049, 0)]);
        Assert.Equal(1d, Evaluate("Npts([curve])", one).Scalar);
        Assert.Equal(280.000049, Evaluate("Start([curve])", one).Scalar);
        Assert.Equal(280.000049, Evaluate("End([curve])", one).Scalar);
        Refuses("Interval([curve])", one, "Invalid", "SpectrumGeometryIntervalUnavailable", 9, 7);
    }

    [Fact]
    public void SourceValidationRefusesInvalidDatasetUnitsIncompleteAndNonmonotonePoints()
    {
        var valid = new SpectralPreviewReference("nm", "A", [new(260, .5), new(270, .6)]);
        Refuses("Npts([curve])", valid, "Invalid", "SpectrumGeometryUnsupportedSource", 5, 7, "Result");
        Refuses("Npts([curve])", valid with { XUnit = "s" }, "Invalid", "SpectrumGeometryUnsupportedSource", 5, 7);
        Refuses("Npts([curve])", valid with { YUnit = "%R" }, "Invalid", "SpectrumGeometryUnsupportedSource", 5, 7);
        foreach (var points in new SpectralPreviewPoint[][]
        {
            [],
            [new(260, null), new(270, .6)],
            [new(260, .5), new(270, double.NaN)],
            [new(260, .5), new(double.PositiveInfinity, .6)],
            [new(260, .5), new(0, .6)],
            Enumerable.Range(0, SpectralFilterPreview.MaxInputPoints + 1).Select(i => new SpectralPreviewPoint(250 + i, .5)).ToArray(),
        })
            Refuses("Npts([curve])", valid with { Points = points }, "Invalid", "SpectrumGeometryInvalidPoints", 5, 7);
        foreach (var points in new SpectralPreviewPoint[][]
        {
            [new(260, .5), new(260, .6)],
            [new(270, .5), new(250, .6), new(260, .4)],
        })
            Refuses("Npts([curve])", valid with { Points = points }, "Invalid", "SpectrumGeometryInvalidAxis", 5, 7);
    }

    [Fact]
    public void SharedParserRejectsUnsupportedSyntaxShapesAndMissingBinding()
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(250, 0), new(252, 1)]);
        Refuses("  End([other])", spectrum, "Pending", "UnboundOperand", 6, 7);
        Refuses("  Start(1)", spectrum, "Invalid", "SpectrumGeometryOperandRequired", 8, 1);
        Refuses("Npts([curve], [curve])", spectrum, "Invalid", "WrongArgumentCount", 0, 4);
        Refuses("Yval([curve], 250)", spectrum, "Unsupported", "SpectrumGeometrySignatureUnavailable", 0, 4);
        Refuses("Npts([curve])+1", spectrum, "Unsupported", "SpectrumGeometrySignatureUnavailable", 13, 1);
        Assert.Equal(MethodEquationPreview.Evaluate("Npts([curve])!", []).Diagnostic, Evaluate("Npts([curve])!", spectrum).Diagnostic);
    }

    [Theory]
    [InlineData("Npts")]
    [InlineData("Start")]
    [InlineData("End")]
    [InlineData("Interval")]
    public void PublicNumericEvaluatorAndCatalogueDoNotAdmitTheInternalGeometry(string name)
    {
        Assert.False(Assert.Single(MethodEquationPreview.Functions, function => function.Name == name).SupportsOfflinePreview);
        var result = MethodEquationPreview.Evaluate($"{name}([curve])", []);
        Assert.Equal("Unsupported", result.State);
        Assert.Equal("FunctionUnavailable", result.Diagnostic!.Code);
    }

    private static EquationPreviewResult Evaluate(string formula, SpectralPreviewReference input, string dataset = "Spectrum") =>
        NumericMethodEquation.EvaluateGeometry(formula, "curve", dataset, input);

    private static void AssertGeometry(SpectralPreviewReference spectrum, int npts, double start, double end, double interval)
    {
        foreach (var (function, expected, unit) in new (string, double, string?)[]
        {
            ("nPTS", npts, null), ("Start", start, "nm"), ("End", end, "nm"), ("Interval", interval, "nm"),
        })
        {
            var result = Evaluate($"{function}([CURVE])", spectrum);
            Assert.Equal("Ready", result.State);
            Assert.Equal("Scalar", result.Shape);
            Assert.Equal(expected, result.Scalar);
            Assert.Equal(unit, result.Unit);
            Assert.Null(result.Rows);
            Assert.Null(result.Diagnostic);
        }
    }

    private static void Refuses(string formula, SpectralPreviewReference spectrum, string state, string code, int start, int length,
        string dataset = "Spectrum")
    {
        var result = Evaluate(formula, spectrum, dataset);
        Assert.Equal(state, result.State);
        Assert.Equal(code, result.Diagnostic!.Code);
        Assert.Equal(start, result.Diagnostic.Start);
        Assert.Equal(length, result.Diagnostic.Length);
        Assert.Null(result.Scalar);
        Assert.Null(result.Rows);
    }
}
