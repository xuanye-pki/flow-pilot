using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server.Integration;
using Microsoft.AspNetCore.Mvc;

namespace FlowPilot.Server.Endpoints;

internal static class WorkflowRunEndpoints
{
    private const string ColourIntensityConfigId = "wine-colour-intensity/v1";
    private const string CompletedCalculationStatus = "Completed";

    public static void MapSamplesApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/samples");
        group.MapGet("", async ([FromServices] ISamples samples, CancellationToken ct) => Results.Ok(await samples.ListAsync(ct)))
            .WithName("ListSamples").Produces<IReadOnlyList<SampleRecord>>();
        group.MapGet("/{sampleId:guid}", async (Guid sampleId, [FromServices] ISamples samples, CancellationToken ct) =>
            await samples.GetAsync(sampleId, ct) is { } sample ? Results.Ok(sample) : SampleNotFound())
            .WithName("GetSample").Produces<SampleRecord>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
        group.MapPost("", async (
            CreateSampleRequest request,
            [FromServices] ISamples samples,
            [FromServices] IWorkflowRunEvaluation evaluation,
            CancellationToken ct) =>
        {
            if (evaluation.NormalizeDisplayName(request.Name) is not { } name)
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
        var group = WorkflowEndpoints.WithCompatibilityErrors(app.MapGroup("/api/workflows/chianti/runs"));
        group.MapGet("/scan-target", GetScanTargetAsync)
            .WithName("GetChiantiWorkflowScanTarget").Produces<ScanTargetResponse>();
        group.MapGet("", async ([FromServices] IWorkflowRuns runs, CancellationToken ct) => Results.Ok(await runs.ListRunsAsync(ct)))
            .WithName("ListChiantiWorkflowRuns").Produces<IReadOnlyList<WorkflowRunSummary>>()
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapGet("/{runId:guid}", async (Guid runId, [FromServices] IWorkflowRuns runs, CancellationToken ct) =>
            await runs.GetRunAsync(runId, ct) is { } run ? Results.Ok(run) : RunNotFound())
            .WithName("GetChiantiWorkflowRun").Produces<WorkflowRun>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapGet("/{runId:guid}/result", GetResultAsync)
            .AddEndpointFilter(ScientificCalculationEndpoints.LocalDevelopmentOnlyAsync)
            .WithName("GetChiantiWorkflowResult").Produces<ColourIntensityCalculation>()
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapGet("/{runId:guid}/results", GetResultsAsync)
            .AddEndpointFilter(ScientificCalculationEndpoints.LocalDevelopmentOnlyAsync)
            .WithName("GetChiantiWorkflowResults").Produces<WorkflowRegistrationRecord>()
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        WorkflowFormulaTraceEndpoints.MapRunFormulaTrace(group);
        group.MapPost("", StartAsync)
            .WithName("StartChiantiWorkflowRun").Produces<WorkflowRun>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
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

    private static async Task<IResult> GetResultAsync(
        Guid runId,
        [FromServices] IWorkflowRuns runs,
        [FromServices] IScientificCalculations calculations,
        [FromServices] IWorkflowRunEvaluation evaluation,
        CancellationToken ct)
    {
        var run = await runs.GetRunAsync(runId, ct);
        if (run is not { Status: WorkflowRunStatus.Completed })
        {
            return WorkflowResultNotFound();
        }

        if (evaluation.SelectRegisteredCalculationId(run, ColourIntensityConfigId) is not { } targetId)
        {
            return WorkflowResultNotFound();
        }

        var (loaded, error) = await LoadCompletedCalculationAsync(
            runId,
            targetId,
            calculations,
            "WorkflowResultNotFound",
            "此运行尚无已登记的色强结果。",
            ColourIntensityConfigId,
            ct);
        if (error is not null)
        {
            return error;
        }

        var (calculation, workflow, result, manifest) = loaded!;
        var input = calculation.Input;
        if (input.PathLengthMm is not double path || calculation.Config.ReferencePathLengthMm is not double reference)
            return WorkflowResultNotFound();
        return Results.Ok(new ColourIntensityCalculation(targetId,
            new(workflow.RunId, workflow.CalculationNodeId, input.AcquisitionId, input.ArtifactId, input.OperationId,
                input.ContentSha256, input.PointCount, path),
            calculation.Config.FormulaRevision, reference, result.Readings, result.Value,
            calculation.Config, manifest));
    }

    private static IResult WorkflowResultNotFound() =>
        Results.NotFound(new ApiErrorResponse("WorkflowResultNotFound", "此运行尚无已登记的色强结果。"));

    private static async Task<IResult> GetResultsAsync(
        Guid runId,
        [FromServices] IWorkflowRuns runs,
        [FromServices] IWorkflowRevisions revisions,
        [FromServices] IScientificCalculations calculations,
        [FromServices] IMeasurementAcquisitionService measurement,
        [FromServices] IWorkflowRunEvaluation evaluation,
        CancellationToken ct)
    {
        var run = await runs.GetRunAsync(runId, ct);
        if (run is not { Status: WorkflowRunStatus.Completed, Registration: { } registration })
        {
            return Results.NotFound(new ApiErrorResponse("WorkflowResultsNotFound", "此运行尚无已登记的正式结果。"));
        }

        var revision = await revisions.GetRevisionAsync(run.Revision.RevisionId, ct);
        var stepTitles = revision?.Plan.Steps.ToDictionary(s => s.Id, s => s.Title, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var registeredAcquisitions = new List<WorkflowRegisteredAcquisition>();
        foreach (var scan in run.Scans ?? (run.Scan is not null ? [run.Scan] : []))
        {
            if (scan.Output is not { } output || scan.Evidence is not { } evidence)
            {
                continue;
            }

            var acquisition = await measurement.GetAcquisitionAsync(output.AcquisitionId, ct);
            if (acquisition is null)
            {
                return Results.NotFound(new ApiErrorResponse("AcquisitionSnapshotNotFound", "未找到正式结果对应的采集快照记录。"));
            }

            var scanTitle = stepTitles.GetValueOrDefault(scan.NodeId, scan.NodeId);
            registeredAcquisitions.Add(new(
                scan.NodeId,
                scanTitle,
                output.AcquisitionId,
                evidence.RequestId,
                evidence.OperationId,
                scan.Target.InstrumentId,
                output.ArtifactId,
                evidence.ReceivedPointCount,
                evidence.ExpectedPointCount,
                acquisition.MethodSnapshot));
        }

        var calcsById = (run.Calculations ?? [])
            .Where(c => c.CalculationId.HasValue)
            .ToDictionary(c => c.CalculationId!.Value);

        var registeredResults = new List<WorkflowRegisteredResult>(registration.CalculationIds.Count);
        foreach (var calculationId in registration.CalculationIds)
        {
            var (loaded, error) = await LoadCompletedCalculationAsync(
                runId,
                calculationId,
                calculations,
                "WorkflowResultsNotFound",
                "此运行尚无已登记的正式结果。",
                requiredConfigId: null,
                ct);
            if (error is not null)
            {
                return error;
            }

            var (calculation, workflow, result, manifest) = loaded!;
            var nodeTitle = calcsById.TryGetValue(calculationId, out var calcExec)
                ? calcExec.NodeTitle
                : stepTitles.GetValueOrDefault(workflow.CalculationNodeId, workflow.CalculationNodeId);

            if (result.Outputs is { } outputs)
            {
                var stepIdentities = outputs
                    .Select(output => new WorkflowOutputStepIdentity(output.StepNumber, output.VariableName))
                    .ToArray();
                if (!evaluation.HasMatchingRegisteredSteps(
                        registration.Steps,
                        calculationId,
                        workflow.CalculationNodeId,
                        stepIdentities))
                {
                    return Results.Conflict(new ApiErrorResponse("CalculationRegistrationInputMismatch", "缺少匹配的已登记计算步骤。"));
                }

                foreach (var output in outputs)
                    registeredResults.Add(new(workflow.CalculationNodeId, nodeTitle, calculationId, calculation.Input,
                        calculation.Config, result with { Value = output.Value, Unit = output.Unit, Outputs = null, ScalarValues =
                            new Dictionary<string, double>() }, manifest, calculation.Provenance, output.StepNumber, output.VariableName));
            }
            else
                registeredResults.Add(new(workflow.CalculationNodeId, nodeTitle, calculationId, calculation.Input,
                    calculation.Config, ScientificCalculationEndpoints.DisplayResult(result), manifest, calculation.Provenance));
        }

        var confirmations = (run.Waits ?? [])
            .Where(w => w.Receipt is not null)
            .Select(w => new WorkflowRegisteredConfirmation(
                w.NodeId,
                w.NodeTitle,
                w.Role,
                w.Instruction,
                w.WaitId,
                w.Receipt!.ResponseKey,
                w.Receipt.OperatorName,
                w.Receipt.ConfirmedAtUtc,
                w.Receipt.NextNodeId))
            .ToArray();

        return Results.Ok(new WorkflowRegistrationRecord(
            run.RunId,
            run.Sample,
            run.Revision,
            run.WorkflowTitle,
            registration.NodeId,
            registration.RegisteredAtUtc,
            registeredAcquisitions,
            registeredResults,
            confirmations));
    }

    private sealed record LoadedCompletedCalculation(
        CalculationExecution Execution,
        WorkflowCalculationOrigin Workflow,
        CalculationResult Result,
        CalculationResultManifest Manifest);

    private static async Task<(LoadedCompletedCalculation? Calculation, IResult? Error)> LoadCompletedCalculationAsync(
        Guid runId,
        Guid calculationId,
        IScientificCalculations calculations,
        string notFoundCode,
        string notFoundMessage,
        string? requiredConfigId,
        CancellationToken ct)
    {
        var calculation = await calculations.GetAsync(calculationId, ct);
        if (calculation is not { Status: CompletedCalculationStatus, Workflow: { } workflow, ResultManifest: { } manifest } ||
            workflow.RunId != runId ||
            (requiredConfigId is not null && calculation.Config.ConfigId != requiredConfigId))
        {
            return (null, Results.NotFound(new ApiErrorResponse(notFoundCode, notFoundMessage)));
        }

        if (calculation.Result is not { } result)
        {
            return (null, ScientificCalculationEndpoints.ArtifactError(calculation.ArtifactState ?? CalculationArtifactState.Corrupt));
        }

        return (new(calculation, workflow, result, manifest), null);
    }

    private static async Task<IResult> ConfirmAsync(
        Guid runId,
        Guid waitId,
        ConfirmPreparationRequest request,
        [FromServices] IWorkflowRuns runs,
        [FromServices] IWorkflowRevisions revisions,
        [FromServices] IWorkflowRunEvaluation evaluation,
        IServiceProvider services,
        CancellationToken ct)
    {
        if (request.ResponseKey == Guid.Empty || evaluation.NormalizeDisplayName(request.OperatorName) is not { } name)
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

        var activeWait = evaluation.ResolveActiveWait(run);
        if (activeWait is null || activeWait.Receipt is not null || activeWait.WaitId != waitId)
        {
            return await ConfirmWaitAsync();
        }

        var revision = await revisions.GetRevisionAsync(run.Revision.RevisionId, ct);
        if (!evaluation.IsNextStepScan(revision, activeWait.NodeId))
        {
            return await ConfirmWaitAsync();
        }

        return await WithTargetAsync(request.InstrumentId, services, async (target, coordinator) =>
        {
            var result = await runs.ConfirmPreparationAsync(runId, waitId, request.ResponseKey, name, ct, target, request.SampleInput);
            if (result.ClaimedScan is { } scan)
            {
                await coordinator.SubmitAsync(runId, run.Sample.Name, scan, ApplicationStopping(services));
            }

            return PreparationResponse(result);
        }, ct, ReplayOrRejectTargetAsync);

        async Task<IResult> ReplayOrRejectTargetAsync()
        {
            var latest = await runs.GetRunAsync(runId, ct);
            var replayedWait = latest?.Waits?.FirstOrDefault(w => w.WaitId == waitId);
            return replayedWait?.Receipt is not null || latest?.Preparation?.Receipt is not null
                ? await ConfirmWaitAsync()
                : TargetChanged();
        }

        async Task<IResult> ConfirmWaitAsync() =>
            PreparationResponse(await runs.ConfirmPreparationAsync(runId, waitId, request.ResponseKey, name, ct,
                sampleInput: request.SampleInput));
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
            Results.Conflict(new ApiErrorResponse("PreparationWaitMismatch", "此待办确认不属于当前运行步骤。")),
        WorkflowPreparationStatus.SampleRowMismatch =>
            Results.Conflict(new ApiErrorResponse("PreparationSampleRowMismatch", "此样品行不属于当前运行。")),
        WorkflowPreparationStatus.InvalidSampleInput =>
            Results.BadRequest(new ApiErrorResponse("InvalidPreparationSampleInput", result.Reason!)),
        _ => Results.Conflict(new ApiErrorResponse("PreparationResponseConflict", "此待办确认已由另一响应结算。")),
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
}
