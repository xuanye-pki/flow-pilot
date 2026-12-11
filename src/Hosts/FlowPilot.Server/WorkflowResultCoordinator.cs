using System.Text.Json;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server;

internal sealed class WorkflowResultCoordinator(
    IWorkflowRuns runs,
    IScientificCalculations calculations,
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

            if (calculation.Status == "Accepted")
            {
                if (calculation.Recovery is not { State: "Attention" or "Blocked", Diagnostic: var recovery })
                {
                    return false;
                }

                outcome = new(calculation.CalculationId, recovery.Code, recovery.Message);
            }
            else if (calculation.Diagnostic is { } diagnostic)
            {
                outcome = new(calculation.CalculationId, diagnostic.Code, diagnostic.Message);
            }
            else
            {
                outcome = ArtifactIssue(calculation) ?? new(calculation.CalculationId);
            }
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

        var existing = input.Execution;
        var unchanged = existing is not null &&
            existing.CalculationId == outcome.CalculationId &&
            existing.FailureCode == outcome.FailureCode &&
            existing.Reason == outcome.Reason &&
            outcome.FailureCode is not null;
        if (!unchanged)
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
            if (input.Execution is not { CalculationId: { } calculationId, FailureCode: null })
            {
                await runs.SaveCalculationOutcomeAsync(work, input.CalculationNodeId,
                    new(input.Execution?.CalculationId, "CalculationRegistrationInputMismatch",
                        "登记所需的正式科学计算尚未完成。"), ct);
                return;
            }

            var calculation = await calculations.GetAsync(calculationId, ct);
            if (calculation is not { Status: "Completed" } || input.Snapshot is not { } snapshot ||
                !Matches(calculation, Origin(work.RunId, input), input, WorkflowFormulaAdapter.MapSnapshot(snapshot)) ||
                !await MatchesConfirmedInputAsync(calculation, work.RunId, snapshot, ct))
            {
                await runs.SaveCalculationOutcomeAsync(work, input.CalculationNodeId,
                    new(calculationId, "CalculationRegistrationInputMismatch",
                        "保存的科学计算与冻结的登记输入不一致。"), ct);
                return;
            }

            if (ArtifactIssue(calculation) is { } issue)
            {
                await runs.SaveCalculationOutcomeAsync(work, input.CalculationNodeId, issue, ct);
                return;
            }

            calculationIds.Add(calculationId);
            if (calculation.Result?.Outputs is { } outputs)
                steps.AddRange(outputs.Select(output => new WorkflowRegisteredStep(calculationId,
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

    private static WorkflowResultExecution? ArtifactIssue(CalculationExecution calculation) => calculation switch
    {
        { Result: not null } => null,
        { ArtifactState: CalculationArtifactState.Missing } =>
            new(calculation.CalculationId, "CalculationArtifactMissing", "已提交的正式产物当前丢失。"),
        { ArtifactState: CalculationArtifactState.Corrupt } =>
            new(calculation.CalculationId, "CalculationArtifactCorrupt", "正式产物未通过完整性校验。"),
        _ => new(calculation.CalculationId, "CalculationArtifactNotFound", "此计算尚无可用正式产物。"),
    };

    private static WorkflowCalculationOrigin Origin(Guid runId, WorkflowBoundCalculationInput input) =>
        new(runId, input.CalculationNodeId, input.ScanOutput.AcquisitionId,
            input.ScanEvidence.OperationId ?? throw new CalculationRequestException(
                "InvalidScientificInput", "扫描节点交接记录缺少操作身份。"),
            input.ScanEvidence.ReceivedPointCount, input.Target.InstrumentId);
}
