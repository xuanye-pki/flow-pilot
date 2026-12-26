using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal sealed class WorkflowScanHandlers(
    IWorkflowReadQueries readQueries,
    IWorkflowUnitOfWork unitOfWork,
    IWorkflowSampleInputStore sampleInputs)
{
    public async Task<WorkflowScanExecution?> TryClaimScanAsync(
        string workflowId,
        Guid runId,
        WorkflowScanTarget target,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        var row = await readQueries.GetRunAsync(workflowId, runId, ct).ConfigureAwait(false);
        if (row is null || row.Status != nameof(WorkflowRunStatus.PendingScan))
        {
            return null;
        }

        var plan = row.Plan;
        var currentStep = plan.Steps.SingleOrDefault(s => s.Id == row.CurrentNodeId);
        if (currentStep is not { TypeId: ChiantiWorkflow.Scan, Scan: { } parameters })
        {
            return null;
        }

        if (plan.SampleFields.Count > 0)
        {
            var nodeId = WorkflowRunRules.SamplePreparationNodeId(plan);
            var wait = row.Waits.SingleOrDefault(item => item.NodeId == nodeId);
            var evidence = await sampleInputs.ReadAsync(row.RunId, null, ct).ConfigureAwait(false);
            if (wait is null || WorkflowRunProjector.ToRunWait(wait, row.SampleRowId, plan, evidence).Receipt?.SampleInput is null)
            {
                throw WorkflowRunRules.MissingSampleEvidence();
            }
        }

        if (row.Scans.Any(s => s.NodeId == currentStep.Id))
        {
            return null;
        }

        var scan = WorkflowRunRules.CreateScan(target, parameters, currentStep.Id);
        var updatedScans = row.Scans.Append(scan).ToArray();

        await using var tx = await unitOfWork.BeginAsync(durableCommit: true, ct: ct).ConfigureAwait(false);
        var claimed = await tx.Runs.TryClaimScanAsync(runId, currentStep.Id, row.Scans, scan, updatedScans, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return claimed ? scan : null;
    }

    public async Task RejectScanSubmissionAsync(
        string workflowId,
        Guid runId,
        string idempotencyKey,
        string failureCode,
        string reason,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        var row = await readQueries.GetRunAsync(workflowId, runId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return;
        }

        var scans = row.Scans;
        var index = Array.FindIndex(scans as WorkflowScanExecution[] ?? scans.ToArray(), s => s.IdempotencyKey == idempotencyKey);
        if (index < 0)
        {
            return;
        }

        var previous = scans[index];
        if (!WorkflowRunRules.CanRejectScanSubmission(row.Status, previous))
        {
            return;
        }

        var rejected = previous with
        {
            Phase = WorkflowScanPhase.NeedsAttention,
            FailureCode = failureCode,
            Reason = reason,
        };
        var updatedScans = scans.ToArray();
        updatedScans[index] = rejected;

        await using var tx = await unitOfWork.BeginAsync(durableCommit: true, ct: ct).ConfigureAwait(false);
        var updated = await tx.Runs.TryRejectScanSubmissionAsync(runId, scans, rejected, updatedScans, ct).ConfigureAwait(false);
        if (updated)
        {
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task SaveScanProgressAsync(
        string workflowId,
        Guid runId,
        WorkflowScanExecution previous,
        WorkflowScanExecution current,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        var row = await readQueries.GetRunAsync(workflowId, runId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return;
        }

        var scans = row.Scans;
        var scanArray = scans as WorkflowScanExecution[] ?? scans.ToArray();
        var index = Array.FindIndex(scanArray, s => s.IdempotencyKey == previous.IdempotencyKey && s.NodeId == previous.NodeId);
        if (index < 0 || scanArray[index] != previous)
        {
            return;
        }

        var updatedScans = scanArray.ToArray();
        updatedScans[index] = current;

        var (status, nextNodeId, nextStep) = WorkflowRunRules.EvaluateScanProgress(row.Plan, row.CurrentNodeId, previous, current);

        await using var tx = await unitOfWork.BeginAsync(durableCommit: true, ct: ct).ConfigureAwait(false);
        var updated = await tx.Runs.TrySaveScanProgressAsync(runId, scanArray, current, updatedScans, status, nextNodeId, ct).ConfigureAwait(false);
        if (updated && nextStep?.TypeId == ChiantiWorkflow.Manual)
        {
            await tx.Runs.InsertWaitAsync(runId, Guid.NewGuid(), nextStep, ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
}
