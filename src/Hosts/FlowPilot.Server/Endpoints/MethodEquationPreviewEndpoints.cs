using System.Text.Json.Serialization;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Microsoft.AspNetCore.Mvc;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

namespace FlowPilot.Server.Endpoints;

internal static class MethodEquationPreviewEndpoints
{
    public static void MapEquationPreview(this RouteGroupBuilder group)
    {
        group.MapGet("/equation-functions", () => new EquationFunctionCatalogResponse(
            MethodEquationPreview.Version, MethodEquationPreview.Functions))
            .WithName("ListMethodEquationFunctions");

        group.MapPost("/equation-preview", Calculate)
            .WithName("PreviewMethodEquation")
            .WithMetadata(new RequestSizeLimitAttribute(128 * 1024))
            .Produces<EquationPreviewResult>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest);
    }

    private static IResult Calculate(EquationPreviewRequest request)
    {
        if (request.Equation is not { } definition || !definition.IsWellFormed() ||
            request.Values is null || request.Values.Count > MethodEquationDefinition.MaxOperands)
            return Invalid("The formula or its input declarations are invalid.");

        var given = new Dictionary<string, EquationPreviewOperandValues>(StringComparer.OrdinalIgnoreCase);
        var declarations = definition.Operands.ToDictionary(operand => operand.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var values in request.Values)
        {
            if (values?.Name is not { } name || !declarations.TryGetValue(name, out var declaration) ||
                !given.TryAdd(name, values))
                return Invalid("Each preview input must match one unique formula declaration.");

            if (declaration.Shape is "Scalar")
            {
                if (values.Rows is not null || !IsFinite(values.Scalar))
                    return Invalid("A scalar preview input must be a single finite number or null.");
            }
            else if (values.Scalar is not null || values.Rows is not { Count: <= MethodEquationPreview.MaxRowsPerOperand } rows ||
                rows.Any(row => row?.SampleId is not { Length: > 0 and <= 64 } id ||
                    id != id.Trim() || id.Any(char.IsControl) || !IsFinite(row.Value)) ||
                rows.Select(row => row.SampleId).Distinct(StringComparer.Ordinal).Count() != rows.Count)
                return Invalid("Use up to 128 rows with unique, non-empty sample IDs and finite numbers or null.");
        }

        var inputs = definition.Operands.Select(declaration =>
        {
            var supplied = given.GetValueOrDefault(declaration.Name);
            return new EquationPreviewInput(declaration.Name, declaration.Scope, declaration.Unit, declaration.IsResult,
                supplied is not null, supplied?.Scalar,
                supplied?.Rows?.Select(row => new EquationPreviewRow(row.SampleId, row.Value)).ToArray());
        }).ToArray();

        return Results.Ok(MethodEquationPreview.Evaluate(definition.Text, inputs));
    }

    private static bool IsFinite(double? value) => value is null || double.IsFinite(value.Value);
    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiErrorResponse("EquationPreviewRequestInvalid", message));

    internal sealed record EquationFunctionCatalogResponse(string Version, IReadOnlyList<EquationFunctionCapability> Functions);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record EquationPreviewRequest(
        [property: JsonRequired] MethodEquationDefinition Equation,
        [property: JsonRequired] IReadOnlyList<EquationPreviewOperandValues> Values);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record EquationPreviewOperandValues(
        [property: JsonRequired] string Name, double? Scalar, IReadOnlyList<EquationPreviewInputRow>? Rows);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record EquationPreviewInputRow([property: JsonRequired] string SampleId, [property: JsonRequired] double? Value);
}
