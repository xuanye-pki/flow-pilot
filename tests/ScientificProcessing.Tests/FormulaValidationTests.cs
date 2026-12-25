using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Infrastructure;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class FormulaValidationTests
{
    private static readonly IFormulaValidationService FormulaValidation = new FormulaValidationService();
    [Theory]
    [InlineData("YVal(419)", "NotSampled", "419")]
    [InlineData("YVal([S], 420 + 1)", "NotSampled", "420 + 1")]
    [InlineData("YVal(782)", "NotSampled", "782")]
    [InlineData("[a]", "UndefinedVariable", "[a]")]
    [InlineData("[A]", "SelfReference", "[A]")]
    [InlineData("p + 1", "InvalidReference", "p")]
    [InlineData("[S] * 2", "PlannedFunction", "[S]")]
    [InlineData("YVal([p], 420)", "SpectrumExpected", "[p]")]
    [InlineData("YVal([S] * 2, 420)", "PlannedFunction", "[S]")]
    [InlineData("YVal([S])", "SpectrumNotNumeric", "[S]")]
    [InlineData("sqrt([S])", "SpectrumNotNumeric", "[S]")]
    [InlineData("min(1)", "InvalidArity", "min")]
    [InlineData("YVal()", "InvalidArity", "YVal")]
    [InlineData("Area(1)", "PlannedFunction", "Area")]
    [InlineData("Smooth([S])", "PlannedFunction", "Smooth")]
    [InlineData("smooth([S])", "UnknownFunction", "smooth")]
    [InlineData("arbitrary(1)", "UnknownFunction", "arbitrary")]
    [InlineData("1 >", "InvalidExpression", ">")]
    [InlineData("1 > 2", "InvalidExpression", "1")]
    [InlineData("1e999", "InvalidExpression", "1")]
    [InlineData("-(YVal(419))", "NotSampled", "419")]
    [InlineData("YVal([S], 420 + 0.1)", "NotSampled", "420 + 0.1")]
    [InlineData("1 + * 2", "InvalidExpression", "*")]
    public void DiagnosesInvalidNumericSteps(string expression, string code, string fragment)
    {
        var issue = Assert.Single(FormulaValidation.Validate("S", ["p"], [new("A", expression, null, true)],
            new(780, 380, 2, "Abs")));
        Assert.Equal(code, issue.Code);
        Assert.Equal("expression", issue.Field);
        Assert.Equal(fragment, expression.Substring(issue.Start!.Value, issue.Length!.Value));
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
        Assert.Collection(issues.Where(i => i.Code == "ExpressionLimit"),
            length => Assert.Equal((512, 1), (length.Start, length.Length)),
            depth => Assert.Equal((0, 1), (depth.Start, depth.Length)));
    }

    [Fact]
    public void DecimalSamplingAndSignedExponentsPreservePositions()
    {
        const string coordinate = "YVal(4.191e+2)";
        var issues = FormulaValidation.Validate("S", ["p"],
            [new("A", "YVal(255.6) + 1e-3 * [p]", null, true),
             new("B", coordinate, null, true)], new(1100, 190, 0.2, "Abs"));
        var issue = Assert.Single(issues);
        Assert.Equal("NotSampled", issue.Code);
        Assert.Equal(2, issue.StepNumber);
        Assert.Equal(5, issue.Start);
        Assert.Equal("4.191e+2", coordinate.Substring(issue.Start!.Value, issue.Length!.Value));
    }

    [Theory]
    [InlineData("[p] + [B]", 6)]
    [InlineData("max((([p])), [B])", 13)]
    [InlineData("-[B] + 1", 1)]
    [InlineData("1e-3 * [B]", 7)]
    [InlineData("[p] + [p] * [B]", 12)]
    [InlineData("sqrt ( [B] )", 7)]
    [InlineData("YVal([B], 420)", 5)]
    public void InlineEquationReportsTheExactForwardReferenceAndDefinitionStep(string expression, int start)
    {
        var issues = FormulaValidation.Validate("Spectrum", ["p"],
            [new("A", expression, null, true), new("B", "42", null, false)], new(780, 380, 1, "Abs"));
        var issue = Assert.Single(issues);
        Assert.Equal("ForwardReference", issue.Code);
        Assert.Equal(1, issue.StepNumber);
        Assert.Equal("expression", issue.Field);
        Assert.Equal(start, issue.Start);
        Assert.Equal("[B]", expression.Substring(issue.Start!.Value, issue.Length!.Value));
        Assert.Contains("第 2 步", issue.Message);
    }
}
