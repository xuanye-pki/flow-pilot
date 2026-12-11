using System.Net;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Microsoft.AspNetCore.Mvc;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

namespace FlowPilot.Server.Endpoints;

internal static class ScientificCalculationEndpoints
{
    public static void MapScientificCalculationApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/scientific-calculations").AddEndpointFilter(LocalDevelopmentOnlyAsync);
        group.MapGet("/configs", ([FromServices] IScientificCalculations calculations) =>
                Results.Ok(calculations.ListPublishedConfigs()))
            .WithName("ListPublishedProcessingConfigs")
            .Produces<IReadOnlyList<PublishedProcessingConfigSummary>>()
            .Produces<ApiErrorResponse>(403);

        group.MapPost("", SubmitAsync).WithName("SubmitScientificCalculation")
            .Produces<CalculationExecution>().Produces<ApiErrorResponse>(400)
            .Produces<ApiErrorResponse>(403).Produces<ApiErrorResponse>(404).Produces<ApiErrorResponse>(409);
        group.MapGet("/{calculationId:guid}", async (Guid calculationId,
            [FromServices] IScientificCalculations calculations, CancellationToken ct) =>
            await calculations.GetAsync(calculationId, ct) is { } execution
                ? Results.Ok(DisplayExecution(execution))
                : Results.NotFound(new ApiErrorResponse("CalculationNotFound", "未找到科学计算。")))
            .WithName("GetScientificCalculation").Produces<CalculationExecution>()
            .Produces<ApiErrorResponse>(403).Produces<ApiErrorResponse>(404);
        group.MapGet("/{calculationId:guid}/artifact", async (Guid calculationId,
            [FromServices] IScientificCalculations calculations, CancellationToken ct) =>
        {
            var artifact = await calculations.DownloadAsync(calculationId, ct);
            return artifact switch
            {
                { State: CalculationArtifactState.Available, Content: { } content, Manifest: { } manifest } =>
                    Results.File(content, "application/json", $"{manifest.ArtifactId:D}.json"),
                _ => ArtifactError(artifact.State),
            };
        }).WithName("DownloadScientificCalculationArtifact").Produces<CalculationResult>(200, "application/json")
            .Produces<ApiErrorResponse>(403).Produces<ApiErrorResponse>(404).Produces<ApiErrorResponse>(409);
    }

    internal static ValueTask<object?> LocalDevelopmentOnlyAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var remote = http.Connection.RemoteIpAddress;
        if (remote?.IsIPv4MappedToIPv6 == true)
        {
            remote = remote.MapToIPv4();
        }
        return http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment() &&
            remote is not null && IPAddress.IsLoopback(remote)
            ? next(context)
            : ValueTask.FromResult<object?>(Results.Json(new ApiErrorResponse("LocalScientificCalculationOnly",
                "正式科学计算仅允许直接连接到开发工作站的本地客户端。"), statusCode: 403));
    }

    internal static IResult ArtifactError(CalculationArtifactState state) => state switch
    {
        CalculationArtifactState.Corrupt => Results.Conflict(new ApiErrorResponse("CalculationArtifactCorrupt", "正式产物未通过完整性校验。")),
        CalculationArtifactState.Missing => Results.NotFound(new ApiErrorResponse("CalculationArtifactMissing", "已提交的正式产物当前丢失。")),
        _ => Results.NotFound(new ApiErrorResponse("CalculationArtifactNotFound", "此计算尚无正式产物。")),
    };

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
        catch (CalculationRequestException ex) when (ex.Code == "SpectrumCorrupt")
        {
            return Results.Conflict(new ApiErrorResponse(ex.Code, ex.Message));
        }
        catch (CalculationRequestException ex)
        {
            return Results.BadRequest(new ApiErrorResponse(ex.Code, ex.Message));
        }
        return Results.Ok(DisplayExecution(accepted.Status == "Accepted"
            ? await calculations.ResumeAsync(accepted.CalculationId, ct) : accepted));
    }

    internal static CalculationResult DisplayResult(CalculationResult result) =>
        result.Unit == "1" && result.Outputs is null ? result with { Unit = null } : result;

    private static CalculationExecution DisplayExecution(CalculationExecution execution) =>
        execution.Result is { } result ? execution with { Result = DisplayResult(result) } : execution;
}
