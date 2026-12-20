using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Domain;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class SpectralTransformPreviewTests
{
    private static readonly Fixture Cases = JsonSerializer.Deserialize<Fixture>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "spectral-transform-preview.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } })!;

    [Fact]
    public void FrozenReferenceDisplayAgreesWithoutQuantizingTheComputedTrace()
    {
        foreach (var v in Cases.PositiveVectors)
        {
            var raw = v.Input.ToArray();
            var input = new SpectralTransformTrace(v.Input, X(v.XUnit), Y(v.YUnit));
            var result = v.Operation switch
            {
                "ConvertX" => SpectralTransforms.ConvertX(input, X(v.Target!), v.Delta!.Value),
                "ConvertY" => SpectralTransforms.ConvertY(input, Y(v.Target!)),
                "Interpolate" => SpectralTransforms.Interpolate(input, v.Start!.Value, v.End!.Value, v.Delta!.Value),
                _ => throw new InvalidOperationException(v.Name),
            };
            Assert.True(result.Issue is null, $"{v.Name}: {result.Issue}");
            var output = Assert.IsType<SpectralTransformTrace>(result.Output);
            Assert.Equal(X(v.OutputXUnit), output.XUnit);
            Assert.Equal(Y(v.OutputYUnit), output.YUnit);
            Assert.Equal(v.DerivedGrid, output.DerivedGrid);
            Assert.Equal(v.DerivedSignal, output.DerivedSignal);
            Assert.Equal<SpectralPreviewPoint>(raw, input.Points);
            Assert.Equal<SpectralPreviewPoint>(v.DisplayOutput, output.Points.Select(Display));
            Assert.All(output.Points.Zip(output.Points.Skip(1)), pair =>
                Assert.True(v.Operation == "ConvertY" || pair.First.X < pair.Second.X, v.Name));
            Assert.NotSame(input.Points, output.Points);
        }
    }

    [Fact]
    public void PeakRowsUseInputStepUnitsAndDeclaredGridPositionRatherThanMeasuredLabels()
    {
        var step = Guid.NewGuid();
        foreach (var v in Cases.PeakVectors)
        {
            var raw = v.Input.ToArray();
            var input = new SpectralTransformTrace(v.Input, X(v.XUnit), Y(v.YUnit), DerivedGrid: true, DerivedSignal: true);
            var result = SpectralTransforms.PeakTable(input, step,
                new(v.Start, v.End, v.Threshold, v.Peaks, v.Bases, v.RefinePosition, v.TopCount));
            Assert.True(result.Issue is null, $"{v.Name}: {result.Issue}");
            var table = Assert.IsType<SpectralPeakTable>(result.Output);
            Assert.Equal(step, table.StepId);
            Assert.Equal(input.XUnit, table.XUnit);
            Assert.Equal(input.YUnit, table.YUnit);
            Assert.True(table.DerivedGrid && table.DerivedSignal);
            Assert.Equal<SpectralPeakRow>(v.DisplayRows, table.Rows.Select(row =>
                row with { X = Display(row.X, 10_000), Y = Display(row.Y, 100_000) }));
            Assert.Equal<SpectralPreviewPoint>(raw, input.Points);
            var stepRows = table.Rows.ToArray();
            // A later physical conversion does not relabel or alter previously detected features.
            Assert.Equal(SpectralTransformYUnit.PercentTransmittance,
                SpectralTransforms.ConvertY(input, SpectralTransformYUnit.PercentTransmittance).Output!.YUnit);
            Assert.Equal(SpectralTransformYUnit.Absorbance, table.YUnit);
            Assert.Equal<SpectralPeakRow>(stepRows, table.Rows);
        }
    }

    [Fact]
    public void SharedNegativeVectorsRejectUnsupportedAxisOrdinateDomainAndExtrapolation()
    {
        foreach (var v in Cases.NegativeVectors.Where(x => x.KernelIssue is not null))
        {
            var source = SpectralTransforms.ReadSpectrum("Spectrum", v.XUnit == "s" ? "Second" : v.XUnit, v.YUnit, v.Input);
            var raw = v.Input.ToArray();
            var result = source.Output is null ? source : v.Step.Type switch
            {
                "ConvertY" => SpectralTransforms.ConvertY(source.Output, Y(v.Step.Parameters["unit"])),
                "Interpolate" => SpectralTransforms.Interpolate(source.Output, Number("start"), Number("end"), Number("delta")),
                _ => throw new InvalidOperationException(v.Name),
            };
            Assert.Null(result.Output);
            Assert.Equal(v.KernelIssue, result.Issue?.Code);
            Assert.Equal<SpectralPreviewPoint>(raw, v.Input);

            double Number(string key) => double.Parse(v.Step.Parameters[key], System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    [Theory]
    [InlineData("Image", "nm", "A")]
    [InlineData("EventMarker", "nm", "%T")]
    [InlineData(null, "nm", "A")]
    [InlineData("Spectrum", "Second", "A")]
    [InlineData("Spectrum", "Celsius", "A")]
    [InlineData("Spectrum", "nm", "Energy")]
    [InlineData("Spectrum", "nm", "Unknown")]
    [InlineData("Spectrum", "nm", "%R")]
    public void RecordedGateDoesNotInferDatasetAxisOrOrdinate(string? dataset, string xUnit, string yUnit)
    {
        var result = SpectralTransforms.ReadSpectrum(dataset, xUnit, yUnit, [new(200, .1), new(201, .2)]);
        Refused(result, "PreviewUnsupportedTransformSource");
    }

    [Fact]
    public void RecordedGateChecksOrderedFiniteAndPositiveInputAndNeverInventsData()
    {
        var source = SpectralTransforms.ReadSpectrum("Spectrum", "nm", "%T", [new(201, 30), new(200, 25)]);
        Assert.Null(source.Issue);
        Assert.Equal(SpectralTransformYUnit.PercentTransmittance, source.Output!.YUnit);
        Refused(SpectralTransforms.ReadSpectrum("Spectrum", "nm", "A", []), "PreviewInvalidTransformInput");
        Refused(SpectralTransforms.ReadSpectrum("Spectrum", "nm", "A", [new(200, null), new(201, .2)]), "PreviewInvalidTransformInput");
        Refused(SpectralTransforms.ReadSpectrum("Spectrum", "nm", "A", [new(double.NaN, 1)]), "PreviewInvalidTransformInput");
        Refused(SpectralTransforms.ReadSpectrum("Spectrum", "nm", "A", [new(200, double.PositiveInfinity)]), "PreviewInvalidTransformInput");
        Refused(SpectralTransforms.ReadSpectrum("Spectrum", "nm", "A", [new(0, 1), new(201, 2)]), "PreviewInvalidTransformInput");
        Refused(SpectralTransforms.ReadSpectrum("Spectrum", "nm", "A", [new(201, 1), new(201, 2)]), "PreviewInvalidTransformAxis");
        Refused(SpectralTransforms.ReadSpectrum("Spectrum", "nm", "A", [new(201, 1), new(203, 2), new(202, 3)]), "PreviewInvalidTransformAxis");
        Refused(SpectralTransforms.ReadSpectrum("Spectrum", "nm", "A", Enumerable.Range(1, 20001)
            .Select(i => new SpectralPreviewPoint(i, 1)).ToArray()), "PreviewInvalidTransformInput");
    }

    [Fact]
    public void ConversionNeverClipsOutOfDomainValuesOrQuantizesIdentities()
    {
        var input = Trace(new(201, 1.11111111), new(200, 2.22222222));
        Assert.Same(input, SpectralTransforms.ConvertX(input, SpectralTransformXUnit.Nm, 1).Output);
        Assert.Same(input, SpectralTransforms.ConvertY(input, SpectralTransformYUnit.Absorbance).Output);
        Refused(SpectralTransforms.ConvertY(Trace(new SpectralPreviewPoint(200, -2.01)), SpectralTransformYUnit.PercentTransmittance),
            "PreviewTransformOrdinateDomain");
        Refused(SpectralTransforms.ConvertY(Trace(new SpectralPreviewPoint(200, 5.01)), SpectralTransformYUnit.PercentTransmittance),
            "PreviewTransformOrdinateDomain");
        foreach (var y in new[] { -1, 0, .001, 10000.01 })
            Refused(SpectralTransforms.ConvertY(Trace(new SpectralPreviewPoint(200, y)) with
                { YUnit = SpectralTransformYUnit.PercentTransmittance }, SpectralTransformYUnit.Absorbance), "PreviewTransformOrdinateDomain");
        Refused(SpectralTransforms.ConvertX(input with { XUnit = (SpectralTransformXUnit)9 }, SpectralTransformXUnit.Nm, 1),
            "PreviewUnsupportedTransformUnit");
        Refused(SpectralTransforms.ConvertX(input, SpectralTransformXUnit.Angstrom, .00001), "PreviewInvalidTransformParameter");
        Refused(SpectralTransforms.ConvertX(input, SpectralTransformXUnit.Angstrom, double.NaN), "PreviewInvalidTransformParameter");
        Refused(SpectralTransforms.ConvertX(Trace(new(double.Epsilon, 1), new(double.Epsilon * 2, 2)),
            SpectralTransformXUnit.Micrometre, .0001), "PreviewTransformCoordinateResolution");
    }

    [Fact]
    public void InterpolationRejectsExtrapolationInvalidIntervalsAndGridOversizingWithoutChangingSpacing()
    {
        var input = Trace(new(200, 1), new(400, 2));
        Refused(SpectralTransforms.Interpolate(input, 199.999998, 400, 1), "PreviewTransformExtrapolation");
        Refused(SpectralTransforms.Interpolate(input, 300, 401, 1), "PreviewTransformExtrapolation");
        Refused(SpectralTransforms.Interpolate(input, 200, double.NaN, 1), "PreviewTransformExtrapolation");
        Refused(SpectralTransforms.Interpolate(input, 200, 250, 51), "PreviewInvalidTransformParameter");
        Refused(SpectralTransforms.Interpolate(input, 200, 200, .01), "PreviewInvalidTransformParameter");
        Refused(SpectralTransforms.Interpolate(input, 200, 400, .009), "PreviewInvalidTransformParameter");
        Refused(SpectralTransforms.Interpolate(input, 200, 400, .01), "PreviewTransformGridLimit");
        var maxGrid = SpectralTransforms.Interpolate(input, 199.9999995, 400.0000005, .02);
        Assert.Null(maxGrid.Issue);
        Assert.Equal(10001, maxGrid.Output!.Points.Count);
        Assert.Equal(200.02, maxGrid.Output.Points[1].X);
        Assert.Equal(400, maxGrid.Output.Points[^1].X);
        Refused(SpectralTransforms.Interpolate(Trace(new(200, -double.MaxValue), new(201, double.MaxValue)),
            200, 201, .5), "PreviewNonFiniteOutput");
    }

    [Fact]
    public void PeakTableSeparatesInsufficientIncompatibleAndEmptyResultCases()
    {
        var step = Guid.NewGuid();
        var options = new SpectralPeakOptions(200, 210, .1, Peaks: true, Bases: false, RefinePosition: true);
        Refused(SpectralTransforms.PeakTable(Trace(new(200, 0), new(201, 1)), step, options), "PreviewInvalidTransformInput");
        var uneven = Trace(new(200, 0), new(201, 1), new(203, 4), new(204, 2), new(210, 0));
        var rejected = SpectralTransforms.PeakTable(uneven, step, options);
        Refused(rejected, "PreviewPeakRefinementGrid");
        Assert.Equal(step, rejected.Issue!.StepId);
        Assert.Equal(SpectralPeakPosition.CurrentGridPoint,
            Assert.Single(SpectralTransforms.PeakTable(uneven, step, options with { RefinePosition = false }).Output!.Rows).Position);
        Assert.Empty(SpectralTransforms.PeakTable(uneven, step, options with { Threshold = 10 }).Output!.Rows);
        foreach (var changed in new[] { options with { End = 211 }, options with { Peaks = false },
                     options with { Threshold = 10.01 }, options with { TopCount = 0 }, options with { TopCount = 200 } })
            Refused(SpectralTransforms.PeakTable(uneven, step, changed), "PreviewInvalidPeakTableParameter");

        var tie = Trace([.. new[] { 0, 1, 2, 1, 0, 1, 2, 1, 0 }.Select((y, i) => new SpectralPreviewPoint(200 + i, y))]);
        Assert.Equal([202d, 206d], SpectralTransforms.PeakTable(tie, step, options with { End = 208 }).Output!.Rows.Select(r => r.X));
        var ranged = Trace(new(200, 0), new(201, 1), new(202, 4), new(203, 2), new(204, 0));
        var sole = Assert.Single(SpectralTransforms.PeakTable(ranged, step, options with { Start = 202, End = 202 }).Output!.Rows);
        Assert.Equal((202d, SpectralPeakPosition.CurrentGridPoint), (sole.X, sole.Position));
    }

    [Fact]
    public void ComposedResamplingDoesNotExpandSupportToRoundedCoordinateLabels()
    {
        var original = Trace(new(200.000049, .123456789), new(200.999951, .987654321));
        var projected = SpectralTransforms.Interpolate(original, 200.000049, 200.999951, .5);
        Assert.Null(projected.Issue);
        var result = projected.Output!;
        Assert.Equal([200.000049, 200.500049, 200.999951], result.Points.Select(p => p.X));
        Assert.Equal(original.Points[0], result.Points[0]);
        Assert.Equal(original.Points[^1], result.Points[^1]);
        Assert.Equal(200d, Display(result.Points[0].X, 10_000));
        Assert.Equal(201d, Display(result.Points[^1].X, 10_000));
        Refused(SpectralTransforms.Interpolate(result, 200, 200.5, .1), "PreviewTransformExtrapolation");
        Refused(SpectralTransforms.Interpolate(result, 200.5, 201, .1), "PreviewTransformExtrapolation");

        // The selected endpoints may be clamped inside the real support, but never extend it.
        var near = SpectralTransforms.Interpolate(result, 200.0000485, 200.9999515, .5).Output!;
        Assert.Equal(result.Points[0], near.Points[0]);
        Assert.Equal(result.Points[^1], near.Points[^1]);
    }

    [Fact]
    public void SubDisplayCoordinateSpacingAndDistinctEndpointSignalsSurviveConversion()
    {
        var input = Trace(new(200, 1.123456789), new(200.0001, 2.234567891));
        var micrometres = SpectralTransforms.ConvertX(input, SpectralTransformXUnit.Micrometre, .0001).Output!;
        Assert.Equal<SpectralPreviewPoint>(input.Points.Select(p => p with { X = p.X / 1_000 }), micrometres.Points);
        Assert.Equal(Display(micrometres.Points[0].X, 10_000), Display(micrometres.Points[1].X, 10_000));
        Assert.True(micrometres.DerivedGrid && micrometres.DerivedSignal);

        var thinner = Trace(new(200, 1), new(200.0000001, 2));
        var converted = SpectralTransforms.ConvertX(thinner, SpectralTransformXUnit.Micrometre, .0001).Output!;
        Assert.Equal<SpectralPreviewPoint>([new(200d / 1000, 1), new(200.0000001 / 1000, 2)], converted.Points);
        var convertedY = SpectralTransforms.ConvertY(input, SpectralTransformYUnit.PercentTransmittance).Output!;
        Assert.Equal(input.Points.Select(p => p.X), convertedY.Points.Select(p => p.X));
        Assert.Equal(100 * Math.Pow(10, -1.123456789), convertedY.Points[0].Y);
    }

    [Fact]
    public void PeakRowsStayInExactWindowAndNeverRoundARealGridPointOffTheGrid()
    {
        var step = Guid.NewGuid();
        var source = Trace(new(200.000049, 0), new(201.000049, 2), new(202.000049, 5.123456789),
            new(203.000049, 3), new(204.000049, 0));
        var narrow = new SpectralPeakOptions(202.000049, 202.000051, .1, Peaks: true, Bases: false, RefinePosition: false);
        var actual = Assert.Single(SpectralTransforms.PeakTable(source, step, narrow).Output!.Rows);
        Assert.Equal(new SpectralPeakRow(202.000049, 5.123456789, SpectralPeakKind.Peak, SpectralPeakPosition.CurrentGridPoint), actual);
        Assert.Equal(202d, Display(actual.X, 10_000)); // A label, never the selectable chart position.
        var fallback = Assert.Single(SpectralTransforms.PeakTable(source, step, narrow with { RefinePosition = true }).Output!.Rows);
        Assert.Equal(actual, fallback); // Estimate falls outside the exact window.
        var refined = Assert.Single(SpectralTransforms.PeakTable(source, step,
            narrow with { RefinePosition = true, End = 202.5 }).Output!.Rows);
        Assert.InRange(refined.X, 202.000049, 202.5);
        Assert.True(refined.X > actual.X && refined.Y > actual.Y);
        Assert.Equal(SpectralPeakPosition.QuadraticEstimate, refined.Position);

        var candidateHeights = new[] { 0, 1, 2.0000011, 1, 0, 1, 2.0000012, 1, 0 };
        var ranking = Trace([.. candidateHeights.Select((y, i) => new SpectralPreviewPoint(200 + i, y))]);
        var best = Assert.Single(SpectralTransforms.PeakTable(ranking, step,
            narrow with { Start = 200, End = 208, TopCount = 1 }).Output!.Rows);
        Assert.Equal(206d, best.X); // Both label values read 2.00000, but ranking uses exact heights.
        Assert.Equal(2.0000012, best.Y);
    }

    private static SpectralPreviewPoint Display(SpectralPreviewPoint point) =>
        new(Display(point.X, 10_000), Display(point.Y!.Value, 100_000));

    // Test-only reference presentation projection: actual trace and peak coordinates never use it.
    private static double Display(double value, double scale)
    {
        var absolute = Math.Abs(value);
        var scaled = absolute * scale;
        var floor = Math.Floor(scaled);
        var fraction = scaled - floor;
        var increase = fraction > .5 || fraction == .5 && Math.FusedMultiplyAdd(absolute, scale, -scaled) >= 0;
        return Math.CopySign((floor + (increase ? 1 : 0)) / scale, value);
    }

    private static SpectralTransformTrace Trace(params SpectralPreviewPoint[] points) =>
        new(points, SpectralTransformXUnit.Nm, SpectralTransformYUnit.Absorbance);
    private static void Refused<T>((T? Output, SpectralPreviewIssue? Issue) result, string code) where T : class
    {
        Assert.Null(result.Output);
        Assert.Equal(code, result.Issue?.Code);
    }
    private static SpectralTransformXUnit X(string unit) => unit switch
    {
        "nm" => SpectralTransformXUnit.Nm, "cm-1" => SpectralTransformXUnit.Wavenumber,
        "um" => SpectralTransformXUnit.Micrometre, "A" => SpectralTransformXUnit.Angstrom,
        _ => throw new InvalidOperationException(unit),
    };
    private static SpectralTransformYUnit Y(string unit) => unit switch
    {
        "A" => SpectralTransformYUnit.Absorbance, "%T" => SpectralTransformYUnit.PercentTransmittance,
        _ => throw new InvalidOperationException(unit),
    };

    private sealed record Fixture(IReadOnlyList<Vector> PositiveVectors, IReadOnlyList<PeakVector> PeakVectors,
        IReadOnlyList<NegativeVector> NegativeVectors);
    private sealed record NegativeVector(string Name, IReadOnlyList<SpectralPreviewPoint> Input, string XUnit, string YUnit,
        FailureStep Step, string? KernelIssue);
    private sealed record FailureStep(string Type, Dictionary<string, string> Parameters);
    private sealed record Vector(string Name, string Operation, IReadOnlyList<SpectralPreviewPoint> Input, string XUnit, string YUnit,
        string? Target, double? Start, double? End, double? Delta, string OutputXUnit, string OutputYUnit,
        bool DerivedGrid, bool DerivedSignal, IReadOnlyList<SpectralPreviewPoint> DisplayOutput);
    private sealed record PeakVector(string Name, IReadOnlyList<SpectralPreviewPoint> Input, string XUnit, string YUnit,
        double Start, double End, double Threshold, bool Peaks, bool Bases, bool RefinePosition, int? TopCount,
        IReadOnlyList<SpectralPeakRow> DisplayRows);
}
