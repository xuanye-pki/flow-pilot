using System.Buffers;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using Microsoft.Extensions.Options;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Microsoft.AspNetCore.Mvc;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

namespace FlowPilot.Server.Endpoints;

internal static class MethodEquationPreviewEndpoints
{
    private const int MaxSpectrumRequestBytes = 256 * 1024;
    private const int MaxSpectrumPoints = 4_000;
    internal static IReadOnlyList<string> SpectrumPreviewUnits { get; } = Array.AsReadOnly(new[] { "A", "%T" });

    public static void MapEquationPreview(this RouteGroupBuilder group)
    {
        group.MapGet("/equation-functions", ([FromServices] IMethodEquationPreview equationPreview) => new EquationFunctionCatalogResponse(
            IMethodEquationPreview.Version, equationPreview.Functions))
            .WithName("ListMethodEquationFunctions");

        group.MapPost("/equation-preview", Calculate)
            .WithName("PreviewMethodEquation")
            .WithMetadata(new RequestSizeLimitAttribute(128 * 1024))
            .Produces<EquationPreviewResult>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest);

        group.MapPost("/equation-spectrum-preview", CalculateSpectrumAsync)
            .WithName("PreviewMethodEquationSpectrum")
            .Accepts<EquationSpectrumPreviewRequest>("application/json")
            .Produces<EquationPreviewResult>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status415UnsupportedMediaType);
    }

    private static async Task<IResult> CalculateSpectrumAsync(HttpContext context, IOptions<JsonOptions> options,
        [FromServices] IMethodEquationPreview equationPreview, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var request = context.Request;
        if (request.ContentLength is > MaxSpectrumRequestBytes) return SpectrumBodyTooLarge();
        if (!request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);

        // Read no more than the limit plus one byte before asking JSON to deserialize.
        // This also bounds clients that omit Content-Length. No input body is retained or logged.
        var bytes = ArrayPool<byte>.Shared.Rent(MaxSpectrumRequestBytes + 1);
        try
        {
            var count = await request.Body.ReadAtLeastAsync(bytes.AsMemory(0, MaxSpectrumRequestBytes + 1),
                MaxSpectrumRequestBytes + 1, false, ct);
            if (count > MaxSpectrumRequestBytes) return SpectrumBodyTooLarge();
            var body = JsonSerializer.Deserialize<EquationSpectrumPreviewRequest>(bytes.AsSpan(0, count), options.Value.SerializerOptions);
            if (body?.Formula is not { Length: <= MethodEquationDefinition.MaxTextLength } formula || formula.Contains('\0') ||
                body.OperandName is not { Length: > 0 and <= MethodEquationDefinition.MaxNameLength } name ||
                name != name.Trim() || name.Any(c => !char.IsAscii(c) || char.IsControl(c) || c is '[' or ']') ||
                !SpectrumPreviewUnits.Contains(body.YUnit, StringComparer.Ordinal) || body.Points is not { Count: > 0 and <= MaxSpectrumPoints } points ||
                points.Any(p => p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                return SpectrumInvalid("Provide a formula, one printable operand name without brackets or surrounding spaces, and 1–4000 finite wavelength points in A or %T.");

            // Geometry uses the shared validated trace. It refuses non-positive or non-monotonic coordinates
            // without sorting, dropping bad points, or loading a different source.
            return Results.Ok(equationPreview.EvaluateSpectrum(formula, name, body.YUnit,
                points.Select(p => new SpectralPreviewPoint(p.X, p.Y)).ToArray(), body.PreferDiscreteWavelengths));
        }
        catch (JsonException)
        {
            return SpectrumInvalid("Provide a JSON formula and one list of numeric wavelength/ordinate pairs.");
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return SpectrumBodyTooLarge();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }

    private static IResult SpectrumInvalid(string message) =>
        Results.BadRequest(new ApiErrorResponse("SpectrumEquationPreviewRequestInvalid", message));

    private static IResult SpectrumBodyTooLarge() =>
        Results.Json(new ApiErrorResponse("SpectrumEquationPreviewTooLarge", "The test spectrum request exceeds 256 KiB."),
            statusCode: StatusCodes.Status413PayloadTooLarge);

    private static IResult Calculate(EquationPreviewRequest request, [FromServices] IMethodEquationPreview equationPreview)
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
            else if (values.Scalar is not null || values.Rows is not { Count: <= IMethodEquationPreview.MaxRowsPerOperand } rows ||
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

        return Results.Ok(equationPreview.Evaluate(definition.Text, inputs));
    }

    private static bool IsFinite(double? value) => value is null || double.IsFinite(value.Value);
    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiErrorResponse("EquationPreviewRequestInvalid", message));

    internal sealed record EquationFunctionCatalogResponse(string Version, IReadOnlyList<EquationFunctionCapability> Functions);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record EquationSpectrumPreviewRequest(
        [property: JsonRequired, StringLength(MethodEquationDefinition.MaxTextLength)] string Formula,
        [property: JsonRequired, StringLength(MethodEquationDefinition.MaxNameLength, MinimumLength = 1)] string OperandName,
        [property: JsonRequired] string YUnit,
        [property: JsonRequired, MinLength(1), MaxLength(MaxSpectrumPoints)] IReadOnlyList<EquationSpectrumPreviewPoint> Points,
        bool PreferDiscreteWavelengths = false);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record EquationSpectrumPreviewPoint(
        [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] double X,
        [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] double Y);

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
