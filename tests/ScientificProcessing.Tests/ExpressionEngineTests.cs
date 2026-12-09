using FlowPilot.Modules.ScientificProcessing.Infrastructure;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class ExpressionEngineTests
{
    private readonly ExpressionEngine engine = new(new FunctionRegistry([]));

    [Fact]
    public void EvaluatesTheColourIntensityFormulaWithDoubleBindings()
    {
        var result = engine.Evaluate(
            "[A420] * (10 / [path]) + [A520] * (10 / [path]) + [A620] * (10 / [path])",
            new Dictionary<string, double>
            {
                ["A420"] = 0.42,
                ["A520"] = 0.53,
                ["A620"] = 0.17,
                ["path"] = 25,
            });

        Assert.InRange(Math.Abs(result - 0.448), 0, 1e-15);
    }

    [Fact]
    public void EvaluatesFractionalLiteralWithDoubleBinding()
    {
        Assert.Equal(0.125, engine.Evaluate("0.5 * [A420]", new Dictionary<string, double> { ["A420"] = 0.25 }));
    }

    [Theory]
    [InlineData("[A520] + 1")]
    [InlineData("[a420] + 1")]
    [InlineData("[A420] +")]
    [InlineData("[A420] / 0")]
    [InlineData("1 / ([A420] / 0)")]
    [InlineData("1e999")]
    [InlineData("[A420] * 1e300 * 1e300")]
    [InlineData("Abs([A420])")]
    [InlineData("if([A420] > 1, 2, 3)")]
    [InlineData("'1' + [A420]")]
    public void RejectsUnsupportedOrInvalidNumericFormulas(string formula)
    {
        Assert.Throws<ExpressionEvaluationException>(() =>
            engine.Evaluate(formula, new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                ["A420"] = 2,
            }));
    }

    [Fact]
    public void RejectsNonFiniteBindingsBeforeEvaluation()
    {
        Assert.Throws<ExpressionEvaluationException>(() =>
            engine.Evaluate("[A420]", new Dictionary<string, double> { ["A420"] = double.NaN }));
    }

    [Fact]
    public void BracketedVariablesWithDifferentCaseBindIndependently()
    {
        Assert.Equal(7, engine.Evaluate("[A420] - [a420]", new Dictionary<string, double>
        {
            ["A420"] = 9,
            ["a420"] = 2,
        }));
    }

    [Fact]
    public void EnforcesFormulaLengthAndDepthLimits()
    {
        var variables = new Dictionary<string, double>();
        var longestFormula = "1".PadRight(512);
        var deepestFormula = string.Join("+", Enumerable.Repeat("1", 32));

        Assert.Equal(1, engine.Evaluate(longestFormula, variables));
        Assert.Equal(32, engine.Evaluate(deepestFormula, variables));
        Assert.Throws<ExpressionEvaluationException>(() => engine.Evaluate(longestFormula + " ", variables));
        Assert.Throws<ExpressionEvaluationException>(() => engine.Evaluate(deepestFormula + "+1", variables));
    }

    [Fact]
    public void ExecutesOnlyTheRegisteredFunctionWithFiniteScalarArguments()
    {
        var registeredEngine = new ExpressionEngine(new FunctionRegistry(
            [new TrustedFunction("Scale", "1", 2, numbers => numbers[0] * numbers[1])]));
        var variables = new Dictionary<string, double> { ["A420"] = 0.25 };

        Assert.Equal(0.5, registeredEngine.Evaluate("Scale([A420], 2)", variables));
        Assert.Throws<ExpressionEvaluationException>(() => registeredEngine.Evaluate("Scale([A420])", variables));
        Assert.Throws<ExpressionEvaluationException>(() => registeredEngine.Evaluate("scale([A420], 2)", variables));
        Assert.Throws<ExpressionEvaluationException>(() => registeredEngine.Evaluate("Scale([A420], 1 / 0)", variables));
    }

    [Fact]
    public void ReportsTrustedFunctionArithmeticErrors()
    {
        var registeredEngine = new ExpressionEngine(new FunctionRegistry(
            [new TrustedFunction("Checked", "1", 1, _ => throw new OverflowException("out of range"))]));

        var error = Assert.Throws<ExpressionEvaluationException>(() =>
            registeredEngine.Evaluate("Checked(1)", new Dictionary<string, double>()));

        Assert.IsType<OverflowException>(error.InnerException);
    }
}
