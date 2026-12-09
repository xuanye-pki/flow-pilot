using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server;

internal sealed class WorkflowResultCoordinator(
    IWorkflowRuns runs,
    IScientificCalculations calculations,
    ILogger<WorkflowResultCoordinator> logger,
    string firstAcceptanceConfigId = "wine-colour-intensity/v1") : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    foreach (var runId in await runs.ListPendingResultRunIdsAsync(stoppingToken))
                    {
                        try
                        {
                            await AdvanceAsync(runId, stoppingToken);
                        }
                        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                        {
                            logger.LogWarning(ex, "Could not advance the result for workflow run {RunId}.", runId);
                        }
                    }
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Could not find workflow runs with pending results.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task AdvanceAsync(Guid runId, CancellationToken ct)
    {
        var work = await runs.GetPendingResultWorkAsync(runId, ct);
        if (work is null)
        {
            return;
        }

        if (work.Result is { CalculationId: { } calculationId, FailureCode: null })
        {
            var calculation = await calculations.GetAsync(calculationId, ct);
            if (calculation is not { Status: "Completed" } || calculation.Workflow != Origin(work) ||
                calculation.Input.ArtifactId != work.ScanOutput.ArtifactId || calculation.Input.PathLengthMm != work.PathLengthMm)
            {
                await runs.SaveCalculationOutcomeAsync(work, new(calculationId, "CalculationRegistrationInputMismatch",
                    "保存的科学计算与冻结的登记输入不一致。"), ct);
                return;
            }

            if (ArtifactIssue(calculation) is { } issue)
            {
                await runs.SaveCalculationOutcomeAsync(work, issue, ct);
            }
            else
            {
                await runs.RegisterResultAsync(work, calculationId, ct);
            }
            return;
        }

        WorkflowResultExecution outcome;
        try
        {
            var accepted = await calculations.AcceptAsync(
                new(Guid.Empty, work.ScanOutput.ArtifactId, firstAcceptanceConfigId, work.PathLengthMm), Origin(work), ct);
            var calculation = accepted.Status == "Accepted" ? await calculations.ResumeAsync(accepted.CalculationId, ct) : accepted;
            if (calculation.Status == "Accepted")
            {
                if (calculation.Recovery is not { State: "Attention" or "Blocked", Diagnostic: var recovery })
                {
                    return;
                }
                outcome = new(calculation.CalculationId, recovery.Code, recovery.Message);
            }
            else
            {
                outcome = calculation.Diagnostic is { } diagnostic
                    ? new(null, diagnostic.Code == "InvalidScientificInput" ? "InvalidColourIntensityInput" : diagnostic.Code, diagnostic.Message)
                    : ArtifactIssue(calculation) ?? new(calculation.CalculationId);
            }
        }
        catch (CalculationRequestConflictException ex)
        {
            outcome = new(null, "CalculationRequestConflict", ex.Message);
        }
        catch (CalculationRequestException ex)
        {
            var code = ex.Code is "InvalidScientificInput" or "SpectrumNotFound" ? "InvalidColourIntensityInput" : ex.Code;
            outcome = new(null, code, ex.Message);
        }

        if (work.Result != outcome)
        {
            await runs.SaveCalculationOutcomeAsync(work, outcome, ct);
        }
    }

    private static WorkflowResultExecution? ArtifactIssue(CalculationExecution calculation) => calculation switch
    {
        { Result: not null } => null,
        { ArtifactState: CalculationArtifactState.Missing } =>
            new(calculation.CalculationId, "CalculationArtifactMissing", "已提交的正式产物当前丢失。"),
        { ArtifactState: CalculationArtifactState.Corrupt } =>
            new(calculation.CalculationId, "CalculationArtifactCorrupt", "正式产物未通过完整性校验。"),
        _ => new(calculation.CalculationId, "CalculationArtifactNotFound", "此计算尚无可用正式产物。"),
    };

    private static WorkflowCalculationOrigin Origin(WorkflowResultWork work) =>
        new(work.RunId, work.CalculationNodeId, work.ScanOutput.AcquisitionId,
            work.ScanEvidence.OperationId ?? throw new CalculationRequestException(
                "InvalidScientificInput", "扫描节点交接记录缺少操作身份。"),
            work.ScanEvidence.ReceivedPointCount, work.Target.InstrumentId);
}
