using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Infrastructure;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class ExpressionEngineTests
{
    private readonly ExpressionEngine engine = new(new FunctionRegistry([]));

    [Theory]
    [InlineData("YVal(419)", "NotSampled")]
    [InlineData("YVal([S], 420 + 1)", "NotSampled")]
    [InlineData("YVal(782)", "NotSampled")]
    [InlineData("[a]", "UndefinedVariable")]
    [InlineData("[A]", "SelfReference")]
    [InlineData("p + 1", "InvalidReference")]
    [InlineData("[S] * 2", "PlannedFunction")]
    [InlineData("YVal([p], 420)", "SpectrumExpected")]
    [InlineData("YVal([S] * 2, 420)", "PlannedFunction")]
    [InlineData("YVal([S])", "SpectrumNotNumeric")]
    [InlineData("sqrt([S])", "SpectrumNotNumeric")]
    [InlineData("min(1)", "InvalidArity")]
    [InlineData("YVal()", "InvalidArity")]
    [InlineData("Area(1)", "PlannedFunction")]
    [InlineData("arbitrary(1)", "UnknownFunction")]
    [InlineData("1 >", "InvalidExpression")]
    [InlineData("1 > 2", "InvalidExpression")]
    [InlineData("1e999", "InvalidExpression")]
    public void DiagnosesInvalidNumericSteps(string expression, string code)
    {
        var issue = Assert.Single(FormulaValidation.Validate("S", ["p"], [new("A", expression, null, true)],
            new(780, 380, 2, "Abs")));
        Assert.Equal(code, issue.Code);
        Assert.Equal("expression", issue.Field);
        Assert.InRange(issue.Start!.Value, 0, expression.Length);
        Assert.InRange(issue.Length!.Value, 0, expression.Length - issue.Start.Value);
    }

    [Theory]
    [InlineData("Abs")]
    [InlineData("%T")]
    [InlineData("Energy")]
    public void ChecksOnlyDirectReadUnitsAndAllowsScalarFunctions(string unit)
    {
        var spectrum = new FormulaSpectrum(780, 380, 0.2, unit);
        FormulaStep[] steps = [
            new("a", "YVal([S], 420.2)", unit, false),
            new("A", "min(abs(-1), max(ln(1), log(10))) + exp(0) + sqrt([a])", null, true),
            new("B", "YVal([A]) * 2", "custom", true),
            new("C", "YVal(420)", null, true),
        ];
        Assert.Empty(FormulaValidation.Validate("S", [], steps, spectrum));
        steps[0] = steps[0] with { Unit = "wrong" };
        Assert.Equal("unit", Assert.Single(FormulaValidation.Validate("S", [], steps, spectrum)).Field);
    }

    [Fact]
    public void EnforcesEngineLimitsAndLocatesDeclarationsAndMissingRegistration()
    {
        var issues = FormulaValidation.Validate("S", ["p", "p", "1bad"],
            [new("S", new string('1', 513), null, false),
             new("A", string.Join("+", Enumerable.Repeat("1", 33)), null, false)], null);
        Assert.Contains(issues, i => i.Code == "SpectrumRequired" && i.VariableRow == 1);
        Assert.Contains(issues, i => i.Code == "DuplicateVariable" && i.VariableRow == 3);
        Assert.Contains(issues, i => i.Code == "InvalidVariableName" && i.VariableRow == 4);
        Assert.Contains(issues, i => i.Code == "DuplicateVariable" && i.StepNumber == 1);
        Assert.Contains(issues, i => i.Code == "ResultRequired");
        Assert.Equal(2, issues.Count(i => i.Code == "ExpressionLimit"));
    }

    [Fact]
    public void DecimalSamplingAndSignedExponentsPreservePositions()
    {
        var issues = FormulaValidation.Validate("S", ["p"],
            [new("A", "YVal(255.6) + 1e-3 * [p]", null, true),
             new("B", "YVal(4.191e+2)", null, true)], new(1100, 190, 0.2, "Abs"));
        var issue = Assert.Single(issues);
        Assert.Equal("NotSampled", issue.Code);
        Assert.Equal(2, issue.StepNumber);
        Assert.Equal(5, issue.Start);
        Assert.Equal(8, issue.Length);
    }

    [Theory]
    [InlineData("[path] + [B]", 9)]
    [InlineData("YVal([B], 420)", 5)]
    public void InlineEquationReportsTheExactForwardReferenceAndDefinitionStep(string expression, int start)
    {
        var issues = FormulaValidation.Validate("Spectrum", ["path"],
            [new("A", expression, null, true), new("B", "42", null, false)], new(780, 380, 1, "Abs"));
        var issue = Assert.Single(issues);
        Assert.Equal("ForwardReference", issue.Code);
        Assert.Equal(1, issue.StepNumber);
        Assert.Equal("expression", issue.Field);
        Assert.Equal(start, issue.Start);
        Assert.Equal(3, issue.Length);
        Assert.Contains("第 2 步", issue.Message);
    }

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
