using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class MethodEquationSeriesPreviewTests
{
    private static readonly IMethodEquationPreview MethodEquationPreview = new MethodEquationPreviewService();
    [Fact]
    public void YvalReturnsTheTypedNumericPositionInFrozenEq703()
    {
        // Spectrum UV EQ-703: Factor.Sample [6, 12] -> scalar 6, SampleCustom.
        var series = Series("Factor.Sample", "Sample", [new("s-z", 6), new("s-a", 12)]);
        var result = MethodEquationPreview.Evaluate("Yval([Factor.Sample],1)", [series]);
        Assert.Equal("Ready", result.State);
        Assert.Equal("Scalar", result.Shape);
        Assert.Equal("SampleCustom", result.Target);
        Assert.Equal(6d, result.Scalar);
        Assert.Null(result.Rows);
        Assert.Null(result.Diagnostic);
    }

    [Fact]
    public void YvalTakesPositionFromAUnitlessScalarAndScopeAndUnitFromTheSeries()
    {
        var rows = new EquationPreviewRow[] { new("r-z", 6), new("r-a", 0), new("r-b", null) };
        var series = Series("Values", "Standard", rows, "Abs");
        var position = new EquationPreviewInput("Position", "Sample", null, false, true, 1.5, null);
        var result = MethodEquationPreview.Evaluate("yVaL([Values],[Position])", [series, position]);
        Assert.Equal("Ready", result.State);
        Assert.Equal("StandardCustom", result.Target);
        Assert.Equal("Standard", result.Scope);
        Assert.Equal("Scalar", result.Shape);
        Assert.Equal("Abs", result.Unit);
        Assert.Equal(0d, result.Scalar);
        Assert.Null(result.Rows);
        Assert.Null(result.Diagnostic);
    }

    [Theory]
    [InlineData("0.5", 6d)]
    [InlineData("1", 6d)]
    [InlineData("1.4999999999999998", 6d)]
    [InlineData("2.5", 12d)]
    [InlineData("3.4999999999999996", 12d)]
    public void PositionalLookupUsesOneBasedPinnedRoundingAndSuppliedOrder(string position, double expected)
    {
        var input = Series("Values", "Standard", [new("r-z", 6), new("r-b", null), new("r-a", 12)], "Abs");
        foreach (var function in new[] { "Index", "Yval" })
        {
            var result = MethodEquationPreview.Evaluate($"{function}([Values], {position})", [input]);
            Assert.Equal("Ready", result.State);
            Assert.Equal("StandardCustom", result.Target);
            Assert.Equal("Scalar", result.Shape);
            Assert.Equal("Abs", result.Unit);
            Assert.Equal(expected, result.Scalar!.Value);
        }
    }

    [Theory]
    [InlineData("-0", "IndexOutOfRange")]
    [InlineData("0.49999999999999994", "IndexOutOfRange")]
    [InlineData("3.5", "IndexOutOfRange")]
    [InlineData("1.7976931348623157e308", "IndexOutOfRange")]
    [InlineData("1.5", "MissingNumericValue")]
    [InlineData("2", "MissingNumericValue")]
    public void PositionalLookupSeparatesMissingSlotsAndInvalidPositions(string position, string issue)
    {
        var data = Series("Values", "Sample", [new("r-z", 6), new("r-b", null), new("r-a", 12)]);
        foreach (var function in new[] { "Index", "Yval" })
        {
            var prefix = $"  {function}([Values], ";
            var result = MethodEquationPreview.Evaluate(prefix + position + ")", [data]);
            Assert.Equal("Invalid", result.State);
            Assert.Equal("SampleCustom", result.Target);
            Assert.Null(result.Scalar);
            Assert.Equal(issue, result.Diagnostic!.Code);
            if (issue == "IndexOutOfRange")
                Assert.Equal((prefix.Length, position.StartsWith('-') ? 1 : position.Length),
                    (result.Diagnostic.Start, result.Diagnostic.Length));
            else Assert.Equal((prefix.IndexOf('['), 8), (result.Diagnostic.Start, result.Diagnostic.Length));
        }
    }

    [Theory]
    [InlineData("Index")]
    [InlineData("Yval")]
    public void PositionalLookupRequiresExplicitSupportedShapesAndDoesNotResolveByNameOrSortIds(string function)
    {
        var values = Series("A", "Sample", [new("r2", 2), new("r1", 1)]);
        var scalarPosition = new EquationPreviewInput("Position", "Sample", null, false, true, 1d, null);
        var result = MethodEquationPreview.Evaluate($"{function}([A],[Position])", [values, scalarPosition]);
        Assert.Equal(2d, result.Scalar);
        Assert.Equal("NumericSeriesRequired", MethodEquationPreview.Evaluate($"{function}(3,1)", []).Diagnostic!.Code);
        var seriesPosition = MethodEquationPreview.Evaluate($"{function}([A],[A])", [values]);
        Assert.Equal("Unsupported", seriesPosition.State);
        Assert.Equal("ScalarPositionRequired", seriesPosition.Diagnostic!.Code);
        Assert.Equal((function.Length + 5, 3), (seriesPosition.Diagnostic.Start, seriesPosition.Diagnostic.Length));
        var wrongUnit = MethodEquationPreview.Evaluate($"{function}([A],[Position])", [values, scalarPosition with { Unit = "nm" }]);
        Assert.Equal("DimensionlessInputRequired", wrongUnit.Diagnostic!.Code);
        var missing = MethodEquationPreview.Evaluate($"{function}([A],[Position])", [values, scalarPosition with { Scalar = null }]);
        Assert.Equal("MissingNumericValue", missing.Diagnostic!.Code);
        var pending = MethodEquationPreview.Evaluate($"{function}([A],[Position])", [values]);
        Assert.Equal("Pending", pending.State);
        Assert.Equal("UnboundOperand", pending.Diagnostic!.Code);
        var empty = Series("A", "Sample", []);
        Assert.Equal("IndexOutOfRange", MethodEquationPreview.Evaluate($"{function}([A],1)", [empty]).Diagnostic!.Code);
    }

    [Fact]
    public void CorrelationAndGradientPairOnlyFiniteRowsWithTheSameOrdinalId()
    {
        // Spectrum UV EQ-404. Reversing rows and opposite missing values stymies positional zipping.
        var x = Series("X", "Sample", [new("s4", 4), new("s2", 2), new("s1", 1), new("s3", null)]);
        var y = Series("Y", "Sample", [new("s3", 30), new("s1", 10), new("s4", 40), new("s2", null)]);
        var gradient = MethodEquationPreview.Evaluate("Gradient([X],[Y])", [x, y]);
        Assert.Equal("Ready", gradient.State);
        Assert.Equal("Scalar", gradient.Shape);
        Assert.Equal("SampleCustom", gradient.Target);
        Assert.Equal(10d, gradient.Scalar!.Value, 12);
        Assert.Equal(.1d, MethodEquationPreview.Evaluate("Gradient([Y],[X])", [x, y]).Scalar!.Value, 12);
        Assert.Equal(1d, MethodEquationPreview.Evaluate("Correl([X],[Y])", [x, y]).Scalar!.Value, 12);
        var negatives = y with { Rows = [new("s4", -40), new("s1", -10), new("s3", -30)] };
        Assert.Equal(-1d, MethodEquationPreview.Evaluate("Correl([X],[Y])", [x, negatives]).Scalar!.Value, 12);
        var narrow = x with { Scope = "All", Rows = [..x.Rows!, new("no-sample", 700)] };
        Assert.Equal(10d, MethodEquationPreview.Evaluate("Gradient([X],[Y])", [narrow, y]).Scalar!.Value, 12);
        Assert.Equal("StandardCustom", MethodEquationPreview.Evaluate("Correl([X],[Y])",
            [x with { Scope = "Standard" }, y with { Scope = "Standard" }]).Target);
        var differentIdCase = y with { Rows = [new("S1", 10), new("s4", 40)] };
        Assert.Equal("InsufficientNumericPairs", MethodEquationPreview.Evaluate("Correl([X],[Y])", [x, differentIdCase]).Diagnostic!.Code);
        var blankCannotBroadcast = MethodEquationPreview.Evaluate("Gradient([X],[Y])", [x, y with { Scope = "Blank" }]);
        Assert.Equal("Pending", blankCannotBroadcast.State);
        Assert.Equal("IncompatibleScopes", blankCannotBroadcast.Diagnostic!.Code);
        var unit = MethodEquationPreview.Evaluate("Correl([X],[Y])", [x, y with { Unit = "nm" }]);
        Assert.Equal("DimensionlessInputRequired", unit.Diagnostic!.Code);
        Assert.Equal((11, 3), (unit.Diagnostic.Start, unit.Diagnostic.Length));
    }

    [Fact]
    public void ValidZeroSlopeIsDistinctFromUndefinedOrNumericallyUnsafeReductions()
    {
        var x = Series("X", "Sample", [new("s1", 1), new("s2", 2)]);
        var constant = Series("Y", "Sample", [new("s1", 3), new("s2", 3)]);
        var validZero = MethodEquationPreview.Evaluate("Gradient([X],[Y])", [x, constant]);
        Assert.Equal("Ready", validZero.State);
        Assert.Equal(0d, validZero.Scalar);
        Assert.Null(validZero.Diagnostic);
        var badPredictor = MethodEquationPreview.Evaluate("  Gradient([Y],[X])", [x, constant]);
        Assert.Equal("Invalid", badPredictor.State);
        Assert.Null(badPredictor.Scalar);
        Assert.Equal("UndefinedGradient", badPredictor.Diagnostic!.Code);
        Assert.Equal((2, 8), (badPredictor.Diagnostic.Start, badPredictor.Diagnostic.Length));
        Assert.Equal("UndefinedCorrelation", MethodEquationPreview.Evaluate("Correl([X],[Y])", [x, constant]).Diagnostic!.Code);

        var small = x with { Rows = [new("s1", 1e-8), new("s2", 2e-8)] };
        Assert.Equal("UndefinedGradient", MethodEquationPreview.Evaluate("Gradient([X],[Y])", [small, constant]).Diagnostic!.Code);
        Assert.Equal("UndefinedCorrelation", MethodEquationPreview.Evaluate("Correl([X],[X])", [small]).Diagnostic!.Code);
        var huge = x with { Rows = [new("s1", 1e100), new("s2", 2e100)] };
        Assert.Equal(1d, MethodEquationPreview.Evaluate("Correl([X],[X])", [huge]).Scalar!.Value, 12);
        Assert.Equal(1d, MethodEquationPreview.Evaluate("Gradient([X],[X])", [huge]).Scalar!.Value, 12);
        var overflow = x with { Rows = [new("s1", -1e308), new("s2", 1e308)] };
        Assert.Equal("NonFiniteResult", MethodEquationPreview.Evaluate("Correl([X],[X])", [overflow]).Diagnostic!.Code);
        Assert.Equal("NonFiniteResult", MethodEquationPreview.Evaluate("Gradient([X],[X])", [overflow]).Diagnostic!.Code);
        Assert.Equal("InsufficientNumericPairs", MethodEquationPreview.Evaluate("Gradient([X],[Y])",
            [x, constant with { Rows = [new("s1", 3), new("other", 3)] }]).Diagnostic!.Code);
        Assert.Equal("NumericSeriesRequired", MethodEquationPreview.Evaluate("Gradient(3,[Y])", [constant]).Diagnostic!.Code);
    }

    [Fact]
    public void LargeOriginsDoNotInventVarianceOrEraseARealZeroSlope()
    {
        const double offset = 100000000000000.1;
        var constant = Series("C", "Sample", [new("s1", offset), new("s2", offset), new("s3", offset)]);
        var varying = Series("V", "Sample", [new("s1", 0), new("s2", 1), new("s3", 2)]);
        var highlyOffset = Series("H", "Sample",
            [new("s1", offset), new("s2", offset), new("s3", 100000000000000.11)]);
        Assert.Equal("UndefinedGradient", MethodEquationPreview.Evaluate("Gradient([C],[V])", [constant, varying]).Diagnostic!.Code);
        Assert.Equal("UndefinedCorrelation", MethodEquationPreview.Evaluate("Correl([C],[V])", [constant, varying]).Diagnostic!.Code);
        Assert.Equal("UndefinedCorrelation", MethodEquationPreview.Evaluate("Correl([V],[C])", [varying, constant]).Diagnostic!.Code);
        Assert.Equal("UndefinedCorrelation", MethodEquationPreview.Evaluate("Correl([H],[C])", [highlyOffset, constant]).Diagnostic!.Code);
        var zero = MethodEquationPreview.Evaluate("Gradient([H],[C])", [highlyOffset, constant]);
        Assert.Equal("Ready", zero.State);
        Assert.Equal(0d, zero.Scalar);
        Assert.Null(zero.Diagnostic);

        var smallDifferences = Series("X", "Sample",
            [new("s1", offset), new("s2", offset + .03125), new("s3", offset + .0625)]);
        Assert.Equal(32d, MethodEquationPreview.Evaluate("Gradient([X],[V])", [smallDifferences, varying]).Scalar!.Value, 12);
        Assert.Equal(1d, MethodEquationPreview.Evaluate("Correl([X],[V])", [smallDifferences, varying]).Scalar!.Value, 12);
    }

    [Fact]
    public void PerfectCorrelationStaysExactlyInsidePearsonBounds()
    {
        var x = Series("X", "Sample", Enumerable.Range(0, 17).Select(i => new EquationPreviewRow($"s{i}", i)).ToArray());
        var negative = Series("Y", "Sample", Enumerable.Range(0, 17).Reverse().Select(i => new EquationPreviewRow($"s{i}", -i)).ToArray());
        Assert.Equal(1d, MethodEquationPreview.Evaluate("Correl([X],[X])", [x]).Scalar);
        Assert.Equal(-1d, MethodEquationPreview.Evaluate("Correl([X],[Y])", [x, negative]).Scalar);
    }

    private static EquationPreviewInput Series(string name, string scope, EquationPreviewRow[] rows, string? unit = null) =>
        new(name, scope, unit, false, true, null, rows);
}
