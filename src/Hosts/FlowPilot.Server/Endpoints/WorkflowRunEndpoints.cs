using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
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
        group.MapGet("/scan-target", GetScanTargetAsync)
            .WithName("GetChiantiWorkflowScanTarget").Produces<ScanTargetResponse>();
        group.MapGet("", async ([FromServices] IWorkflowRuns runs, CancellationToken ct) => Results.Ok(await runs.ListRunsAsync(ct)))
            .WithName("ListChiantiWorkflowRuns").Produces<IReadOnlyList<WorkflowRunSummary>>();
        group.MapGet("/{runId:guid}", async (Guid runId, [FromServices] IWorkflowRuns runs, CancellationToken ct) =>
            await runs.GetRunAsync(runId, ct) is { } run ? Results.Ok(run) : RunNotFound())
            .WithName("GetChiantiWorkflowRun").Produces<WorkflowRun>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
        group.MapGet("/{runId:guid}/result", GetResultAsync)
            .AddEndpointFilter(ScientificCalculationEndpoints.LocalDevelopmentOnlyAsync)
            .WithName("GetChiantiWorkflowResult").Produces<ColourIntensityCalculation>()
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapPost("", StartAsync)
            .WithName("StartChiantiWorkflowRun").Produces<WorkflowRun>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
        group.MapPost("/{runId:guid}/scan", BeginScanAsync)
            .WithName("BeginChiantiWorkflowScan").Produces<WorkflowRun>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapPost("/{runId:guid}/waits/{waitId:guid}/confirm", ConfirmAsync)
            .WithName("ConfirmChiantiWorkflowPreparation").Produces<WorkflowPreparationReceipt>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> GetResultAsync(Guid runId, [FromServices] IWorkflowRuns runs,
        [FromServices] IScientificCalculations calculations, CancellationToken ct)
    {
        var run = await runs.GetRunAsync(runId, ct);
        if (run is { Status: WorkflowRunStatus.Completed, Result.CalculationId: { } calculationId } &&
            await calculations.GetAsync(calculationId, ct) is
                { Status: "Completed", Workflow: { } workflow, ResultManifest: { } manifest } calculation &&
            workflow.RunId == runId)
        {
            if (calculation.Result is not { } result)
            {
                return ScientificCalculationEndpoints.ArtifactError(calculation.ArtifactState ?? CalculationArtifactState.Corrupt);
            }
            var input = calculation.Input;
            return Results.Ok(new ColourIntensityCalculation(calculationId,
                new(workflow.RunId, workflow.CalculationNodeId, input.AcquisitionId, input.ArtifactId, input.OperationId,
                    input.ContentSha256, input.PointCount, input.PathLengthMm),
                calculation.Config.FormulaRevision, calculation.Config.ReferencePathLengthMm, result.Readings, result.Value,
                calculation.Config, manifest));
        }

        return Results.NotFound(new ApiErrorResponse("WorkflowResultNotFound", "此运行尚无已登记的色强结果。"));
    }

    private static async Task<IResult> ConfirmAsync(Guid runId, Guid waitId, ConfirmPreparationRequest request,
        [FromServices] IWorkflowRuns runs, IServiceProvider services, CancellationToken ct)
    {
        var name = request.OperatorName?.Trim();
        if (request.ResponseKey == Guid.Empty || name is null || name.Length is 0 or > 200 || name.Contains('\0'))
        {
            return Results.BadRequest(new ApiErrorResponse("InvalidPreparationResponse", "需提供响应键和实际操作员姓名。"));
        }

        if (request.InstrumentId is null)
        {
            return await ConfirmWaitAsync();
        }

        var run = await runs.GetRunAsync(runId, ct);
        if (run is null)
        {
            return RunNotFound();
        }

        if (run.Preparation.Receipt is not null || run.Preparation.WaitId != waitId)
        {
            return await ConfirmWaitAsync();
        }

        return await WithTargetAsync(request.InstrumentId, services, async (target, coordinator) =>
        {
            var result = await runs.ConfirmPreparationAsync(runId, waitId, request.ResponseKey, name, ct, target);
            if (result.ClaimedScan is { } scan)
            {
                await coordinator.SubmitAsync(runId, run.Sample.Name, scan, ApplicationStopping(services));
            }

            return PreparationResponse(result);
        }, ct, ReplayOrRejectTargetAsync);

        async Task<IResult> ReplayOrRejectTargetAsync() =>
            (await runs.GetRunAsync(runId, ct))?.Preparation.Receipt is not null
                ? await ConfirmWaitAsync()
                : TargetChanged();

        async Task<IResult> ConfirmWaitAsync() =>
            PreparationResponse(await runs.ConfirmPreparationAsync(runId, waitId, request.ResponseKey, name, ct));
    }

    private static async Task<IResult> BeginScanAsync(Guid runId, BeginScanRequest request,
        [FromServices] IWorkflowRuns runs, IServiceProvider services, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.InstrumentId))
        {
            return Results.BadRequest(new ApiErrorResponse("InstrumentRequired", "请先选择扫描目标。"));
        }

        var run = await runs.GetRunAsync(runId, ct);
        if (run is null)
        {
            return RunNotFound();
        }

        if (run.Scan?.Target.InstrumentId == request.InstrumentId)
        {
            return Results.Ok(run);
        }

        if (run.Status != WorkflowRunStatus.PendingScan || run.Scan is not null)
        {
            return ScanUnavailable();
        }

        return await WithTargetAsync(request.InstrumentId, services, async (target, coordinator) =>
        {
            var scan = await runs.TryClaimScanAsync(runId, target, ct);
            if (scan is not null)
            {
                await coordinator.SubmitAsync(runId, run.Sample.Name, scan, ApplicationStopping(services));
            }

            var current = await runs.GetRunAsync(runId, ct);
            return current?.Scan?.Target.InstrumentId == target.InstrumentId ? Results.Ok(current) : ScanUnavailable();
        }, ct);
    }

    private static async Task<IResult> WithTargetAsync(string instrumentId, IServiceProvider services,
        Func<WorkflowScanTarget, WorkflowScanCoordinator, Task<IResult>> action, CancellationToken ct,
        Func<Task<IResult>>? onTargetUnavailable = null)
    {
        var workstation = services.GetService<IWorkstationInstrumentService>();
        if (workstation is null)
        {
            return await OnTargetUnavailableAsync();
        }

        return await workstation.WithSelectionAsync<IResult>(async selection =>
        {
            if (selection.ActiveInstrumentId != instrumentId ||
                await ReadTargetAsync(selection, services, ct) is not { } target)
            {
                return await OnTargetUnavailableAsync();
            }

            var coordinator = services.GetRequiredService<WorkflowScanCoordinator>();
            return await action(target, coordinator);
        }, ct);

        Task<IResult> OnTargetUnavailableAsync() =>
            onTargetUnavailable?.Invoke() ?? Task.FromResult(TargetChanged());
    }

    private static async Task<IResult> GetScanTargetAsync(IServiceProvider services, CancellationToken ct)
    {
        var workstation = services.GetService<IWorkstationInstrumentService>();
        var target = workstation is null ? null :
            await workstation.WithSelectionAsync(selection => ReadTargetAsync(selection, services, ct), ct);

        return Results.Ok(new ScanTargetResponse(target));
    }

    private static async Task<WorkflowScanTarget?> ReadTargetAsync(
        WorkstationInstrumentSelection selection, IServiceProvider services, CancellationToken ct)
    {
        if (selection.ActiveInstrumentId is not { } id ||
            await services.GetRequiredService<IInstrumentRegistrationService>().FindAsync(id, ct)
                is not { SerialNumber: { } serialNumber } instrument)
        {
            return null;
        }

        var simulatorSerial = services.GetRequiredService<IConfiguration>()["FlowPilot:Workflows:Chianti:SimulatorSerialNumber"];
        return new(id, instrument.DisplayName, serialNumber, serialNumber == simulatorSerial);
    }

    private static CancellationToken ApplicationStopping(IServiceProvider services) =>
        services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

    private static IResult PreparationResponse(WorkflowPreparationResult result) => result.Status switch
    {
        WorkflowPreparationStatus.Confirmed => Results.Ok(result.Receipt),
        WorkflowPreparationStatus.RunNotFound => RunNotFound(),
        WorkflowPreparationStatus.WaitMismatch =>
            Results.Conflict(new ApiErrorResponse("PreparationWaitMismatch", "此制样待办不属于当前运行。")),
        _ => Results.Conflict(new ApiErrorResponse("PreparationResponseConflict", "此制样待办已由另一响应结算。")),
    };

    private static IResult TargetChanged() =>
        Results.Conflict(new ApiErrorResponse("CurrentInstrumentChanged", "当前仪器已变更或断开，请核对扫描目标后重新提交。"));

    private static IResult ScanUnavailable() =>
        Results.Conflict(new ApiErrorResponse("WorkflowScanUnavailable", "运行当前无法受理新的扫描。"));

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

    private sealed record ScanTargetResponse(WorkflowScanTarget? Target);
    private sealed record BeginScanRequest(string? InstrumentId);
    private sealed record CreateSampleRequest(string? Name);
    private sealed record StartWorkflowRunRequest(Guid SampleId, Guid RevisionId);
    private sealed record ConfirmPreparationRequest(Guid ResponseKey, string? OperatorName, string? InstrumentId = null);
}
