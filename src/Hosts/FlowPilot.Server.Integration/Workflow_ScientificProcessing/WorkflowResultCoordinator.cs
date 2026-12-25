using System.Text.Json;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FlowPilot.Server.Integration;

internal sealed class WorkflowResultCoordinator(
    IWorkflowRuns runs,
    IScientificCalculations calculations,
    IWorkflowResultTransitions transitions,
    ILogger<WorkflowResultCoordinator> logger) : BackgroundService
{
    private const int MaxAdvancesPerRun = 32;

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
        for (var guard = 0; guard < MaxAdvancesPerRun; guard++)
        {
            var work = await runs.GetPendingResultWorkAsync(runId, ct);
            if (work is null)
            {
                return;
            }

            if (work.ProcessingInput is { } input)
            {
                var progressed = await AdvanceProcessingAsync(work, input, ct);
                if (!progressed)
                {
                    return;
                }
                continue;
            }

            if (work.RegistrationInputs is { } registrationInputs)
            {
                await CompleteRegistrationAsync(work, registrationInputs, ct);
                return;
            }

            return;
        }

        logger.LogWarning("Workflow run {RunId} reached the limit of {MaxAdvances} result advances in one pass.",
            runId, MaxAdvancesPerRun);
    }

    private async Task<bool> AdvanceProcessingAsync(
        WorkflowResultWork work,
        WorkflowBoundCalculationInput input,
        CancellationToken ct)
    {
        WorkflowResultExecution outcome;
        try
        {
            var origin = Origin(work.RunId, input);
            var accepted = await AcceptAsync(origin, input, ct);
            var calculation = accepted.Status == "Accepted"
                ? await calculations.ResumeAsync(accepted.CalculationId, ct)
                : accepted;

            var decision = transitions.EvaluateCalculationOutcome(new WorkflowCalculationObservation(
                calculation.CalculationId,
                calculation.Status,
                calculation.Recovery?.State,
                calculation.Recovery?.Diagnostic.Code,
                calculation.Recovery?.Diagnostic.Message,
                calculation.Diagnostic?.Code,
                calculation.Diagnostic?.Message,
                calculation.Result is not null,
                calculation.ArtifactState.ToString()));

            if (decision.ShouldWait)
            {
                return false;
            }

            outcome = decision.Outcome!;
        }
        catch (CalculationRequestConflictException ex)
        {
            outcome = new(null, "CalculationRequestConflict", ex.Message);
        }
        catch (CalculationRequestException ex)
        {
            outcome = new(null, ex.Code, ex.Message);
        }
        catch (WorkflowCompatibilityException ex)
        {
            outcome = new(null, ex.Code, ex.Message);
        }

        if (transitions.ShouldSaveCalculationOutcome(input.Execution, outcome))
        {
            await runs.SaveCalculationOutcomeAsync(work, input.CalculationNodeId, outcome, ct);
        }

        return outcome.FailureCode is null;
    }

    private async Task<CalculationExecution> AcceptAsync(WorkflowCalculationOrigin origin,
        WorkflowBoundCalculationInput input, CancellationToken ct)
    {
        if (input.Snapshot is not { } snapshot)
            throw new WorkflowCompatibilityException("WorkflowLegacyProcessingUnsupported",
                "旧目录处理配置仅支持独立重处理。请发布包含处理步骤的新工作流修订。");

        var config = WorkflowFormulaAdapter.MapSnapshot(snapshot);
        var sampleInput = await ReadConfirmedInputAsync(origin.RunId, snapshot, ct);
        return await calculations.AcceptWorkflowFormulaAsync(input.ScanOutput.ArtifactId, origin, config, sampleInput, ct);
    }

    private async Task<CalculationSampleInput?> ReadConfirmedInputAsync(Guid runId,
        WorkflowProcessingConfigSnapshot snapshot, CancellationToken ct) =>
        WorkflowFormulaAdapter.MapSampleInput(runId, snapshot,
            snapshot.SampleFields.Count == 0 ? null : await runs.GetRunAsync(runId, ct));

    private async Task CompleteRegistrationAsync(
        WorkflowResultWork work,
        IReadOnlyList<WorkflowBoundCalculationInput> inputs,
        CancellationToken ct)
    {
        var calculationIds = new List<Guid>(inputs.Count);
        var steps = new List<WorkflowRegisteredStep>();
        foreach (var input in inputs)
        {
            WorkflowRegistrationObservation? observation = null;
            CalculationExecution? calculation = null;
            if (input.Execution is { CalculationId: { } calculationId, FailureCode: null })
            {
                calculation = await calculations.GetAsync(calculationId, ct);
                if (calculation is not null && input.Snapshot is { } snapshot)
                {
                    observation = new WorkflowRegistrationObservation(
                        calculationId,
                        calculation.Status,
                        Matches(calculation, Origin(work.RunId, input), input, WorkflowFormulaAdapter.MapSnapshot(snapshot)),
                        await MatchesConfirmedInputAsync(calculation, work.RunId, snapshot, ct),
                        calculation.Result is not null,
                        calculation.ArtifactState.ToString());
                }
            }

            if (transitions.EvaluateRegistrationInput(input, observation) is { } issue)
            {
                await runs.SaveCalculationOutcomeAsync(work, input.CalculationNodeId, issue, ct);
                return;
            }

            calculationIds.Add(calculation!.CalculationId);
            if (calculation.Result?.Outputs is { } outputs)
                steps.AddRange(outputs.Select(output => new WorkflowRegisteredStep(calculation.CalculationId,
                    input.CalculationNodeId, output.StepNumber, output.VariableName)));
        }

        await runs.RegisterResultAsync(work, calculationIds, steps.Count == 0 ? null : steps, ct);
    }

    private async Task<bool> MatchesConfirmedInputAsync(CalculationExecution calculation, Guid runId,
        WorkflowProcessingConfigSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            return CalculationEvidence.MatchesSampleInput(calculation.Input.SampleInput,
                await ReadConfirmedInputAsync(runId, snapshot, ct));
        }
        catch (Exception ex) when (ex is CalculationRequestException or WorkflowCompatibilityException)
        {
            return false;
        }
    }

    private static bool Matches(CalculationExecution calculation, WorkflowCalculationOrigin origin,
        WorkflowBoundCalculationInput input, ProcessingConfigSnapshot config) =>
        calculation.Workflow == origin && calculation.Input.ArtifactId == input.ScanOutput.ArtifactId &&
        calculation.Input.PathLengthMm == input.PathLengthMm && calculation.Config.ConfigId == input.ConfigId &&
        JsonSerializer.Serialize(calculation.Config) == JsonSerializer.Serialize(config);

    private static WorkflowCalculationOrigin Origin(Guid runId, WorkflowBoundCalculationInput input) =>
        new(runId, input.CalculationNodeId, input.ScanOutput.AcquisitionId,
            input.ScanEvidence.OperationId ?? throw new CalculationRequestException(
                "InvalidScientificInput", "扫描节点交接记录缺少操作身份。"),
            input.ScanEvidence.ReceivedPointCount, input.Target.InstrumentId);
}
