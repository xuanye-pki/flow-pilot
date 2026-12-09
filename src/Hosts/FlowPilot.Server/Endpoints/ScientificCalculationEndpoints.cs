using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Microsoft.AspNetCore.Mvc;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

namespace FlowPilot.Server.Endpoints;

internal static class ScientificCalculationEndpoints
{
    public static void MapScientificCalculationApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/scientific-calculations");
        group.MapPost("", SubmitAsync).WithName("SubmitScientificCalculation")
            .Produces<CalculationExecution>().Produces<ApiErrorResponse>(400)
            .Produces<ApiErrorResponse>(404).Produces<ApiErrorResponse>(409);
        group.MapGet("/{calculationId:guid}", async (Guid calculationId,
            [FromServices] IScientificCalculations calculations, CancellationToken ct) =>
            await calculations.GetAsync(calculationId, ct) is { } execution
                ? Results.Ok(execution)
                : Results.NotFound(new ApiErrorResponse("CalculationNotFound", "未找到科学计算。")))
            .WithName("GetScientificCalculation").Produces<CalculationExecution>().Produces<ApiErrorResponse>(404);
        group.MapGet("/{calculationId:guid}/artifact", async (Guid calculationId,
            [FromServices] IScientificCalculations calculations,
            [FromServices] ICalculationArtifactStorage artifacts, CancellationToken ct) =>
        {
            if (await calculations.GetAsync(calculationId, ct) is not { ResultManifest: { } manifest })
            {
                return Results.NotFound(new ApiErrorResponse("CalculationArtifactNotFound", "此计算尚无正式产物。"));
            }

            var published = await artifacts.ReadAsync(calculationId, ct);
            if (published is not { } result || result.Artifact.ArtifactId != manifest.ArtifactId ||
                result.Artifact.ContentSha256 != manifest.ContentSha256 || result.Artifact.ByteLength != manifest.ByteLength ||
                result.Artifact.FormatId != manifest.FormatId)
            {
                throw new InvalidDataException("正式产物与结果清单不一致。");
            }

            return Results.File(result.Content, "application/json", $"{result.Artifact.ArtifactId:D}.json");
        }).WithName("DownloadScientificCalculationArtifact").Produces<CalculationResult>(200, "application/json")
            .Produces<ApiErrorResponse>(404);
    }

    private static async Task<IResult> SubmitAsync(IndependentCalculationRequest request,
        [FromServices] IScientificCalculations calculations, CancellationToken ct)
    {
        CalculationExecution accepted;
        try
        {
            accepted = await calculations.AcceptAsync(request, null, ct);
        }
        catch (CalculationRequestConflictException ex)
        {
            return Results.Conflict(new ApiErrorResponse("CalculationRequestConflict", ex.Message));
        }
        catch (CalculationRequestException ex) when (ex.Code == "SpectrumNotFound")
        {
            return Results.NotFound(new ApiErrorResponse(ex.Code, ex.Message));
        }
        catch (CalculationRequestException ex)
        {
            return Results.BadRequest(new ApiErrorResponse(ex.Code, ex.Message));
        }
        return Results.Ok(accepted.Status == "Accepted" ? await calculations.ResumeAsync(accepted.CalculationId, ct) : accepted);
    }
}
