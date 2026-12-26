using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.Host;

public sealed class MethodEquationPreviewValidationTests
{
    private static readonly IMethodEquationPreview Preview = CreatePreview();

    private static IMethodEquationPreview CreatePreview()
    {
        var services = new ServiceCollection();
        services.AddScientificProcessingModule();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IMethodEquationPreview>();
    }
    private static readonly MethodEquationDefinition SeriesEquation = new(
        Kind: "Formula",
        Text: "[A]",
        Operands: [new MethodEquationOperand("A", "NumericSeries", "Sample")]);

    [Theory]
    [InlineData("undeclared")]
    [InlineData("duplicate-sample-id")]
    [InlineData("duplicate-operand-case")]
    [InlineData("non-finite")]
    [InlineData("wrong-shape")]
    public void CalculateRejectsUnknownDuplicateWrongShapeAndNonFiniteInputs(string scenario)
    {
        MethodEquationPreviewEndpoints.EquationPreviewOperandValues[] values = scenario switch
        {
            "undeclared" => [new("undeclared", 6, null)],
            "duplicate-sample-id" => [new("A", null, [new("s", 1), new("s", 2)])],
            "duplicate-operand-case" => [new("A", null, []), new("a", null, [])],
            "non-finite" => [new("A", null, [new("s", double.PositiveInfinity)])],
            "wrong-shape" => [new("A", 6, null)],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        var request = new MethodEquationPreviewEndpoints.EquationPreviewRequest(SeriesEquation, values);
        var result = MethodEquationPreviewEndpoints.Calculate(request, Preview);

        var badRequest = Assert.IsType<BadRequest<ApiErrorResponse>>(result);
        Assert.Equal("EquationPreviewRequestInvalid", badRequest.Value!.Code);
    }
}
