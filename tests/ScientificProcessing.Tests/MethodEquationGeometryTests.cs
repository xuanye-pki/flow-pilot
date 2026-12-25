using System.Globalization;
using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Domain;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class MethodEquationGeometryTests
{
    private static readonly IMethodEquationPreview MethodEquationPreview = new MethodEquationPreviewService();
    [Theory]
    [InlineData("Ymax([curve]) - Ymin(\"curve\")", 9, "%T")]
    [InlineData("(XYmax([curve]) - XYmin([curve])) / Interval([curve])", 2, null)]
    [InlineData("Mean([curve]) - Height([curve], 252, 250)", 1.5, "%T")]
    [InlineData("RMS((Start([curve]) - End([curve])) / MetaD(\"curve\", \"interval\"))", 2, null)]
    [InlineData("YShift([curve], 253, 4) - Ymin([curve])", 4.5, "%T")]
    public void ScratchCompositionReusesVerifiedGeometryScalars(string formula, double expected, string? unit)
    {
        var spectrum = new SpectralPreviewReference("nm", "%T", [new(260, 10), new(255, 6), new(252, 5), new(250, 1)]);
        AssertScalar(formula, spectrum, expected, unit);
    }

    [Theory]
    [InlineData("PeakX([curve])", false, 410)]
    [InlineData("PeakX([curve])", true, 420)]
    [InlineData("PeakX([curve], 440, 410)", true, 410)]
    [InlineData("PeakX([curve], 420, 440, 1.5)", false, 420)]
    [InlineData("PeakX([curve], 400, 440, .8, 1)", false, 430)]
    public void PeakXUsesPinnedStoredPointOrderFallbackAndBaselineFlag(string formula, bool descending, double x)
    {
        SpectralPreviewPoint[] points = [new(400, .2), new(410, .9), new(420, .9), new(430, .1), new(440, .8)];
        if (descending) Array.Reverse(points);
        var result = Evaluate(formula, new("nm", "A", points));
        Assert.Equal("Ready", result.State);
        Assert.Equal(x, result.Scalar);
        Assert.Equal("nm", result.Unit);
    }

    [Theory]
    [InlineData("Tcalc([curve], 400, 600, 1.5, 4)", 1.6, "µm")]
    [InlineData("Tcalc([curve], 600, 400, 1.5, 4, 30)", 1.697056274847714, "µm")]
    [InlineData("Ri([curve], 600, 400, 1.6, 4)", 1.5, null)]
    [InlineData("Ri([curve], 400, 600, 1.697056274847714, 4, 30)", 1.5, null)]
    public void FringePairMatchesPinnedFormula(string formula, double expected, string? unit)
    {
        var result = Evaluate(formula, new("nm", "A", [new(250, 2)]));
        Assert.Equal("Ready", result.State);
        Assert.Equal(expected, result.Scalar!.Value, precision: 12);
        Assert.Equal(unit, result.Unit);
    }

    [Theory]
    [InlineData("Ri([curve], 400, 600, 1e-200, 4)", 2.4e200)]
    [InlineData("Tcalc([curve], 400, 600, 1e200, 4)", 2.4e-200)]
    [InlineData("Tcalc([curve], -1e308, 1e308, 1e308, 4)", -.001)]
    public void FringePairAvoidsOverflowOfFiniteSolutions(string formula, double expected)
    {
        var result = Evaluate(formula, new("nm", "A", [new(250, 2)]));
        Assert.Equal("Ready", result.State);
        Assert.Equal(1d, result.Scalar!.Value / expected, precision: 12);
    }

    [Theory]
    [InlineData("Tcalc([curve], 1, 2, 1e308, 1e-300)")]
    [InlineData("Ri([curve], 1, 2, 1e308, 1e-300)")]
    public void FringePairReportsUnrepresentableNonzeroResults(string formula)
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(250, 2)]);
        var result = Evaluate(formula, spectrum);
        Assert.Equal("Invalid", result.State);
        Assert.Equal("SpectrumFringeUnderflow", result.Diagnostic!.Code);
        Assert.Null(result.Scalar);
    }

    [Fact]
    public void SpectrumGeometryDoesNotAdmitNumericPowerSyntax()
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(250, 2), new(260, 2)]);
        Refuses("Npts([curve])^2", spectrum, "Unsupported", "SyntaxUnavailable", 13, 1);
        Refuses("Yval([curve], 2^8)", spectrum, "Unsupported", "SyntaxUnavailable", 15, 1);
    }

    [Theory]
    [InlineData("chianti-1")]
    [InlineData("chianti-2")]
    [InlineData("pinot-grigio")]
    [InlineData("pinot-nero")]
    [InlineData("vermentino")]
    public void RepositoryWineReplaySpectraPreserveNativeDescendingGeometry(string sample)
    {
        AssertGeometry(ReadWineFixture(sample), 401, 780, 380, 1);
    }

    [Theory]
    [InlineData("chianti-1", .730004677, .7292356505)]
    [InlineData("chianti-2", .786581610, .785483626)]
    [InlineData("pinot-grigio", .028816469, .028883393)]
    [InlineData("pinot-nero", .566701378, .566789826)]
    [InlineData("vermentino", .014925373, .014837548)]
    public void YvalReadsAndInterpolatesLiteralWineFixtureValues(string sample, double at520, double at5205)
    {
        var spectrum = ReadWineFixture(sample);
        AssertOrdinate("Yval([curve], 520)", spectrum, at520);
        AssertOrdinate("yVAL([CURVE], 520.5)", spectrum, at5205);
    }

    private static SpectralPreviewReference ReadWineFixture(string sample)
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

        return new("nm", "A", points);
    }

    [Fact]
    public void PinnedIndependentAscendingFixtureAndExactIrregularDescendingPoints()
    {
        // Spectrum UV 95cca4f tests/processing.test.ts:1719–1723, 1758–1762
        // independently expects this geometry via MetaD.
        AssertGeometry(new("nm", "A", [new(250, 2), new(260, 2), new(270, 2)]), 3, 250, 270, 10);
        AssertGeometry(new("nm", "%T", [new(270.000049, 45), new(260.000049, 50), new(251.000049, 52)]),
            3, 270.000049, 251.000049, 10);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MetaDUsesOnlyPinnedGeometryFromTheBoundSpectrum(bool descending)
    {
        // Spectrum UV 95cca4f tests/processing.test.ts:1719–1723, 1758–1762.
        SpectralPreviewPoint[] points = [new(250, 2), new(260, 2), new(270, 2)];
        if (descending) points = [new(270.000049, 52), new(260.000049, 50), new(251.000049, 45)];
        var spectrum = new SpectralPreviewReference("nm", descending ? "%T" : "A", points);
        foreach (var (key, expected, unit) in new (string, double, string?)[]
        {
            ("\"npts\"", 3, null), ("' StArT '", descending ? 270.000049 : 250, "nm"),
            ("\"e\\nd\"", descending ? 251.000049 : 270, "nm"), ("'interval'", 10, "nm"),
        })
        {
            var result = Evaluate($"mETAd([CURVE], {key})", spectrum);
            Assert.Equal("Ready", result.State);
            Assert.Equal(expected, result.Scalar);
            Assert.Equal(unit, result.Unit);
        }
    }

    [Fact]
    public void MetaDRejectsUnknownAndExternalMetadataWithExactArgumentDiagnostics()
    {
        var one = new SpectralPreviewReference("nm", "A", [new(280.000049, 0)]);
        Assert.Equal(280.000049, Evaluate("MetaD([curve], 'end')", one).Scalar);
        Assert.Equal(1d, Evaluate("MetaD([curve], 'npts')", one).Scalar);
        Refuses("MetaD([curve], 'interval')", one, "Invalid", "SpectrumGeometryIntervalUnavailable", 15, 10);
        Refuses("MetaD([curve], 'slit')", one, "Unsupported", "SpectrumGeometryMetadataUnavailable", 15, 6);
        Refuses("MetaD([curve], 'speed')", one, "Unsupported", "SpectrumGeometryMetadataUnavailable", 15, 7);
        Refuses("MetaD([curve], 'points')", one, "Unsupported", "SpectrumGeometryMetadataUnavailable", 15, 8);
        Refuses("MetaD([curve], ' ')", one, "Invalid", "SpectrumGeometryMetadataLiteralRequired", 15, 3);
        Refuses("MetaD([curve], 2)", one, "Invalid", "SpectrumGeometryMetadataLiteralRequired", 15, 1);
        Refuses("MetaD([curve], [start])", one, "Invalid", "SpectrumGeometryMetadataLiteralRequired", 15, 7);
        Refuses("MetaD([curve], 'start)", one, "Invalid", "UnterminatedMetadataKey", 15, 7);
        Refuses("MetaD([other], 'npts')", one, "Pending", "UnboundOperand", 6, 7);
        Refuses("MetaD('saved', 'npts')", one, "Pending", "UnboundSpectrumLabel", 6, 7);
        Assert.Equal(1d, Evaluate("MetaD('CURVE', 'npts')", one).Scalar);
        Refuses("MetaD([curve])", one, "Invalid", "WrongArgumentCount", 0, 5);
        Assert.Equal("SyntaxUnavailable", MethodEquationPreview.Evaluate("MetaD([curve], 'start')", []).Diagnostic!.Code);
        Assert.False(Assert.Single(MethodEquationPreview.Functions, function => function.Name == "MetaD").SupportsOfflinePreview);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpectrumRegressionMatchesPinnedLinearFixtureAndKeepsNativeUnits(bool descending)
    {
        // Spectrum UV 95cca4f tests/processing.test.ts:280–306.
        SpectralPreviewPoint[] points = [new(200, .2), new(250, .4), new(300, .6), new(350, .8)];
        if (descending) Array.Reverse(points);
        var spectrum = new SpectralPreviewReference("nm", descending ? "%T" : "A", points);
        foreach (var (formula, value, unit) in new (string, double, string?)[]
        {
            ("Trend([curve])", .004, descending ? "%T/nm" : "A/nm"),
            ("trend([CURVE], 350, 200)", .004, descending ? "%T/nm" : "A/nm"),
            ("RCoeff([curve])", 1, null),
            ("rCOEFF([curve], 250, 300)", 1, null),
        })
        {
            AssertRegression(formula, spectrum, value, unit);
        }
    }

    [Fact]
    public void WineRegressionUsesRawStoredWindowPointsWithoutFittingMissingEdges()
    {
        // Independent decimal centered moments over the 101 explicitly selected reconstructed CSV points.
        var spectrum = ReadWineFixture("chianti-1");
        AssertRegression("Trend([curve], 500, 600)", spectrum, -.0050267769472685, "A/nm");
        AssertRegression("RCoeff([curve], 600, 500)", spectrum, -.9683737498369429, null);

        var irregular = new SpectralPreviewReference("nm", "A", [new(500, 40), new(512, 6), new(517, 4), new(530, 20)]);
        AssertRegression("Trend([curve], 529, 502)", irregular, -.4, "A/nm");
        AssertRegression("RCoeff([curve], 502, 529)", irregular, -1, null);
        Refuses("Trend([curve], 515, 520)", irregular, "Invalid", "InsufficientSpectrumRegressionPoints", 0, 5);
        Refuses("RCoeff([curve], 501, 509)", irregular, "Invalid", "InsufficientSpectrumRegressionPoints", 0, 6);
    }

    [Fact]
    public void SpectrumRegressionDistinguishesFlatTraceFromUndefinedRegressionAndValidatesBounds()
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(1000, 1e18), new(1100, 1e18)]);
        AssertRegression("Trend([curve], 1000, 1100)", spectrum, 0, "A/nm");
        Refuses("RCoeff([curve])", spectrum, "Invalid", "UndefinedCorrelation", 0, 6);
        Refuses("Trend([curve], 1000)", spectrum, "Invalid", "WrongArgumentCount", 0, 5);
        var outside = "Trend([curve], 1000, 1100.000001)";
        Refuses(outside, spectrum, "Invalid", "SpectrumWindowOutsideRange", outside.IndexOf("1100", StringComparison.Ordinal), 11);
        Refuses("Trend([curve])", spectrum with { Points = [new(1000, 0), new(1000.0000001, 1)] },
            "Invalid", "UndefinedGradient", 0, 5);
        Refuses("Trend([curve])", spectrum with { Points = [new(1000, -double.MaxValue), new(1100, double.MaxValue)] },
            "Invalid", "NonFiniteResult", 0, 5);
    }

    private static void AssertRegression(string formula, SpectralPreviewReference spectrum, double expected, string? unit)
    {
        var result = Evaluate(formula, spectrum);
        Assert.Equal("Ready", result.State);
        Assert.Equal(unit, result.Unit);
        Assert.Equal(expected, Assert.IsType<double>(result.Scalar), 13);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void YShiftMatchesPinnedAverageAndDoesNotInterpolateNonzeroWindows(bool descending)
    {
        // Spectrum UV 95cca4f tests/processing.test.ts:280–304.
        var spectrum = new SpectralPreviewReference("nm", "A", [new(200, .2), new(250, .4), new(300, .6), new(350, .8)]);
        AssertScalar("YShift([curve], 275, 50)", spectrum, .5, "A");

        SpectralPreviewPoint[] points = [new(500, 40), new(512, 6), new(517, 4), new(530, 20)];
        if (descending) Array.Reverse(points);
        var irregular = new SpectralPreviewReference("nm", "%T", points);
        AssertScalar("YShift([curve], 515, 26)", irregular, 5, "%T");
        AssertScalar("ySHIFT([CURVE], 515, -26)", irregular, 5, "%T");
        AssertScalar("YShift([curve], 515)", irregular, 4.8, "%T");
        AssertScalar("YShift([curve], 515, -0)", irregular, 4.8, "%T");
        RefusesYShift("YShift([curve], 504, 2)", irregular, "SpectrumWindowHasNoPoints", "2");
        RefusesYShift("YShift([curve], 500, 4)", irregular, "SpectrumWindowOutsideRange", "4");
    }

    [Fact]
    public void YShiftUsesNativeWineOrdinatesAndStrictEndpointDiagnostics()
    {
        // Independent decimal mean of the seven reconstructed points from 517 through 523 nm.
        AssertScalar("YShift([curve], 520, 6)", ReadWineFixture("chianti-1"), .7288026512857142857, "A");
        var spectrum = new SpectralPreviewReference("nm", "A", [new(1000, 2), new(1100, 7)]);
        AssertScalar("YShift([curve], 1050, 100)", spectrum, 4.5, "A");
        // The nearby width literals produce representable upper bounds on opposite sides of the tolerance.
        AssertScalar("YShift([curve], 1050, 100.000002)", spectrum, 4.5, "A");
        RefusesYShift("YShift([curve], 1050, 100.0000020000001)", spectrum, "SpectrumWindowOutsideRange", "100.0000020000001");
        RefusesYShift("YShift([curve], 1101, 0)", spectrum, "SpectrumWavelengthOutsideRange", "1101");
        RefusesYShift("YShift([curve], 1050, [width])", spectrum, "SpectrumYShiftWidthLiteralRequired", "[width]");
        RefusesYShift("YShift([curve], 1.7e308, 1.7e308)", spectrum, "SpectrumYShiftWindowNonFinite", "1.7e308");
        RefusesYShift("YShift([curve], 1050, 100)", spectrum with { Points = [new(1000, double.MaxValue), new(1100, double.MaxValue)] },
            "NonFiniteResult", "100");
        var one = new SpectralPreviewReference("nm", "A", [new(260, -.5)]);
        AssertScalar("YShift([curve], 260, 0)", one, -.5, "A");
        RefusesYShift("YShift([curve], 260, 1)", one, "SpectrumWindowOutsideRange", "1");
    }

    private static void RefusesYShift(string formula, SpectralPreviewReference spectrum, string code, string source) =>
        Refuses(formula, spectrum, "Invalid", code, formula.LastIndexOf(source, StringComparison.Ordinal), source.Length);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpectrumStatisticsUseEachStoredOrdinateNotSpacingAndUseSampleDeviation(bool descending)
    {
        SpectralPreviewPoint[] points = [new(500, -2), new(512, 1), new(517, 5), new(530, 6)];
        if (descending) Array.Reverse(points);
        var spectrum = new SpectralPreviewReference("nm", descending ? "%T" : "A", points);
        var unit = spectrum.YUnit;

        // Hand moments: total 10, squared sum 66, squared deviations from 2.5 sum to 41.
        AssertScalar("Mean([curve])", spectrum, 2.5, unit);
        AssertScalar("mEAN([CURVE], 502, 528)", spectrum, 3, unit);
        AssertScalar("Mean([curve], 528, 502)", spectrum, 3, unit);
        AssertScalar("Mean([curve], 512, 512)", spectrum, 1, unit);
        AssertScalar("SD([curve])", spectrum, Math.Sqrt(41d / 3), unit);
        AssertScalar("RMS([curve])", spectrum, Math.Sqrt(16.5), unit);
        Refuses("Mean([curve], 503, 510)", spectrum, "Invalid", "SpectrumWindowHasNoPoints", 0, 4);
        Refuses("Mean([curve], 503)", spectrum, "Invalid", "WrongArgumentCount", 0, 4);
        Refuses("Mean([curve], 499, 530)", spectrum, "Invalid", "SpectrumWindowOutsideRange", 14, 3);
        Refuses("SD([curve], 502, 528)", spectrum, "Invalid", "WrongArgumentCount", 0, 2);
        Refuses("RMS([curve], 502, 528)", spectrum, "Invalid", "WrongArgumentCount", 0, 3);
    }

    [Fact]
    public void SpectrumStatisticsMatchIndependentWineMomentsAndPinnedNumericConventions()
    {
        // Decimal moments from the 401 reconstructed points; the range 517–523 has exactly seven points.
        var wine = ReadWineFixture("chianti-1");
        AssertScalar("Mean([curve])", wine, .3865170314289276808, "A");
        AssertScalar("Mean([curve], 517, 523)", wine, .7288026512857142857, "A");
        AssertScalar("SD([curve])", wine, .3219186283678530578, "A");
        AssertScalar("RMS([curve])", wine, .5027609630320951374, "A");

        // Pinned tests/processing.test.ts:656–681 establish these exact aggregate conventions
        // on a numeric [6,7] vector. Unevenly spaced wavelengths supply the same ordinates here.
        var points = new SpectralPreviewReference("nm", "%T", [new(200, 6), new(400, 7)]);
        AssertScalar("Mean([curve])", points, 6.5, "%T");
        AssertScalar("SD([curve])", points, Math.Sqrt(.5), "%T");
        AssertScalar("RMS([curve])", points, Math.Sqrt(42.5), "%T");
    }

    [Fact]
    public void SpectrumStatisticsDistinguishOnePointGenuineZeroAndUndefinedOrNonfiniteResults()
    {
        var one = new SpectralPreviewReference("nm", "A", [new(520, -.25)]);
        AssertScalar("Mean([curve])", one, -.25, "A");
        AssertScalar("RMS([curve])", one, .25, "A");
        Refuses("SD([curve])", one, "Invalid", "InsufficientSpectrumStatisticPoints", 0, 2);
        var flat = one with { Points = [new(510, .1), new(520, .1), new(521, .1)] };
        Assert.Equal(0d, Evaluate("SD([curve])", flat).Scalar);

        var large = one with { Points = [new(510, double.MaxValue), new(520, double.MaxValue)] };
        Refuses("Mean([curve])", large, "Invalid", "NonFiniteResult", 0, 4);
        Assert.Equal(0d, Evaluate("SD([curve])", large).Scalar);
        Assert.Equal(double.MaxValue, Evaluate("RMS([curve])", large).Scalar);
        var oppositeExtremes = one with { Points = [new(510, -double.MaxValue), new(520, double.MaxValue)] };
        Refuses("SD([curve])", oppositeExtremes, "Invalid", "NonFiniteResult", 0, 2);
    }

    [Fact]
    public void SpectrumSpreadPreservesTinyAndNearLargeMagnitudesWithoutFabricatingZero()
    {
        var tiny = new SpectralPreviewReference("nm", "A", [new(510, 1e-300)]);
        Assert.Equal(1e-300, Evaluate("RMS([curve])", tiny).Scalar);
        var pair = tiny with { Points = [new(510, 1e-300), new(520, 3e-300)] };
        var expectedSd = Math.Sqrt(2) * 1e-300;
        var actualSd = Assert.IsType<double>(Evaluate("SD([curve])", pair).Scalar);
        Assert.InRange(actualSd / expectedSd, 1 - 1e-14, 1 + 1e-14);

        var baseValue = 1e300;
        var nextValue = Math.BitIncrement(baseValue);
        pair = tiny with { Points = [new(510, baseValue), new(520, nextValue)] };
        expectedSd = (nextValue - baseValue) / Math.Sqrt(2);
        actualSd = Assert.IsType<double>(Evaluate("SD([curve])", pair).Scalar);
        Assert.InRange(actualSd / expectedSd, 1 - 1e-14, 1 + 1e-14);

        // The real SD and RMS are each half the smallest positive binary64 value, which rounds to zero.
        var tooTiny = tiny with { Points = [new(510, double.Epsilon), new(520, 0), new(521, 0), new(522, 0)] };
        Refuses("SD([curve])", tooTiny, "Invalid", "SpectrumStatisticUnderflow", 0, 2);
        Refuses("RMS([curve])", tooTiny, "Invalid", "SpectrumStatisticUnderflow", 0, 3);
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
            Enumerable.Range(0, ISpectralFilterPreview.MaxInputPoints + 1).Select(i => new SpectralPreviewPoint(250 + i, .5)).ToArray(),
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
        Refuses("Sqrt([curve])", spectrum, "Unsupported", "SpectrumGeometrySignatureUnavailable", 0, 4);
        Refuses("Sqrt(Npts([curve]))", spectrum, "Unsupported", "SpectrumGeometrySignatureUnavailable", 0, 4);
        AssertScalar("Npts([curve])+1", spectrum, 3, null);
        Refuses("Npts([curve])>=2", spectrum, "Unsupported", "SyntaxUnavailable", 13, 1);
        Refuses("Npts([curve]) And 1", spectrum, "Invalid", "UnexpectedToken", 14, 1);
        Refuses("Not Npts([curve])", spectrum, "Invalid", "ExpectedFunctionCall", 0, 3);
        Assert.Equal(MethodEquationPreview.Evaluate("Npts([curve])!", []).Diagnostic, Evaluate("Npts([curve])!", spectrum).Diagnostic);
    }

    [Theory]
    [InlineData("Npts")]
    [InlineData("Start")]
    [InlineData("End")]
    [InlineData("Interval")]
    [InlineData("Ymax")]
    [InlineData("Ymin")]
    [InlineData("XYmax")]
    [InlineData("XYmin")]
    [InlineData("Area")]
    [InlineData("Xval")]
    [InlineData("Height")]
    [InlineData("MaxHt")]
    [InlineData("PeakX")]
    [InlineData("Trend")]
    [InlineData("RCoeff")]
    [InlineData("YShift")]
    public void PublicNumericEvaluatorAndCatalogueDoNotAdmitTheInternalGeometry(string name)
    {
        Assert.False(Assert.Single(MethodEquationPreview.Functions, function => function.Name == name).SupportsOfflinePreview);
        var formula = name switch
        {
            "YShift" or "Xval" or "Height" => $"{name}([curve], 1)",
            "Area" or "MaxHt" => $"{name}([curve], 250, 252)",
            _ => $"{name}([curve])",
        };
        var result = MethodEquationPreview.Evaluate(formula, [new("curve", "Sample", null, false, true, null, [new("S1", 3)])]);
        Assert.Equal("Unsupported", result.State);
        Assert.Equal("FunctionUnavailable", result.Diagnostic!.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void YvalPreservesThePinnedIrregularPeakAndDoesNotInferDiscreteSampling(bool reverse)
    {
        // Fixed tests/processing.test.ts:580–623 uses these points and 261 => 1, 500 => missing.
        SpectralPreviewPoint[] points = [new(200, 0), new(260.9, 0), new(261, 1), new(261.1, 0), new(400, 0)];
        if (reverse) Array.Reverse(points);
        var spectrum = new SpectralPreviewReference("nm", "A", points);
        AssertOrdinate("Yval([curve], 261)", spectrum, 1);
        AssertOrdinate("Yval([curve], 260.95)", spectrum, .5);
        Refuses("Yval([curve], 500)", spectrum, "Invalid", "SpectrumWavelengthOutsideRange", 14, 3);
    }

    [Fact]
    public void YvalSnapsOnlyWithinThePinnedEndpointToleranceAndSupportsSinglePoint()
    {
        var spectrum = new SpectralPreviewReference("nm", "%T", [new(250, .123456789), new(270, .987654321)]);
        AssertOrdinate("Yval([curve], 249.9999995)", spectrum, .123456789);
        AssertOrdinate("Yval([curve], 250.0000005)", spectrum, .123456789);
        AssertOrdinate("Yval([curve], 270.0000005)", spectrum, .987654321);
        AssertOrdinate("Yval([curve], +270)", spectrum, .987654321);
        Refuses("Yval([curve], 249.999998)", spectrum, "Invalid", "SpectrumWavelengthOutsideRange", 14, 10);
        Refuses("Yval([curve], 270.000002)", spectrum, "Invalid", "SpectrumWavelengthOutsideRange", 14, 10);
        Refuses("Yval([curve], -250)", spectrum, "Invalid", "SpectrumWavelengthOutsideRange", 14, 1);

        var one = spectrum with { Points = [new(250, 0)] };
        AssertOrdinate("Yval([curve], 250)", one, 0);
        AssertOrdinate("Yval([curve], 249.9999995)", one, 0);
        Refuses("Yval([curve], 250.000002)", one, "Invalid", "SpectrumWavelengthOutsideRange", 14, 10);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void YvalNeverExtrapolatesAtRepresentedToleranceBounds(bool reverse)
    {
        SpectralPreviewPoint[] points = [new(1100, 0), new(1200, 10000)];
        if (reverse) Array.Reverse(points);
        var spectrum = new SpectralPreviewReference("nm", "A", points);

        // The represented endpoints +/- epsilon round outwards; their actual distance exceeds epsilon.
        Assert.True(1100d - 1099.999999 > .000001);
        Assert.True(1200.000001 - 1200d > .000001);
        Refuses("Yval([curve], 1099.999999)", spectrum, "Invalid", "SpectrumWavelengthOutsideRange", 14, 11);
        Refuses("Yval([curve], 1200.000001)", spectrum, "Invalid", "SpectrumWavelengthOutsideRange", 14, 11);

        // Truly nearby values still snap, and points inside but beyond the snap tolerance are interpolated.
        AssertOrdinate("Yval([curve], 1099.9999995)", spectrum, 0);
        AssertOrdinate("Yval([curve], 1200.0000005)", spectrum, 10000);
        var lower = Evaluate("Yval([curve], 1100.000001)", spectrum);
        var upper = Evaluate("Yval([curve], 1199.999999)", spectrum);
        Assert.Equal("Ready", lower.State);
        Assert.Equal("Ready", upper.State);
        Assert.InRange(lower.Scalar!.Value, .000099999, .000100001);
        Assert.InRange(upper.Scalar!.Value, 9999.999899999, 9999.999900001);

        var one = spectrum with { Points = [new(1100, .25)] };
        AssertOrdinate("Yval([curve], 1099.9999995)", one, .25);
        AssertOrdinate("Yval([curve], 1100.0000005)", one, .25);
        Refuses("Yval([curve], 1099.999999)", one, "Invalid", "SpectrumWavelengthOutsideRange", 14, 11);
        Refuses("Yval([curve], 1100.000001)", one, "Invalid", "SpectrumWavelengthOutsideRange", 14, 11);
    }

    [Fact]
    public void YvalRejectsWrongShapesAndDoesNotRoundOrReplaceAnUnrepresentableOrdinate()
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(250, -double.MaxValue), new(270, double.MaxValue)]);
        Refuses("Yval([curve], 255)", spectrum, "Invalid", "NonFiniteResult", 14, 3);
        Refuses("Yval([curve])", spectrum, "Invalid", "WrongArgumentCount", 0, 4);
        Refuses("Yval(1, 255)", spectrum, "Invalid", "SpectrumGeometryOperandRequired", 5, 1);
        Refuses("Yval([curve], [wl])", spectrum, "Invalid", "SpectrumWavelengthLiteralRequired", 14, 4);
        Refuses("Yval([curve], 1e999)", spectrum, "Invalid", "InvalidNumber", 14, 5);
    }

    [Theory]
    [InlineData("chianti-1", 515, .737873750, 520, .730004677)]
    [InlineData("chianti-2", 515, .790879534, 520, .786581610)]
    [InlineData("pinot-grigio", 520, .028816469, 515, .028649948)]
    [InlineData("pinot-nero", 515, .571059350, 520, .566701378)]
    [InlineData("vermentino", 518, .015013967, 515, .014588803)]
    public void ExtremaReadExactValuesAndPositionsWithinAWindowInTheFiveWineFixtures(
        string sample, double xMax, double yMax, double xMin, double yMin)
    {
        var spectrum = ReadWineFixture(sample);
        AssertExtrema(spectrum, ", 520, 515", xMax, yMax, xMin, yMin);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExtremaTiesUseExactStoredOrderWithoutWindowAndAscendingOrderWithWindow(bool ascending)
    {
        SpectralPreviewPoint[] points =
            [new(260.000049, 1), new(258.000049, 3), new(254.000049, 3), new(251.000049, 1)];
        if (ascending) Array.Reverse(points);
        var spectrum = new SpectralPreviewReference("nm", "%T", points);
        AssertExtrema(spectrum, "", ascending ? 254.000049 : 258.000049, 3, ascending ? 251.000049 : 260.000049, 1);
        AssertExtrema(spectrum, ", 260.000049, 251.000049", 254.000049, 3, 251.000049, 1);
        AssertExtrema(spectrum, ", 251.000049, 260.000049", 254.000049, 3, 251.000049, 1);
        AssertExtrema(spectrum, ", 253, 255", 254.000049, 3, 254.000049, 3);
    }

    [Fact]
    public void ExtremaRefuseUnpairedInvalidOrEmptyWindowsAndDoNotInterpolate()
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(250, -2), new(260, 1)]);
        AssertExtrema(spectrum, ", 250, 250", 250, -2, 250, -2);
        Refuses("Ymax([curve], 252, 258)", spectrum, "Invalid", "SpectrumWindowHasNoPoints", 0, 4);
        Refuses("XYmax([curve], 254, 254)", spectrum, "Invalid", "SpectrumWindowHasNoPoints", 0, 5);
        Refuses("Ymax([curve], 250)", spectrum, "Invalid", "WrongArgumentCount", 0, 4);
        Refuses("Ymin([curve], [low], 250)", spectrum, "Invalid", "SpectrumWindowLimitLiteralRequired", 14, 5);
        Refuses("Ymax([curve], 250, 1e999)", spectrum, "Invalid", "InvalidNumber", 19, 5);
        Refuses("XYmin([curve], 261, 249)", spectrum, "Invalid", "SpectrumWindowOutsideRange", 20, 3);
        Refuses("XYmin([curve], 261, 250)", spectrum, "Invalid", "SpectrumWindowOutsideRange", 15, 3);
        AssertOrdinate("Yval([curve], 255)", spectrum, -.5);
    }

    [Fact]
    public void ExtremaUseTrueEndpointAndMembershipDistancesAndKeepSingleStoredPoints()
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(1200, 100), new(1100, 0)]);
        AssertExtrema(spectrum, ", 1099.9999995, 1200.0000005", 1200, 100, 1100, 0);
        // Just-inside limits may include a point genuinely within the tolerance, not one an extra floating-point bit away.
        AssertExtrema(spectrum, ", 1100.0000005, 1200", 1200, 100, 1100, 0);
        AssertExtrema(spectrum, ", 1100.000001, 1200", 1200, 100, 1200, 100);
        Refuses("Ymin([curve], 1099.999999, 1200)", spectrum, "Invalid", "SpectrumWindowOutsideRange", 14, 11);
        Refuses("XYmax([curve], 1200.000001, 1100)", spectrum, "Invalid", "SpectrumWindowOutsideRange", 15, 11);
        AssertExtrema(spectrum with { Points = [new(1100, 0)] }, ", 1100, 1100", 1100, 0, 1100, 0);
    }

    private static void AssertExtrema(SpectralPreviewReference input, string limits, double xMax, double yMax, double xMin, double yMin)
    {
        AssertOrdinate($"Ymax([curve]{limits})", input, yMax);
        AssertOrdinate($"Ymin([curve]{limits})", input, yMin);
        var maxPosition = Evaluate($"XYmax([curve]{limits})", input);
        var minPosition = Evaluate($"XYmin([curve]{limits})", input);
        Assert.Equal("Ready", maxPosition.State);
        Assert.Equal("Ready", minPosition.State);
        Assert.Equal("nm", maxPosition.Unit);
        Assert.Equal("nm", minPosition.Unit);
        Assert.Equal(xMax, maxPosition.Scalar);
        Assert.Equal(xMin, minPosition.Scalar);
    }

    [Theory]
    [InlineData("chianti-1", .7292356505, .36461782525)]
    [InlineData("chianti-2", .785483626, .392741813)]
    [InlineData("pinot-grigio", .028883393, .0144416965)]
    [InlineData("pinot-nero", .566789826, .283394913)]
    [InlineData("vermentino", .014837548, .007418774)]
    public void AreaAndCrossingUseLiteralWineValuesButDifferentWindowRules(string sample, double target, double area)
    {
        var spectrum = ReadWineFixture(sample);
        var ordinate = target.ToString("R", CultureInfo.InvariantCulture);
        AssertScalar("Area([curve], 520.75, 520.25)", spectrum, area, "A·nm");
        AssertScalar($"Xval([curve], {ordinate}, 521, 520)", spectrum, 520.5, "nm", precision: 9);
        // Area has exactly two clipped interpolation boundaries here. Xval has no adjacent observed pair.
        var formula = $"Xval([curve], {ordinate}, 520.25, 520.75)";
        Refuses(formula, spectrum, "Invalid", "SpectrumCrossingNotFound", 14, ordinate.Length);
    }

    [Fact]
    public void AreaAndCrossingMatchIndependentPinnedNumericExamples()
    {
        // 95cca4f tests/processing.test.ts:1144–1158, 283–304 respectively.
        AssertScalar("Area([curve], 250, 270)", new("nm", "A", [new(250, 2), new(260, 2), new(270, 2)]), 40, "A·nm");
        AssertScalar("Xval([curve], .5, 200, 350)",
            new("nm", "A", [new(200, .2), new(250, .4), new(300, .6), new(350, .8)]), 275, "nm");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AreaIsSignedOnIrregularGridsAndXvalChoosesTheFirstActualCrossing(bool descending)
    {
        SpectralPreviewPoint[] points = [new(200, -1), new(201, 3), new(204, -3), new(207, -3)];
        if (descending) Array.Reverse(points);
        var input = new SpectralPreviewReference("nm", "A", points);
        // By segment 200.5→201 gives 1, 201→204 gives 0, 204→205 gives -3.
        AssertScalar("Area([curve], 205, 200.5)", input, -2, "A·nm");
        AssertScalar("Xval([curve], 0)", input, descending ? 202.5 : 200.25, "nm");
        AssertScalar("Xval([curve], 0, 207, 200)", input, 200.25, "nm");
        AssertScalar("Xval([curve], -3, 204, 207)", input, 204, "nm");
    }

    [Fact]
    public void AreaRequiresPositiveSupportedWidthInsteadOfIntegratingOutsideTheNativeAxis()
    {
        var spectrum = new SpectralPreviewReference("nm", "%T", [new(1100, 5), new(1200, 5)]);
        AssertScalar("Area([curve], 1099.9999995, 1200.0000005)", spectrum, 500, "%T·nm");
        Refuses("Area([curve], 1099.999999, 1200)", spectrum, "Invalid", "SpectrumWindowOutsideRange", 14, 11);
        Refuses("Area([curve], 1150, 1150)", spectrum, "Invalid", "SpectrumAreaRequiresWidth", 0, 4);
        Refuses("Area([curve], 1099.9999995, 1100)", spectrum, "Invalid", "SpectrumAreaRequiresWidth", 0, 4);
        Refuses("Area([curve], 1100, 1100)", spectrum with { Points = [new(1100, 5)] },
            "Invalid", "SpectrumAreaRequiresWidth", 0, 4);
        var fine = new SpectralPreviewReference("nm", "A", [new(250, 0), new(250.0000005, 8)]);
        // Preserve measured endpoint 8 even if both ends fall in the Yval snapping tolerance.
        AssertScalar("Area([curve], 250, 250.0000005)", fine, .000002, "A·nm");
    }

    [Theory]
    [InlineData(false, 1, 425)]
    [InlineData(true, 1, 425)]
    [InlineData(false, 0, 405)]
    [InlineData(true, 2, 405)]
    public void XvalUsesPinnedBoundedCrossingDirection(bool descending, int direction, double expected)
    {
        SpectralPreviewPoint[] points = [new(400, 0), new(410, 2), new(420, 0), new(430, 2)];
        if (descending) Array.Reverse(points);
        var spectrum = new SpectralPreviewReference("nm", "A", points);
        AssertScalar($"Xval([curve], 1, 430, 400, {direction})", spectrum, expected, "nm");
    }

    [Fact]
    public void XvalUsesPinnedPlateauRuleAndDoesNotInventMissingOrAdjustedResults()
    {
        var plateau = new SpectralPreviewReference("nm", "%T", [new(270, 50), new(250, 50)]);
        AssertScalar("Xval([curve], 50)", plateau, 270, "nm");
        AssertScalar("Xval([curve], 50, 270, 250)", plateau, 250, "nm");
        AssertScalar("Xval([curve], 50, 270, 250, 1)", plateau, 270, "nm");
        Refuses("Xval([curve], 51)", plateau, "Invalid", "SpectrumCrossingNotFound", 14, 2);
        Refuses("Xval([curve], 50, 250, 250)", plateau, "Invalid", "SpectrumCrossingNotFound", 14, 2);
        Refuses("Xval([curve], 50)", plateau with { Points = [new(250, 50)] },
            "Invalid", "SpectrumCrossingNotFound", 14, 2);
        var nearFlat = new SpectralPreviewReference("nm", "A", [new(250, 0), new(270, 5e-13)]);
        AssertScalar("Xval([curve], 5e-13)", nearFlat, 250, "nm");
    }

    [Fact]
    public void AreaAndXvalDoNotExposeUnsupportedSignaturesOrNonfiniteArithmetic()
    {
        var normal = new SpectralPreviewReference("nm", "A", [new(250, -1), new(270, 1)]);
        AssertScalar("Area([curve], 250, 270)", normal, 0, "A·nm");
        Refuses("Area([curve], 250)", normal, "Invalid", "WrongArgumentCount", 0, 4);
        Refuses("Area([curve], [lo], 270)", normal, "Invalid", "SpectrumWindowLimitLiteralRequired", 14, 4);
        Refuses("Xval([curve], 0, 250)", normal, "Invalid", "WrongArgumentCount", 0, 4);
        Refuses("Xval([curve], [y])", normal, "Invalid", "SpectrumCrossingOrdinateLiteralRequired", 14, 3);
        Refuses("Xval([curve], 0, 250, 270, [direction])", normal, "Invalid", "SpectrumCrossingDirectionLiteralRequired", 27, 11);
        Refuses("Xval([curve], 0, 250, 270, 1, 0)", normal, "Unsupported", "SpectrumCrossingDirectionUnavailable", 0, 4);
        Refuses("Xval([curve], 0, 250, 271)", normal, "Invalid", "SpectrumWindowOutsideRange", 22, 3);
        Refuses("Area([curve], 250, 270)", normal with { Points = [new(250, double.MaxValue), new(270, double.MaxValue)] },
            "Invalid", "NonFiniteResult", 0, 4);
        Refuses("Xval([curve], 0)", normal with { Points = [new(250, -double.MaxValue), new(270, double.MaxValue)] },
            "Invalid", "NonFiniteResult", 14, 1);
    }

    [Fact]
    public void BaselineAreaMatchesPinnedConstantTraceAndRefusalCases()
    {
        // Spectrum UV 95cca4f tests/processing.test.ts:1144–1176 (EQ-504/505/506).
        var input = new SpectralPreviewReference("nm", "A", [new(250, 2), new(260, 2), new(270, 2)]);
        AssertScalar("Area([curve], 250, 270)", input, 40, "A·nm");
        AssertScalar("Area([curve], 250, 270, 260)", input, 0, "A·nm");
        Refuses("Area([curve], 240, 260, 260)", input, "Invalid", "SpectrumWindowOutsideRange", 14, 3);
        Refuses("Area([curve], 250, 270, 260, 260)", input, "Invalid", "SpectrumBaselineAnchorsMustDiffer", 29, 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BaselineAreaUsesExactClippedTrapezoidsAndMeasuredAnchors(bool descending)
    {
        SpectralPreviewPoint[] points = [new(250, 1), new(254, 5), new(260, 1)];
        if (descending) Array.Reverse(points);
        var input = new SpectralPreviewReference("nm", descending ? "%T" : "A", points);
        var unit = descending ? "%T·nm" : "A·nm";

        // Independently: raw area is 68/3; subtract the integral of the analytic line or constant.
        AssertScalar("Area([curve], 252, 258)", input, 68d / 3, unit);
        AssertScalar("Area([curve], 252, 258, 253)", input, -4d / 3, unit);
        AssertScalar("Area([curve], 252, 258, 250, 259)", input, 130d / 9, unit);
        AssertScalar("Area([curve], 258, 252, 259, 250)", input, 130d / 9, unit);
        AssertScalar("Area([curve], 252, 258, 250, 254)", input, -40d / 3, unit);
    }

    [Fact]
    public void BaselineAreaRetainsWidthAndEndpointGuardsAndNeverExtrapolatesWaveform()
    {
        var input = new SpectralPreviewReference("nm", "A", [new(250, 1), new(251, 3)]);
        AssertScalar("Area([curve], 249.9999995, 251, 249.9999995)", input, 1, "A·nm");
        Refuses("Area([curve], 250, 251, 249.999998)", input, "Invalid", "SpectrumBaselineAnchorOutsideRange", 24, 10);
        Refuses("Area([curve], 250, 251, 250, 252)", input, "Invalid", "SpectrumBaselineAnchorOutsideRange", 29, 3);
        Refuses("Area([curve], 250, 251, [Anchor])", input, "Invalid", "SpectrumBaselineAnchorLiteralRequired", 24, 8);
        Refuses("Area([curve], 250, 251, 250, 250.0000000005)", input, "Invalid", "SpectrumBaselineAnchorsMustDiffer", 29, 14);
        Refuses("Area([curve], 250, 250, 250)", input, "Invalid", "SpectrumAreaRequiresWidth", 0, 4);
        Refuses("Area([curve], 250, 251, 250, 251, 251)", input, "Invalid", "WrongArgumentCount", 0, 4);
    }

    [Theory]
    [InlineData("chianti-1", -.002910792, 0)]
    [InlineData("chianti-2", -.000256210, 0)]
    [InlineData("pinot-grigio", -.0000299905, 0)]
    [InlineData("pinot-nero", -.0009687405, 0)]
    [InlineData("vermentino", .0002184905, .000223222)]
    public void HeightAndMaxHtMatchLiteralWineBaselineCalculations(string sample, double height, double maxHt)
    {
        var spectrum = ReadWineFixture(sample);
        AssertScalar("Height([curve], 517.5, 515, 520)", spectrum, height, "A");
        AssertScalar("MaxHt([curve], 520, 515, 515, 520)", spectrum, maxHt, "A");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeightUsesMeasuredInterpolatedAnchorsAndAllowsOnlyTheBaselineLineToExtend(bool descending)
    {
        SpectralPreviewPoint[] points = [new(250, 1), new(254, 5), new(260, 9)];
        if (descending) Array.Reverse(points);
        var input = new SpectralPreviewReference("nm", "%T", points);
        AssertScalar("Height([curve], 252)", input, 3, "%T");
        AssertScalar("Height([curve], 254, 252)", input, 2, "%T");
        AssertScalar("Height([curve], 252, 250, 260)", input, .4, "%T");
        AssertScalar("Height([curve], 252, 260, 250)", input, .4, "%T");
        AssertScalar("Height([curve], 256, 252, 258)", input, 2d / 9, "%T");
        AssertScalar("Height([curve], 260, 250, 254)", input, -2, "%T");
        AssertScalar("Height([curve], 250, 250)", input, 0, "%T");
        Refuses("Height([curve], 261, 250, 254)", input, "Invalid", "SpectrumWavelengthOutsideRange", 16, 3);
        Refuses("Height([curve], 254, 249)", input, "Invalid", "SpectrumBaselineAnchorOutsideRange", 21, 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MaxHtChoosesRawMaximumBeforeSubtractingTheBaselineAndKeepsTheWindowTieRule(bool descending)
    {
        SpectralPreviewPoint[] points = [new(250, 1), new(252, 5), new(255, 6), new(260, 10)];
        if (descending) Array.Reverse(points);
        var input = new SpectralPreviewReference("nm", "A", points);
        AssertScalar("MaxHt([curve], 250, 260)", input, 10, "A");
        AssertScalar("MaxHt([curve], 250, 260, 255)", input, 4, "A");
        AssertScalar("MaxHt([curve], 250, 260, 250, 260)", input, 0, "A");
        // The corrected prior point is higher (2.2), but MaxHt must use the raw maximum at 260.
        AssertScalar("Height([curve], 252, 250, 260)", input, 2.2, "A");
        AssertScalar("MaxHt([curve], 253, 255, 260)", input, -4, "A");

        var tied = input with { Points = points.Select(p => p.X == 252 ? p with { Y = 6 } : p).ToArray() };
        AssertScalar("MaxHt([curve], 255, 252, 250, 260)", tied, 3.2, "A");
        Refuses("MaxHt([curve], 253, 254)", input, "Invalid", "SpectrumWindowHasNoPoints", 0, 5);
    }

    [Fact]
    public void HeightAndMaxHtRejectInvalidCoincidentOrUnsupportedInputsWithTypedDiagnostics()
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(250, 1), new(255, 6), new(260, 9)]);
        // Fixed tests/processing.test.ts:1178–1184 rejects identical anchors for both functions.
        Refuses("Height([curve], 252, 250, 250)", spectrum, "Invalid", "SpectrumBaselineAnchorsMustDiffer", 26, 3);
        Refuses("Height([curve], 252, 250, 250.0000000005)", spectrum, "Invalid", "SpectrumBaselineAnchorsMustDiffer", 26, 14);
        Refuses("MaxHt([curve], 252, 255, 250, 250)", spectrum, "Invalid", "SpectrumBaselineAnchorsMustDiffer", 30, 3);
        Refuses("Height([curve], [x])", spectrum, "Invalid", "SpectrumWavelengthLiteralRequired", 16, 3);
        Refuses("Height([curve], 252, [base])", spectrum, "Invalid", "SpectrumBaselineAnchorLiteralRequired", 21, 6);
        Refuses("MaxHt([curve], 252, 255, 250, 271)", spectrum, "Invalid", "SpectrumBaselineAnchorOutsideRange", 30, 3);
        Refuses("MaxHt([curve], 252)", spectrum, "Invalid", "WrongArgumentCount", 0, 5);
        Refuses("Height([curve], 252, 250, 255, 260)", spectrum, "Invalid", "WrongArgumentCount", 0, 6);
        Refuses("PeakX([curve], 250, 255, 1, 0, 1, 2)", spectrum, "Unsupported", "SpectrumPeakExtendedArgumentsUnavailable", 0, 5);
        Refuses("PeakX([curve], 250, 255, [threshold])", spectrum, "Invalid", "SpectrumPeakParameterLiteralRequired", 25, 11);
    }

    [Fact]
    public void HeightKeepsStrictEndpointToleranceAndDoesNotCoerceOverflowOrUnmeasuredValues()
    {
        var finite = new SpectralPreviewReference("nm", "A", [new(1100, 3), new(1200, 7)]);
        AssertScalar("Height([curve], 1099.9999995)", finite, 3, "A");
        Refuses("Height([curve], 1099.999999)", finite, "Invalid", "SpectrumWavelengthOutsideRange", 16, 11);
        Refuses("Height([curve], 1100, 1200.000001)", finite, "Invalid", "SpectrumBaselineAnchorOutsideRange", 22, 11);

        var huge = new SpectralPreviewReference("nm", "A", [new(250, -double.MaxValue), new(260, double.MaxValue)]);
        Refuses("Height([curve], 255)", huge, "Invalid", "NonFiniteResult", 16, 3);
        Refuses("Height([curve], 260, 250)", huge, "Invalid", "NonFiniteResult", 0, 6);
        Refuses("MaxHt([curve], 250, 260, 250)", huge, "Invalid", "NonFiniteResult", 0, 5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpectrumIndexSelectsOriginalOrdinalWithoutInterpolationOrChangingUnits(bool descending)
    {
        // The fixed single-spectrum Index branch reads pts[Math.round(position) - 1].
        SpectralPreviewPoint[] points = [new(250, -0d), new(252, -2.123456789012345), new(260, 1e-300)];
        if (descending) Array.Reverse(points);
        var spectrum = new SpectralPreviewReference("nm", descending ? "%T" : "A", points);
        foreach (var (position, ordinal) in new (string, int)[]
        {
            ("0.5", 0), ("+1", 0), ("1.4999999999999998", 0), ("1.5", 1), ("2.5", 2), ("3.4999999999999996", 2),
        })
        {
            var result = Evaluate($"iNdEx([CURVE], {position})", spectrum);
            Assert.Equal("Ready", result.State);
            Assert.Equal("Scalar", result.Shape);
            Assert.Equal("SampleCustom", result.Target);
            Assert.Equal(spectrum.YUnit, result.Unit);
            Assert.Equal(BitConverter.DoubleToInt64Bits(points[ordinal].Y!.Value),
                BitConverter.DoubleToInt64Bits(result.Scalar!.Value));
            Assert.Null(result.Rows);
            Assert.Null(result.Diagnostic);
        }

        // The same first fixture still interpolates by physical wavelength only in Yval.
        AssertOrdinate("Yval([curve], 251)", spectrum, -2.123456789012345 / 2);
    }

    [Fact]
    public void SpectrumIndexRequiresOneBoundValidatedSpectrumAndFiniteLiteralWithAnInRangeOrdinal()
    {
        var spectrum = new SpectralPreviewReference("nm", "A", [new(250, 7), new(252, 5), new(260, 1)]);
        foreach (var position in new[] { "0", "0.49999999999999994", "3.5", "1e308" })
            Refuses($"Index([curve], {position})", spectrum, "Invalid", "IndexOutOfRange", 15, position.Length);
        Refuses("Index([curve], -1)", spectrum, "Invalid", "IndexOutOfRange", 15, 1);
        Refuses("Index([curve], 1e999)", spectrum, "Invalid", "InvalidNumber", 15, 5);
        Refuses("Index([curve], [ordinal])", spectrum, "Invalid", "SpectrumPositionLiteralRequired", 15, 9);
        Refuses("Index([curve], 1 + 1)", spectrum, "Invalid", "SpectrumPositionLiteralRequired", 17, 1);
        Refuses("Index([curve], Npts([curve]))", spectrum, "Invalid", "SpectrumPositionLiteralRequired", 15, 4);
        Refuses("Index([curve])", spectrum, "Invalid", "WrongArgumentCount", 0, 5);
        Refuses("Index([curve], 1, 2)", spectrum, "Invalid", "WrongArgumentCount", 0, 5);
        Refuses("Index(5, 1)", spectrum, "Invalid", "SpectrumGeometryOperandRequired", 6, 1);
        Refuses("Index([other], 1)", spectrum, "Pending", "UnboundOperand", 6, 7);
        Refuses("Index([curve], 1)", spectrum with { Points = [new(250, 1), new(250, 2)] },
            "Invalid", "SpectrumGeometryInvalidAxis", 6, 7);
        Refuses("Index([curve], 1)", spectrum with { Points = [new(250, double.NegativeInfinity)] },
            "Invalid", "SpectrumGeometryInvalidPoints", 6, 7);
        Refuses("Index([curve], 1)", spectrum with { YUnit = "Counts" },
            "Invalid", "SpectrumGeometryUnsupportedSource", 6, 7);
        AssertOrdinate("Index([curve], 1)", spectrum with { Points = [new(250, 7)] }, 7);
    }

    [Fact]
    public void SpectrumIndexUsesStoredDescendingRowsOfTheRepositoryRedWineReplay()
    {
        var spectrum = ReadWineFixture("chianti-1");
        Assert.Equal(401, spectrum.Points.Count);
        Assert.Equal(520, spectrum.Points[260].X);
        AssertOrdinate("Index([curve], 261)", spectrum, .730004677);
        AssertOrdinate("Index([curve], 401)", spectrum, 1.107686057);
    }

    [Fact]
    public void CallerSuppliedSpectrumUsesTheSameNativeEvaluatorWithoutChangingNumericCatalogue()
    {
        SpectralPreviewPoint[] points = [new(252, 5), new(250, 1)];
        var sample = MethodEquationPreview.EvaluateSpectrum("Yval([curve], 251)", "curve", "%T", points);
        Assert.Equal("Ready", sample.State);
        Assert.Equal(3d, sample.Scalar);
        Assert.Equal("%T", sample.Unit);
        var unbound = MethodEquationPreview.Evaluate("Yval([curve], 251)", []);
        Assert.Equal("Pending", unbound.State);
        Assert.Equal("UnboundOperand", unbound.Diagnostic!.Code);
        var indexed = MethodEquationPreview.EvaluateSpectrum("Index([curve], 1)", "curve", "%T", points);
        Assert.Equal("Ready", indexed.State);
        Assert.Equal(5d, indexed.Scalar);
        Assert.Equal("%T", indexed.Unit);
        Assert.Equal(28, MethodEquationPreview.Functions.Count(spec => spec.SupportsOfflinePreview));
    }

    private static void AssertScalar(string formula, SpectralPreviewReference input, double expected, string? unit, int precision = 12)
    {
        var result = Evaluate(formula, input);
        Assert.Equal("Ready", result.State);
        Assert.Equal("Scalar", result.Shape);
        Assert.Equal(expected, result.Scalar!.Value, precision);
        Assert.Equal(unit, result.Unit);
        Assert.Null(result.Diagnostic);
        Assert.Null(result.Rows);
    }

    private static void AssertOrdinate(string formula, SpectralPreviewReference input, double expected)
    {
        var result = Evaluate(formula, input);
        Assert.Equal("Ready", result.State);
        Assert.Equal("Scalar", result.Shape);
        Assert.Equal(expected, result.Scalar!.Value, 12);
        Assert.Equal(input.YUnit, result.Unit);
        Assert.Null(result.Diagnostic);
        Assert.Null(result.Rows);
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
