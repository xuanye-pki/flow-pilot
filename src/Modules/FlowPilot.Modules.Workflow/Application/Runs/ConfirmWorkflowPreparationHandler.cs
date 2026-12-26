using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal sealed class ConfirmWorkflowPreparationHandler(
    IWorkflowUnitOfWork unitOfWork,
    IWorkflowSampleInputStore sampleInputs)
{
    public async Task<WorkflowPreparationResult> HandleAsync(
        string workflowId,
        Guid runId,
        Guid waitId,
        Guid responseKey,
        string operatorName,
        CancellationToken ct = default,
        WorkflowScanTarget? target = null,
        WorkflowSampleInputSubmission? sampleInput = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        await using var tx = await unitOfWork.BeginAsync(durableCommit: true, ct: ct).ConfigureAwait(false);
        var row = await tx.Runs.GetRunForUpdateAsync(workflowId, runId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return new(WorkflowPreparationStatus.RunNotFound);
        }

        var waitRow = await tx.Runs.GetWaitByIdAsync(runId, waitId, ct).ConfigureAwait(false);
        if (waitRow is null)
        {
            return new(WorkflowPreparationStatus.WaitMismatch);
        }

        var plan = row.Plan;
        var nextStep = WorkflowRunRules.NextStepAfter(plan, waitRow.NodeId);
        var nextNodeId = nextStep?.Id ?? waitRow.NodeId;
        var sampleRow = WorkflowRunRules.RequiredSampleRow(row.RunId, row.SampleRowId, waitRow.NodeId, plan);
        var evidence = sampleRow is not null && waitRow.ResponseKey is not null
            ? await sampleInputs.ReadAsync(runId, tx.DbTransaction, ct).ConfigureAwait(false)
            : null;
        var receipt = WorkflowRunRules.ToReceipt(
            waitRow.RunId,
            waitRow.WaitId,
            waitRow.ResponseKey,
            waitRow.OperatorName,
            waitRow.ConfirmedAtUtc,
            waitRow.NextNodeId,
            nextNodeId,
            sampleRow,
            evidence);

        if (receipt is not null && (receipt.ResponseKey != responseKey || receipt.OperatorName != operatorName))
        {
            return new(WorkflowPreparationStatus.ResponseConflict);
        }

        var expectedStatus = waitRow.Role == ChiantiWorkflow.ReviewRole
            ? nameof(WorkflowRunStatus.WaitingForReview)
            : nameof(WorkflowRunStatus.WaitingForPreparation);
        if (receipt is null && (row.CurrentNodeId != waitRow.NodeId || row.Status != expectedStatus))
        {
            return new(WorkflowPreparationStatus.WaitMismatch);
        }

        if (sampleRow is not null && sampleInput is not null && sampleInput.RowId != sampleRow.RowId)
        {
            return new(WorkflowPreparationStatus.SampleRowMismatch);
        }

        if (!WorkflowRunRules.TryOrderSampleValues(sampleRow, sampleInput, out var fields, out var reason))
        {
            return new(receipt is null ? WorkflowPreparationStatus.InvalidSampleInput : WorkflowPreparationStatus.ResponseConflict,
                Reason: reason);
        }

        if (receipt is not null)
        {
            return receipt.SampleInput is null || receipt.SampleInput.Fields.SequenceEqual(fields)
                ? new(WorkflowPreparationStatus.Confirmed, receipt)
                : new(WorkflowPreparationStatus.ResponseConflict);
        }

        var nextStatus = WorkflowRunRules.StatusForStep(nextStep);
        if (nextStep?.TypeId == ChiantiWorkflow.Scan && sampleRow is null)
        {
            await RequireConfirmedSampleInputAsync(tx, row, plan, ct).ConfigureAwait(false);
        }

        var scan = nextStep?.TypeId == ChiantiWorkflow.Scan && target is not null
            ? WorkflowRunRules.CreateScan(target, nextStep.Scan!, nextStep.Id)
            : null;
        var updatedScans = scan is null ? row.Scans : [.. row.Scans, scan];

        WorkflowConfirmedSampleInput? confirmedInput = null;
        if (sampleRow is not null)
        {
            confirmedInput = new(sampleRow.RowId, Guid.NewGuid(), fields);
            if (!await sampleInputs.TryAddAsync(new(runId, waitId, responseKey, confirmedInput), tx.DbTransaction, ct).ConfigureAwait(false))
            {
                return new(WorkflowPreparationStatus.ResponseConflict);
            }
        }

        var confirmedAt = await tx.Runs.TryConfirmWaitAsync(runId, waitId, responseKey, operatorName, nextNodeId, ct).ConfigureAwait(false);
        if (confirmedAt is not { } timestamp)
        {
            return new(WorkflowPreparationStatus.WaitMismatch);
        }

        if (nextStep?.TypeId == ChiantiWorkflow.Manual)
        {
            await tx.Runs.InsertWaitAsync(runId, Guid.NewGuid(), nextStep, ct).ConfigureAwait(false);
        }

        var updated = await tx.Runs.TryUpdateRunAfterWaitConfirmationAsync(
            runId,
            waitRow.NodeId,
            expectedStatus,
            isPreparation: waitRow.Role == ChiantiWorkflow.PreparationRole,
            responseKey,
            operatorName,
            timestamp,
            nextStatus,
            nextNodeId,
            scan,
            updatedScans,
            ct).ConfigureAwait(false);
        if (!updated)
        {
            return new(WorkflowPreparationStatus.WaitMismatch);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(WorkflowPreparationStatus.Confirmed,
            new(runId, waitId, responseKey, operatorName, new(timestamp), nextNodeId, confirmedInput), scan);
    }

    private async Task RequireConfirmedSampleInputAsync(
        IWorkflowTransaction tx,
        WorkflowStoredRun run,
        WorkflowExecutionPlan plan,
        CancellationToken ct)
    {
        if (plan.SampleFields.Count == 0)
        {
            return;
        }

        var nodeId = WorkflowRunRules.SamplePreparationNodeId(plan);
        var waits = await tx.Runs.ReadWaitsAsync(run.RunId, ct).ConfigureAwait(false);
        var wait = waits.SingleOrDefault(item => item.NodeId == nodeId);
        var evidence = await sampleInputs.ReadAsync(run.RunId, tx.DbTransaction, ct).ConfigureAwait(false);
        if (wait is null || WorkflowRunProjector.ToRunWait(wait, run.SampleRowId, plan, evidence).Receipt?.SampleInput is null)
        {
            throw WorkflowRunRules.MissingSampleEvidence();
        }
    }
}
