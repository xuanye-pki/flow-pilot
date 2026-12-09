using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server;

internal sealed class WorkflowResultCoordinator(
    IWorkflowRuns runs,
    IScientificCalculations calculations,
    ILogger<WorkflowResultCoordinator> logger) : BackgroundService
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

        if (work.Result?.CalculationId is { } calculationId)
        {
            var calculation = await calculations.GetAsync(calculationId, ct);
            if (calculation?.Status != "Completed" || calculation.Workflow != Origin(work) ||
                calculation.Input.ArtifactId != work.ScanOutput.ArtifactId || calculation.Input.PathLengthMm != work.PathLengthMm)
            {
                throw new InvalidDataException("The stored calculation does not match the frozen registration input.");
            }

            await runs.RegisterResultAsync(work, calculationId, ct);
            return;
        }

        WorkflowResultExecution outcome;
        try
        {
            var accepted = await calculations.AcceptAsync(
                new(Guid.Empty, work.ScanOutput.ArtifactId, "wine-colour-intensity/v1", work.PathLengthMm), Origin(work), ct);
            var calculation = accepted.Status == "Accepted" ? await calculations.ResumeAsync(accepted.CalculationId, ct) : accepted;
            outcome = calculation.Diagnostic is { } diagnostic
                ? new(null, diagnostic.Code == "InvalidScientificInput" ? "InvalidColourIntensityInput" : diagnostic.Code, diagnostic.Message)
                : new(calculation.CalculationId);
        }
        catch (CalculationRequestConflictException ex)
        {
            outcome = new(null, "CalculationRequestConflict", ex.Message);
        }
        catch (CalculationRequestException ex)
        {
            outcome = new(null, ex.Code == "InvalidScientificInput" ? "InvalidColourIntensityInput" : ex.Code, ex.Message);
        }

        await runs.SaveCalculationOutcomeAsync(work, outcome, ct);
    }

    private static WorkflowCalculationOrigin Origin(WorkflowResultWork work) =>
        new(work.RunId, work.CalculationNodeId, work.ScanOutput.AcquisitionId,
            work.ScanEvidence.OperationId ?? throw new CalculationRequestException(
                "InvalidScientificInput", "扫描节点交接记录缺少操作身份。"),
            work.ScanEvidence.ReceivedPointCount, work.Target.InstrumentId);
}
