using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal sealed class WorkflowResultHandlers(
    IWorkflowReadQueries readQueries,
    IWorkflowUnitOfWork unitOfWork)
{
    public async Task SaveCalculationOutcomeAsync(
        string workflowId,
        WorkflowResultWork work,
        string calculationNodeId,
        WorkflowResultExecution result,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(result);

        var input = work.ProcessingInput?.CalculationNodeId == calculationNodeId
            ? work.ProcessingInput
            : work.RegistrationInputs?.FirstOrDefault(i => i.CalculationNodeId == calculationNodeId)
                ?? throw new InvalidDataException($"Calculation node '{calculationNodeId}' is not part of the active workflow work.");

        var row = await readQueries.GetRunAsync(workflowId, work.RunId, ct).ConfigureAwait(false);
        if (row is null || row.CurrentNodeId != work.CurrentStep.Id || row.Status == nameof(WorkflowRunStatus.Completed))
        {
            return;
        }

        var previousCalcs = row.Calculations;
        var (readyToAdvance, newStatus, newNodeId, nextStep) = WorkflowRunRules.EvaluateCalculationOutcomeTransition(
            work,
            row.Status,
            row.CurrentNodeId,
            calculationNodeId,
            result);
        var updatedEntry = new WorkflowCalculationExecution(
            input.CalculationNodeId,
            input.CalculationNodeTitle,
            input.ConfigId,
            input.PathLengthMm,
            input.SourceNodeId,
            result.CalculationId,
            readyToAdvance ? "Completed" : "NeedsAttention",
            result.FailureCode,
            result.Reason);
        var updatedCalcs = previousCalcs
            .Where(c => c.NodeId != calculationNodeId)
            .Append(updatedEntry)
            .ToArray();

        await using var tx = await unitOfWork.BeginAsync(durableCommit: true, ct: ct).ConfigureAwait(false);
        var updated = await tx.Runs.TrySaveCalculationOutcomeAsync(
            work.RunId,
            row.Status,
            row.CurrentNodeId,
            previousCalcs,
            result,
            updatedCalcs,
            newStatus,
            newNodeId,
            ct).ConfigureAwait(false);
        if (!updated)
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            return;
        }

        if (readyToAdvance && nextStep?.TypeId == ChiantiWorkflow.Manual)
        {
            await tx.Runs.InsertWaitAsync(work.RunId, Guid.NewGuid(), nextStep, ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task RegisterResultAsync(
        string workflowId,
        WorkflowResultWork work,
        IReadOnlyList<Guid> calculationIds,
        IReadOnlyList<WorkflowRegisteredStep>? steps,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);
        ArgumentNullException.ThrowIfNull(work);

        if (await readQueries.GetRunAsync(workflowId, work.RunId, ct).ConfigureAwait(false) is null)
        {
            return;
        }

        var registration = new WorkflowRegistrationExecution(work.CurrentStep.Id, DateTimeOffset.UtcNow, calculationIds, steps);

        await using var tx = await unitOfWork.BeginAsync(durableCommit: true, ct: ct).ConfigureAwait(false);
        var updated = await tx.Runs.TryRegisterResultAsync(work.RunId, work.CurrentStep.Id, registration, ct).ConfigureAwait(false);
        if (!updated)
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            return;
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
}
