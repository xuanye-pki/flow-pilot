using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class MethodEquationTrigPreviewTests
{
    private static readonly IMethodEquationPreview MethodEquationPreview = new MethodEquationPreviewService();
    // Spectrum UV 95cca4f equationEngine.ts maps these names to JS Math; these are independent known numeric vectors.
    [Theory]
    [InlineData("Sin(Pi()/2)", 1d)]
    [InlineData("Cos(Pi())", -1d)]
    [InlineData("Tan(Pi()/4)", 1d)]
    [InlineData("Asin(1)", Math.PI / 2)]
    [InlineData("Asin(-1)", -Math.PI / 2)]
    [InlineData("Acos(-1)", Math.PI)]
    [InlineData("Acos(1)", 0d)]
    [InlineData("Atan(1)", Math.PI / 4)]
    [InlineData("Sinh(Ln(2))", .75d)]
    [InlineData("Cosh(Ln(2))", 1.25d)]
    [InlineData("Tanh(Ln(2))", .6d)]
    [InlineData("Asinh(.75)", .6931471805599453)]
    [InlineData("Acosh(1.25)", .6931471805599453)]
    [InlineData("Acosh(1)", 0d)]
    [InlineData("Atanh(.6)", .6931471805599453)]
    [InlineData("Atan2(1,-1)", 3 * Math.PI / 4)]
    [InlineData("Atan2(-1,1)", -Math.PI / 4)]
    [InlineData("Atan2(-1,-1)", -3 * Math.PI / 4)]
    [InlineData("Atan2(0,-1)", Math.PI)]
    [InlineData("Atan2(-0,-1)", -Math.PI)]
    [InlineData("Atan2(-0,-0)", -Math.PI)]
    [InlineData("Asin(Sin(Pi()/6))", Math.PI / 6)]
    public void RadiansPrincipalAnglesHyperbolicPairsAndQuadrants(string formula, double expected)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal("Ready", result.State);
        Assert.Equal("Scalar", result.Shape);
        Assert.Equal("SampleCustom", result.Target);
        Assert.Null(result.Unit);
        Assert.Equal(expected, result.Scalar!.Value, 12);
    }

    [Theory]
    [InlineData("  Asin(1.0000000001)", "InvalidNumericDomain", 4)]
    [InlineData("  Acos(-1.0000000001)", "InvalidNumericDomain", 4)]
    [InlineData("  Acosh(0.9999999999)", "InvalidNumericDomain", 5)]
    [InlineData("  Atanh(1)", "InvalidNumericDomain", 5)]
    [InlineData("  Atanh(-1)", "InvalidNumericDomain", 5)]
    [InlineData("  Sinh(1000)", "NonFiniteResult", 4)]
    [InlineData("  Cosh(-1000)", "NonFiniteResult", 4)]
    [InlineData("  Atan2(1)", "WrongArgumentCount", 5)]
    [InlineData("  Sin(1,2)", "WrongArgumentCount", 3)]
    public void UndefinedInfiniteOrMisSizedCallsReportTheirOwnExactSpans(string formula, string code, int length)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal("Invalid", result.State);
        Assert.Null(result.Scalar);
        Assert.Equal(code, result.Diagnostic!.Code);
        Assert.Equal((2, length), (result.Diagnostic.Start, result.Diagnostic.Length));
    }

    [Fact]
    public void PeriodicAndLargeAcceptedArgumentsRemainFiniteAndPreserveNegativeZero()
    {
        var justInside = MethodEquationPreview.Evaluate("Atanh(.9999999999999999)", []);
        Assert.Equal("Ready", justInside.State);
        Assert.True(justInside.Scalar is > 18 and < 20);
        Assert.InRange(MethodEquationPreview.Evaluate("Tan(Pi()/2)", []).Scalar!.Value, 1e15, 1e18);
        Assert.InRange(MethodEquationPreview.Evaluate("Sinh(700)", []).Scalar!.Value, 1e303, 1e304);
        Assert.InRange(MethodEquationPreview.Evaluate("Acosh(1.7976931348623157e308)", []).Scalar!.Value, 710, 711);
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(MethodEquationPreview.Evaluate("Sin(-0)", []).Scalar!.Value));
    }

    [Fact]
    public void Atan2AlignsStableRowsAndBroadcastsOnlyDimensionlessNumericOperands()
    {
        var y = Series("Y", "Standard", [new("r1", 1), new("r2", -0.0), new("r3", null), new("r4", -1)], isResult: true);
        var x = Series("X", "Standard", [new("r3", -1), new("r4", 1), new("r2", -1), new("r1", -1)]);
        var paired = MethodEquationPreview.Evaluate("Atan2([Y],[X])", [y, x]);
        Assert.Equal("StandardResult", paired.Target);
        Assert.Equal("NumericSeries", paired.Shape);
        Assert.Equal(new[] { "r1", "r2", "r3", "r4" }, paired.Rows!.Select(row => row.SampleId));
        Assert.Equal(3 * Math.PI / 4, paired.Rows![0].Value!.Value, 12);
        Assert.Equal(-Math.PI, paired.Rows[1].Value!.Value, 12);
        Assert.Equal("MissingNumericValue", paired.Rows[2].Diagnostic!.Code);
        Assert.Equal((6, 3), (paired.Rows[2].Diagnostic!.Start, paired.Rows[2].Diagnostic!.Length));
        Assert.Equal(-Math.PI / 4, paired.Rows[3].Value!.Value, 12);

        var scale = MethodEquationPreview.Evaluate("Atan2([Y],-1)", [y]);
        Assert.Equal("StandardResult", scale.Target);
        Assert.Equal(-Math.PI, scale.Rows![1].Value!.Value, 12);
        Assert.Equal("MissingNumericValue", scale.Rows[2].Diagnostic!.Code);
        var incompatible = MethodEquationPreview.Evaluate("Atan2([Y],[X])", [y, x with { Scope = "Sample" }]);
        Assert.Equal("Pending", incompatible.State);
        Assert.Equal("IncompatibleScopes", incompatible.Diagnostic!.Code);
        var unit = MethodEquationPreview.Evaluate("Atan2([Y],[X])", [y, x with { Unit = "nm" }]);
        Assert.Equal("DimensionlessInputRequired", unit.Diagnostic!.Code);
        Assert.Equal((0, 5), (unit.Diagnostic.Start, unit.Diagnostic.Length));
        Assert.Equal("DimensionlessInputRequired",
            MethodEquationPreview.Evaluate("Sin([Y])", [y with { Unit = "deg" }]).Diagnostic!.Code);
    }

    [Fact]
    public void InverseTrigRowsKeepDistinctMissingDomainAndValidResults()
    {
        var series = Series("样品😀", "Sample", [new("r1", 2), new("r2", null), new("r3", 1)]);
        var result = MethodEquationPreview.Evaluate("  Acos([样品😀])", [series]);
        Assert.Equal("Sample", result.Target);
        Assert.Null(result.Unit);
        Assert.Null(result.Rows![0].Value);
        Assert.Equal("InvalidNumericDomain", result.Rows[0].Diagnostic!.Code);
        Assert.Equal((2, 4), (result.Rows[0].Diagnostic!.Start, result.Rows[0].Diagnostic!.Length));
        Assert.Null(result.Rows[1].Value);
        Assert.Equal("MissingNumericValue", result.Rows[1].Diagnostic!.Code);
        Assert.Equal((7, 6), (result.Rows[1].Diagnostic!.Start, result.Rows[1].Diagnostic!.Length));
        Assert.Equal(0d, result.Rows[2].Value);
        Assert.Null(result.Rows[2].Diagnostic);
    }

    private static EquationPreviewInput Series(string name, string scope, EquationPreviewRow[] rows, bool isResult = false) =>
        new(name, scope, null, isResult, true, null, rows);
}
