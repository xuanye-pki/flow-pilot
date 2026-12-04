using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.AspNetCore.Mvc;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

namespace FlowPilot.Server.Endpoints;

internal static class WorkflowRunEndpoints
{
    public static void MapSamplesApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/samples");
        group.MapGet("", async ([FromServices] ISamples samples, CancellationToken ct) => Results.Ok(await samples.ListAsync(ct)))
            .WithName("ListSamples").Produces<IReadOnlyList<SampleRecord>>();
        group.MapGet("/{sampleId:guid}", async (Guid sampleId, [FromServices] ISamples samples, CancellationToken ct) =>
            await samples.GetAsync(sampleId, ct) is { } sample ? Results.Ok(sample) : SampleNotFound())
            .WithName("GetSample").Produces<SampleRecord>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
        group.MapPost("", async (CreateSampleRequest request, [FromServices] ISamples samples, CancellationToken ct) =>
        {
            var name = request.Name?.Trim();
            if (name is null || name.Length is 0 or > 200 || name.Contains('\0'))
            {
                return Results.BadRequest(new ApiErrorResponse("InvalidSampleName", "样品名称需包含 1 至 200 个字符。"));
            }

            var sample = await samples.CreateAsync(name, ct);
            return Results.Created($"/api/samples/{sample.SampleId}", sample);
        })
            .WithName("CreateSample").Produces<SampleRecord>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest);
    }

    public static void MapWorkflowRunApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/workflows/chianti/runs");
        group.MapGet("", async ([FromServices] IWorkflowRuns runs, CancellationToken ct) => Results.Ok(await runs.ListRunsAsync(ct)))
            .WithName("ListChiantiWorkflowRuns").Produces<IReadOnlyList<WorkflowRunSummary>>();
        group.MapGet("/{runId:guid}", async (Guid runId, [FromServices] IWorkflowRuns runs, CancellationToken ct) =>
            await runs.GetRunAsync(runId, ct) is { } run ? Results.Ok(run) : RunNotFound())
            .WithName("GetChiantiWorkflowRun").Produces<WorkflowRun>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
        group.MapPost("", StartAsync)
            .WithName("StartChiantiWorkflowRun").Produces<WorkflowRun>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
        group.MapPost("/{runId:guid}/waits/{waitId:guid}/confirm", ConfirmAsync)
            .WithName("ConfirmChiantiWorkflowPreparation").Produces<WorkflowPreparationReceipt>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ConfirmAsync(Guid runId, Guid waitId, ConfirmPreparationRequest request,
        [FromServices] IWorkflowRuns runs, CancellationToken ct)
    {
        var name = request.OperatorName?.Trim();
        if (request.ResponseKey == Guid.Empty || name is null || name.Length is 0 or > 200 || name.Contains('\0'))
        {
            return Results.BadRequest(new ApiErrorResponse("InvalidPreparationResponse", "需提供响应键和实际操作员姓名。"));
        }

        var result = await runs.ConfirmPreparationAsync(runId, waitId, request.ResponseKey, name, ct);
        return result.Status switch
        {
            WorkflowPreparationStatus.Confirmed => Results.Ok(result.Receipt),
            WorkflowPreparationStatus.RunNotFound => RunNotFound(),
            WorkflowPreparationStatus.WaitMismatch =>
                Results.Conflict(new ApiErrorResponse("PreparationWaitMismatch", "此制样待办不属于当前运行。")),
            _ => Results.Conflict(new ApiErrorResponse("PreparationResponseConflict", "此制样待办已由另一响应结算。")),
        };
    }

    private static async Task<IResult> StartAsync(StartWorkflowRunRequest request, [FromServices] ISamples samples,
        [FromServices] IWorkflowRuns runs, CancellationToken ct)
    {
        if (request.SampleId == Guid.Empty || request.RevisionId == Guid.Empty)
        {
            return Results.BadRequest(new ApiErrorResponse("SampleAndRevisionRequired", "请选择样品和已发布的流程修订。"));
        }

        if (await samples.GetAsync(request.SampleId, ct) is not { } sample)
        {
            return SampleNotFound();
        }

        var run = await runs.StartRunAsync(new(sample.SampleId, sample.Name), request.RevisionId, ct);
        return run is null
            ? Results.NotFound(new ApiErrorResponse("WorkflowRevisionNotFound", "未找到已发布修订。"))
            : Results.Created($"/api/workflows/chianti/runs/{run.RunId}", run);
    }

    private static IResult SampleNotFound() =>
        Results.NotFound(new ApiErrorResponse("SampleNotFound", "未找到所选样品。"));

    private static IResult RunNotFound() =>
        Results.NotFound(new ApiErrorResponse("WorkflowRunNotFound", "未找到所选运行。"));

    private sealed record CreateSampleRequest(string? Name);
    private sealed record StartWorkflowRunRequest(Guid SampleId, Guid RevisionId);
    private sealed record ConfirmPreparationRequest(Guid ResponseKey, string? OperatorName);
}
