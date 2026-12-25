using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class MethodEquationPreviewTests
{
    private static readonly IMethodEquationPreview MethodEquationPreview = new MethodEquationPreviewService();
    [Theory]
    [InlineData("2 + 3 * -4", -10d)]
    [InlineData("(2+3)*4/2", 10d)]
    [InlineData("8/4/2", 1d)]
    [InlineData("-(-2)+.5e1", 7d)]
    [InlineData("pI()*2", 6.283185307179586)]
    [InlineData("Sqr(-3) + Sqrt(16) + LN(1) + EXP(0)", 14d)]
    [InlineData("Log(100) + log(8, 2)", 5d)]
    [InlineData("Min(9,5,7) + MAX(-3,-9)", 2d)]
    [InlineData("Max(1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16)", 16d)]
    public void NumericSubsetHasClosedSignaturesAndDeterministicPrecedence(string formula, double expected)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal("Ready", result.State);
        Assert.Equal("SampleCustom", result.Target);
        Assert.Null(result.Rows);
        Assert.Equal(expected, result.Scalar!.Value, 12);
    }

    // Spectrum UV 95cca4f: equationEngine.ts parsePower/parseUnary and applyBinaryOpScalar.
    [Theory]
    [InlineData("2^3^2", 512d)]
    [InlineData("(2^3)^2", 64d)]
    [InlineData("-2^2", 4d)]
    [InlineData("-(2^2)", -4d)]
    [InlineData("2^-2", .25d)]
    [InlineData("2*3^2", 18d)]
    [InlineData("0^0", 1d)]
    [InlineData("(-2)^3", -8d)]
    public void PowerMatchesPinnedNumericPrecedence(string formula, double expected)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal("Ready", result.State);
        Assert.Equal(expected, result.Scalar);
        Assert.Null(result.Unit);
        Assert.Null(result.Diagnostic);
    }

    [Theory]
    [InlineData("0^-1", "InvalidNumericDomain", 1)]
    [InlineData("(-4)^0.5", "InvalidNumericDomain", 4)]
    [InlineData("1e308^2", "NonFiniteResult", 5)]
    public void PowerRefusesNonfiniteResultsAtTheOperator(string formula, string code, int start)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal("Invalid", result.State);
        Assert.Null(result.Scalar);
        Assert.Equal(code, result.Diagnostic!.Code);
        Assert.Equal((start, 1), (result.Diagnostic.Start, result.Diagnostic.Length));
    }

    [Fact]
    public void PowerKeepsOrdinalRowAlignmentMissingValuesAndUtf16OperatorOffsets()
    {
        var left = Series("𝐀", "Sample", null, [("third", 2), ("second", -4), ("first", 0), ("missing", 4)]);
        var right = Series("B", "Sample", null, [("first", 0), ("second", .5), ("third", 3), ("missing", null)], isResult: true);
        var result = MethodEquationPreview.Evaluate("  [𝐀]^[B]", [left, right]);
        Assert.Equal("Ready", result.State);
        Assert.Equal("SampleResult", result.Target);
        Assert.Null(result.Unit);
        Assert.Collection(result.Rows!,
            row => Assert.Equal(new("third", 8), row),
            row =>
            {
                Assert.Equal("second", row.SampleId);
                Assert.Null(row.Value);
                Assert.Equal("InvalidNumericDomain", row.Diagnostic!.Code);
                Assert.Equal((6, 1), (row.Diagnostic.Start, row.Diagnostic.Length));
            },
            row => Assert.Equal(new("first", 1), row),
            row =>
            {
                Assert.Equal("missing", row.SampleId);
                Assert.Null(row.Value);
                Assert.Equal("MissingNumericValue", row.Diagnostic!.Code);
                Assert.Equal((7, 3), (row.Diagnostic.Start, row.Diagnostic.Length));
            });
    }

    [Theory]
    [InlineData("[Amount]^2", 8)]
    [InlineData("2^[Amount]", 1)]
    public void PowerRequiresBothOperandsToBeDimensionless(string formula, int start)
    {
        var operand = new EquationPreviewInput("Amount", "Sample", "nm", IsResult: false, HasValues: true, Scalar: 4, Rows: null);
        var result = MethodEquationPreview.Evaluate(formula, [operand]);
        Assert.Equal("Invalid", result.State);
        Assert.Null(result.Scalar);
        Assert.Equal("DimensionlessInputRequired", result.Diagnostic!.Code);
        Assert.Equal((start, 1), (result.Diagnostic.Start, result.Diagnostic.Length));
    }

    [Fact]
    public void RightAssociatedPowerKeepsTheExistingDepthBudget()
    {
        var result = MethodEquationPreview.Evaluate(string.Join('^', Enumerable.Repeat("1", 34)), []);
        Assert.Equal("Invalid", result.State);
        Assert.Equal("FormulaTooDeep", result.Diagnostic!.Code);
    }

    // Spectrum UV 95cca4f: equationEngine.ts:647–669,2013–2043.
    [Theory]
    [InlineData("2^3 + 1 >= 9", 1d)]
    [InlineData("2 * (3 < 4)", 2d)]
    [InlineData("3 < 3", 0d)]
    [InlineData("3 <= 3", 1d)]
    [InlineData("3 > 3", 0d)]
    [InlineData("3 >= 3", 1d)]
    [InlineData("0 = 0.000000000999", 1d)]
    [InlineData("0 = 0.000000001", 0d)]
    [InlineData("0 <> 0.000000000999", 0d)]
    [InlineData("0 <> 0.000000001", 1d)]
    [InlineData("0 < 0.000000000999", 1d)]
    [InlineData("1e308 <> -1e308", 1d)]
    [InlineData("3 < 2 < 1", 1d)] // Left association, not a mathematical chained inequality.
    public void NumericComparisonsMatchPinnedOrderAndEqualityBoundary(string formula, double expected)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal("Ready", result.State);
        Assert.Equal("SampleCustom", result.Target);
        Assert.Null(result.Unit);
        Assert.Equal(expected, result.Scalar!.Value);
    }

    [Fact]
    public void ComparisonsKeepMissingAndRealFalseDistinctAndOnlyAcceptSameUnits()
    {
        const string formula = "  [响应] >= [阈值]";
        var first = Series("响应", "Sample", "A", [("S1", 2), ("S2", null), ("S3", 0)]);
        var second = Series("阈值", "Sample", "A", [("S3", 1), ("S2", 1), ("S1", 2)], isResult: true);
        var result = MethodEquationPreview.Evaluate(formula, [first, second]);
        Assert.Equal("Ready", result.State);
        Assert.Equal("SampleResult", result.Target);
        Assert.Null(result.Unit);
        Assert.Equal(["S1", "S2", "S3"], result.Rows!.Select(row => row.SampleId));
        Assert.Equal([1d, null, 0d], result.Rows!.Select(row => row.Value));
        Assert.Equal("MissingNumericValue", result.Rows![1].Diagnostic!.Code);
        Assert.Null(result.Rows![2].Diagnostic);

        foreach (var invalidUnit in new[] { "%T", null })
        {
            var mismatch = MethodEquationPreview.Evaluate(formula, [first, second with { Unit = invalidUnit }]);
            Assert.Equal("Invalid", mismatch.State);
            Assert.Equal("UnitMismatch", mismatch.Diagnostic!.Code);
            Assert.Equal((7, 2), (mismatch.Diagnostic.Start, mismatch.Diagnostic.Length));
        }

        // EQ-407: an invalid arithmetic operand is not a false comparison.
        var invalid = MethodEquationPreview.Evaluate("(1/0)>0", []);
        Assert.Equal("Invalid", invalid.State);
        Assert.Null(invalid.Scalar);
        Assert.Equal("DivisionByZero", invalid.Diagnostic!.Code);
        Assert.Equal((2, 1), (invalid.Diagnostic.Start, invalid.Diagnostic.Length));
    }

    // Spectrum UV 95cca4f: equationEngine.ts:605–645,736–756,2006–2043.
    [Theory]
    [InlineData("1 < 2 And 2 < 3", 1d)]
    [InlineData("1 Or 0 And 0", 1d)]
    [InlineData("0 And 1 = 0", 0d)]
    [InlineData("Not 1 > 1", 0d)]
    [InlineData("Not (1 > 1)", 1d)]
    [InlineData("Not 0 ^ 0", 1d)]
    [InlineData("Not (0 ^ 0)", 0d)]
    [InlineData("NoT(-0) oR 0", 1d)]
    [InlineData("Not Not 7", 1d)]
    [InlineData("2 And -3", 1d)]
    [InlineData("0 Or -2", 1d)]
    [InlineData("0 Or 0", 0d)]
    [InlineData("0And(7)", 0d)]
    public void LogicalOperatorsUsePinnedPrecedenceAndNumericTruth(string formula, double expected)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal("Ready", result.State);
        Assert.Equal("SampleCustom", result.Target);
        Assert.Null(result.Unit);
        Assert.Equal(expected, result.Scalar!.Value);
    }

    // Like EQ-408, an invalid operand propagates even when the other operand could decide the flag.
    [Theory]
    [InlineData("0 And (1/0)", 8)]
    [InlineData("1 Or (1/0)", 7)]
    [InlineData("Not (1/0)", 6)]
    public void LogicalOperatorsPreserveInvalidOperandDiagnostics(string formula, int start)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal("Invalid", result.State);
        Assert.Null(result.Scalar);
        Assert.Equal("DivisionByZero", result.Diagnostic!.Code);
        Assert.Equal((start, 1), (result.Diagnostic.Start, result.Diagnostic.Length));
    }

    [Theory]
    [InlineData("0 And [𝐀]", 0d, 0d, 6)]
    [InlineData("1 Or [𝐀]", 1d, 1d, 5)]
    [InlineData("Not [𝐀]", 1d, 0d, 4)]
    [InlineData("1 And [𝐀]", 0d, 1d, 6)]
    public void LogicalOperatorsKeepSampleIdsAndTypedNulls(string formula, double atZero, double atNegative, int operandStart)
    {
        var input = Series("𝐀", "Standard", null, [("missing", null), ("negative", -2), ("zero", 0)], isResult: true);
        var result = MethodEquationPreview.Evaluate(formula, [input]);
        Assert.Equal("Ready", result.State);
        Assert.Equal("StandardResult", result.Target);
        Assert.Null(result.Unit);
        Assert.Collection(result.Rows!,
            row =>
            {
                Assert.Equal("missing", row.SampleId);
                Assert.Null(row.Value);
                Assert.Equal("MissingNumericValue", row.Diagnostic!.Code);
                Assert.Equal((operandStart, 4), (row.Diagnostic.Start, row.Diagnostic.Length));
            },
            row => Assert.Equal(new("negative", atNegative), row),
            row => Assert.Equal(new("zero", atZero), row));
    }

    [Theory]
    [InlineData("  [𝐀] aNd 1", 7, 3)]
    [InlineData("1 oR [𝐀]", 2, 2)]
    [InlineData("  nOt [𝐀]", 2, 3)]
    public void LogicalOperatorsRefuseDimensionedInputsAtTheWholeOperator(string formula, int start, int length)
    {
        var result = MethodEquationPreview.Evaluate(formula, [Series("𝐀", "Sample", "A", [("row", 1)])]);
        Assert.Equal("Invalid", result.State);
        Assert.Null(result.Scalar);
        Assert.Equal("DimensionlessInputRequired", result.Diagnostic!.Code);
        Assert.Equal((start, length), (result.Diagnostic.Start, result.Diagnostic.Length));
    }

    [Fact]
    public void LogicalOperatorsKeepExistingDepthAndNodeLimits()
    {
        var nested = string.Concat(Enumerable.Repeat("Not ", 33)) + "0";
        Assert.Equal("FormulaTooDeep", MethodEquationPreview.Evaluate(nested, []).Diagnostic!.Code);
        var wide = string.Concat(Enumerable.Repeat("0 Or ", 80)) + "0";
        Assert.Equal("FormulaTooComplex", MethodEquationPreview.Evaluate(wide, []).Diagnostic!.Code);
    }

    // Spectrum UV 95cca4f, tests/processing.test.ts:850–883. Deliberately reverse the right operand's order.
    [Fact]
    public void ScopedVectorsAlignByOrdinalIdsPreservingMissingValuesAndFiniteReductions()
    {
        var a = Series("A", "Sample", "Abs", [("S1", 1), ("S2", 2), ("S3", null), ("S4", 4)]);
        var b = Series("B", "Sample", "Abs", [("S4", 40), ("S3", 30), ("S2", null), ("S1", 10)], isResult: true);
        var result = MethodEquationPreview.Evaluate("[a]+[B]", [a, b]);
        Assert.Equal("SampleResult", result.Target);
        Assert.Equal("Abs", result.Unit);
        Assert.Equal(["S1", "S2", "S3", "S4"], result.Rows!.Select(row => row.SampleId));
        Assert.Equal([11d, null, null, 44d], result.Rows!.Select(row => row.Value));
        Assert.Equal("MissingNumericValue", result.Rows![1].Diagnostic!.Code);
        Assert.Equal("MissingNumericValue", result.Rows[2].Diagnostic!.Code);
        Assert.Equal(27.5, MethodEquationPreview.Evaluate("Mean([A]+[B])", [a, b]).Scalar);
        Assert.Equal(23.33452377915607, MethodEquationPreview.Evaluate("SD([A]+[B])", [a, b]).Scalar!.Value, 12);
        Assert.Equal(Math.Sqrt((11 * 11 + 44 * 44) / 2.0),
            MethodEquationPreview.Evaluate("RMS([A]+[B])", [a, b]).Scalar!.Value, 12);
    }

    [Theory]
    [InlineData(1e-200)]
    [InlineData(1e200)]
    [InlineData(double.MaxValue)]
    [InlineData(0d)]
    public void NumericRmsPreservesRepresentableMagnitudesAndSkipsMissingValues(double magnitude)
    {
        var input = Series("A", "Sample", "Abs", [("S1", magnitude), ("missing", null), ("S2", -magnitude)]);

        var result = MethodEquationPreview.Evaluate("RMS([A])", [input]);

        Assert.Equal("Ready", result.State);
        Assert.Equal("SampleCustom", result.Target);
        Assert.Equal("Abs", result.Unit);
        Assert.Null(result.Diagnostic);
        Assert.Equal(magnitude, result.Scalar);
    }

    [Theory]
    [InlineData(-1e-200, 1e-200)]
    [InlineData(-1e200, 1e200)]
    [InlineData(double.MaxValue, double.MaxValue)]
    [InlineData(-1e308, 1e308)]
    public void NumericSdPreservesRepresentableSpreads(double first, double second)
    {
        var input = Series("A", "Sample", "Abs", [("S1", first), ("missing", null), ("S2", second)]);
        var result = MethodEquationPreview.Evaluate("SD([A])", [input]);
        Assert.Equal("Ready", result.State);
        Assert.Equal("Abs", result.Unit);
        Assert.Null(result.Diagnostic);
        var expected = first == second ? 0d : second * Math.Sqrt(2);
        if (expected == 0)
            Assert.Equal(0d, result.Scalar);
        else
            Assert.InRange(result.Scalar!.Value / expected, 1 - 2e-15, 1 + 2e-15);
    }

    [Fact]
    public void NumericSdRejectsAnUnrepresentableResult()
    {
        var input = Series("A", "Sample", "Abs", [("S1", -double.MaxValue), ("S2", double.MaxValue)]);
        var result = MethodEquationPreview.Evaluate("SD([A])", [input]);
        Assert.Equal("Invalid", result.State);
        Assert.Null(result.Scalar);
    }

    [Fact]
    public void NumericSdKeepsAdjacentLargeValuesDistinct()
    {
        const double higher = double.MaxValue;
        var lower = Math.BitDecrement(higher);
        var input = Series("A", "Sample", "Abs", [("S1", lower), ("S2", higher)]);
        var result = MethodEquationPreview.Evaluate("SD([A])", [input]);
        Assert.Equal("Ready", result.State);
        Assert.InRange(result.Scalar!.Value / ((higher - lower) / Math.Sqrt(2)), 1 - 2e-15, 1 + 2e-15);
    }

    [Fact]
    public void AllAndReferenceOperandsRetainThePrimaryDomainAndDoNotInventMeasurements()
    {
        var all = Series("A", "All", "Abs", [("same", 20), ("other", 30)]);
        var sample = Series("S", "Sample", "Abs", [("absent", 10), ("same", 5)]);
        var blank = Series("B", "Blank", "Abs", [("blank-1", 2), ("blank-2", null), ("blank-3", 4)]);
        var standard = Series("T", "Standard", "Abs", [("same", 4)]);
        var allAndSample = MethodEquationPreview.Evaluate("[A]+[S]", [all, sample]);
        Assert.Equal("Sample", allAndSample.Target);
        Assert.Collection(allAndSample.Rows!,
            row => { Assert.Equal("absent", row.SampleId); Assert.Null(row.Value); Assert.Equal("MissingSampleValue", row.Diagnostic!.Code); },
            row => Assert.Equal(new("same", 25), row));

        Assert.Equal([new("absent", 7), new("same", 2)],
            MethodEquationPreview.Evaluate("[S]-[B]", [sample, blank]).Rows);
        Assert.Equal([new("absent", -7), new("same", -2)],
            MethodEquationPreview.Evaluate("[B]-[S]", [sample, blank]).Rows);
        Assert.Equal(["blank-1", "blank-2", "blank-3"],
            MethodEquationPreview.Evaluate("[B]", [blank]).Rows!.Select(row => row.SampleId));
        Assert.Equal([new("same", 1)],
            MethodEquationPreview.Evaluate("[T]-[B]", [standard, blank]).Rows);
        var withoutBlank = blank with { Rows = [new("blank-1", null)] };
        Assert.All(MethodEquationPreview.Evaluate("[S]-[B]", [sample, withoutBlank]).Rows!,
            row => { Assert.Null(row.Value); Assert.Equal("MissingReferenceValue", row.Diagnostic!.Code); });
        Assert.Equal("StandardCustom", MethodEquationPreview.Evaluate("Mean([T])", [standard]).Target);
        Assert.Equal("Standard", MethodEquationPreview.Evaluate("[T]+[T]", [standard]).Target);
        Assert.Equal("StandardResult", MethodEquationPreview.Evaluate("[T]", [standard with { IsResult = true }]).Target);
        Assert.Equal("IncompatibleScopes", MethodEquationPreview.Evaluate("[T]+[S]", [standard, sample]).Diagnostic!.Code);
        Assert.Equal("IncompatibleScopes", MethodEquationPreview.Evaluate("[T]+[A]", [standard, all]).Diagnostic!.Code);
        var nonMatching = Series("U", "Sample", "Abs", [("SAME", 9)]);
        Assert.Equal("NoMatchingSamples", MethodEquationPreview.Evaluate("[S]+[U]", [sample, nonMatching]).Diagnostic!.Code);
    }

    [Fact]
    public void NumericDomainErrorsStayDistinctFromMissingAndDoNotReplaceValuesWithZeros()
    {
        var a = Series("A", "Sample", null, [("S1", -1), ("S2", 0), ("S3", null), ("S4", 4)]);
        var root = MethodEquationPreview.Evaluate("sqrt([A])", [a]);
        Assert.Equal("Ready", root.State);
        Assert.Collection(root.Rows!,
            row =>
            {
                Assert.Equal("S1", row.SampleId);
                Assert.Null(row.Value);
                Assert.Equal(new("InvalidNumericDomain", "Sqrt is undefined for this input.", 0, 4), row.Diagnostic);
            },
            row => Assert.Equal(new("S2", 0), row),
            row =>
            {
                Assert.Equal("S3", row.SampleId);
                Assert.Null(row.Value);
                Assert.Equal("MissingNumericValue", row.Diagnostic!.Code);
                Assert.Equal((5, 3), (row.Diagnostic.Start, row.Diagnostic.Length));
            },
            row => Assert.Equal(new("S4", 2), row));
        var ratio = MethodEquationPreview.Evaluate("2/[A]", [a]);
        Assert.Equal(new("DivisionByZero", "Cannot divide by zero.", 1, 1), ratio.Rows![1].Diagnostic);
        Assert.Equal("MissingNumericValue", ratio.Rows[2].Diagnostic!.Code);
        var scalar = MethodEquationPreview.Evaluate("1/0", []);
        Assert.Equal("Invalid", scalar.State);
        Assert.Equal(1, scalar.Diagnostic!.Start);
        Assert.Equal("SampleCustom", scalar.Target);
        Assert.Equal("InsufficientNumericValues", MethodEquationPreview.Evaluate("SD(0)", []).Diagnostic!.Code);
        Assert.Equal("NonFiniteResult", MethodEquationPreview.Evaluate("Exp(1000)", []).Diagnostic!.Code);
        var b = a with { Name = "B", Unit = "nm" };
        Assert.Equal("UnitMismatch", MethodEquationPreview.Evaluate("[A]+[B]", [a, b]).Diagnostic!.Code);
        Assert.Equal("DimensionlessInputRequired", MethodEquationPreview.Evaluate("Sqr([B])", [a, b]).Diagnostic!.Code);
        Assert.Equal("nm", MethodEquationPreview.Evaluate("2*[B]", [b]).Unit);
    }

    [Theory]
    [InlineData("   ", "Pending", "EmptyFormula", 3, 0)]
    [InlineData("  [Concentration] + 1", "Pending", "UnboundOperand", 2, 15)]
    [InlineData("  [Concentration] + @", "Invalid", "UnexpectedToken", 20, 1)]
    [InlineData("  Mean(1,2)", "Unsupported", "SignatureUnavailable", 2, 4)]
    [InlineData("Yval([All],260)", "Pending", "UnboundOperand", 5, 5)]
    [InlineData("MetaD([Spectrum],1)", "Unsupported", "FunctionUnavailable", 0, 5)]
    [InlineData("2^", "Invalid", "UnexpectedToken", 2, 0)]
    [InlineData("^2", "Invalid", "UnexpectedToken", 0, 1)]
    [InlineData("1 >=", "Invalid", "UnexpectedToken", 4, 0)]
    [InlineData("1 == 1", "Invalid", "UnexpectedToken", 3, 1)]
    [InlineData("1 != 1", "Invalid", "UnexpectedToken", 2, 1)]
    [InlineData("1 And", "Invalid", "UnexpectedToken", 5, 0)]
    [InlineData("1 And2", "Invalid", "UnexpectedToken", 2, 1)]
    [InlineData("1 Or.foo", "Invalid", "UnexpectedToken", 2, 1)]
    [InlineData("Notable(0)", "Invalid", "UnknownFunction", 0, 7)]
    [InlineData("True Or 0", "Invalid", "ExpectedFunctionCall", 0, 4)]
    [InlineData("1 && 2", "Invalid", "UnexpectedToken", 2, 1)]
    [InlineData("1 || 2", "Invalid", "UnexpectedToken", 2, 1)]
    [InlineData("NoSuchFunction(2)", "Invalid", "UnknownFunction", 0, 14)]
    [InlineData("Pi(2)", "Invalid", "WrongArgumentCount", 0, 2)]
    [InlineData("Ln([Column]+)", "Invalid", "UnexpectedToken", 12, 1)]
    [InlineData("1 + (2", "Invalid", "UnexpectedToken", 6, 0)]
    [InlineData("1e++1", "Invalid", "InvalidNumber", 0, 3)]
    public void BoundedParserPreservesRawUtf16DiagnosticPositions(string formula, string state, string code, int start, int len)
    {
        var result = MethodEquationPreview.Evaluate(formula, []);
        Assert.Equal(state, result.State);
        Assert.Equal("Pending", result.Target);
        Assert.Equal(code, result.Diagnostic!.Code);
        Assert.Equal((start, len), (result.Diagnostic.Start, result.Diagnostic.Length));
    }

    [Fact]
    public void MaintainPublishedInventoryWithoutClaimingUnsupportedSignatures()
    {
        var functions = MethodEquationPreview.Functions;
        Assert.Equal(47, functions.Count);
        Assert.Equal(new[] { 20, 6, 21 }, functions.GroupBy(x => x.Category).Select(c => c.Count()));
        Assert.Equal(47, functions.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(new[] { "Yval", "Index", "Mean", "SD", "RMS", "Correl", "Gradient", "Exp", "Log", "Ln", "Sqr", "Sqrt",
            "Sin", "Sinh", "Asin", "Asinh", "Cos", "Cosh", "Acos", "Acosh", "Tan", "Tanh", "Atan", "Atanh", "Atan2", "Pi", "Max", "Min" },
            functions.Where(f => f.SupportsOfflinePreview).Select(f => f.Name));
        Assert.Equal("FormulaTooDeep", MethodEquationPreview.Evaluate(new string('(', 33) + "1" + new string(')', 33), []).Diagnostic!.Code);
        Assert.Equal("TooManyFunctionArguments", MethodEquationPreview.Evaluate("Max(" + string.Join(',', Enumerable.Repeat("1", 17)) + ")", []).Diagnostic!.Code);
    }

    private static EquationPreviewInput Series(string name, string scope, string? unit, (string Id, double? Value)[] values,
        bool isResult = false) => new(name, scope, unit, isResult, true, null,
            values.Select(value => new EquationPreviewRow(value.Id, value.Value)).ToArray());
}
