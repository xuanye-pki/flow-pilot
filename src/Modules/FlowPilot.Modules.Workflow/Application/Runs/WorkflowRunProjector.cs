using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal static class WorkflowRunProjector
{
    public static WorkflowRunWait ToRunWait(
        WorkflowStoredWait wait,
        Guid? sampleRowId,
        WorkflowExecutionPlan plan,
        WorkflowSampleInputEvidence? evidence)
    {
        var nextNodeId = wait.NextNodeId ?? WorkflowRunRules.NextStepAfter(plan, wait.NodeId)?.Id ?? wait.NodeId;
        var sampleRow = WorkflowRunRules.RequiredSampleRow(wait.RunId, sampleRowId, wait.NodeId, plan);
        var receipt = WorkflowRunRules.ToReceipt(
            wait.RunId,
            wait.WaitId,
            wait.ResponseKey,
            wait.OperatorName,
            wait.ConfirmedAtUtc,
            wait.NextNodeId,
            nextNodeId,
            sampleRow,
            evidence);
        return new(wait.WaitId, wait.NodeId, wait.NodeTitle, wait.Role, wait.Instruction, receipt, sampleRow);
    }

    public static WorkflowRun ProjectRun(WorkflowStoredRun row, WorkflowSampleInputEvidence? evidence)
    {
        var plan = row.Plan;
        var stepIndex = WorkflowRunRules.StepIndexMap(plan);
        var waits = row.Waits
            .OrderBy(w => stepIndex.GetValueOrDefault(w.NodeId, int.MaxValue))
            .Select(w => ToRunWait(w, row.SampleRowId, plan, evidence))
            .ToArray();
        var currentStep = plan.Steps.Single(step => step.Id == row.CurrentNodeId);
        var currentWait = currentStep.TypeId == ChiantiWorkflow.Manual
            ? waits.SingleOrDefault(w => w.NodeId == currentStep.Id)
            : null;
        var prepWait = waits.FirstOrDefault(w => w.Role == ChiantiWorkflow.PreparationRole);
        var preparation = prepWait is null ? null : new WorkflowPreparationWait(prepWait.WaitId, prepWait.Instruction, prepWait.Receipt);

        var activeScan = currentStep.TypeId == ChiantiWorkflow.Scan
            ? row.Scans.SingleOrDefault(s => s.NodeId == currentStep.Id)
            : row.Scans.LastOrDefault();

        var activeCalc = currentStep.TypeId == ChiantiWorkflow.Processing
            ? row.Calculations.SingleOrDefault(c => c.NodeId == currentStep.Id)
            : row.Calculations.LastOrDefault();
        var result = row.Result ?? (activeCalc is null
            ? null
            : new WorkflowResultExecution(activeCalc.CalculationId, activeCalc.FailureCode, activeCalc.Reason));

        return new(
            row.RunId,
            new(row.SampleId, row.SampleName),
            new(row.RevisionId, row.DefinitionId, row.RevisionNumber, row.DraftVersion,
                new(row.PublishedAtUtc), row.PublishedBy),
            plan.Title,
            Enum.Parse<WorkflowRunStatus>(row.Status),
            currentStep,
            preparation,
            new(row.StartedAtUtc),
            activeScan,
            result,
            currentWait,
            waits,
            row.Scans,
            row.Calculations,
            row.Registration);
    }

    public static bool NeedsSampleEvidenceForRead(WorkflowStoredRun row)
    {
        if (row.Plan.SampleFields.Count == 0)
        {
            return false;
        }

        var prepNodeId = WorkflowRunRules.SamplePreparationNodeId(row.Plan);
        return row.Waits.Any(wait => wait.ResponseKey is not null && wait.NodeId == prepNodeId);
    }

    public static Task<WorkflowSampleInputEvidence?> ReadRequiredSampleEvidenceAsync(
        WorkflowStoredRun row,
        IWorkflowSampleInputStore sampleInputs,
        CancellationToken ct = default) =>
        NeedsSampleEvidenceForRead(row)
            ? sampleInputs.ReadAsync(row.RunId, null, ct)
            : Task.FromResult<WorkflowSampleInputEvidence?>(null);

    public static void ValidateSamplePreparationEvidence(
        WorkflowStoredRun row,
        WorkflowSampleInputEvidence? evidence)
    {
        foreach (var wait in row.Waits)
        {
            _ = ToRunWait(wait, row.SampleRowId, row.Plan, evidence);
        }
    }

    public static async Task<WorkflowSampleInputEvidence?> ReadAndValidateSampleEvidenceAsync(
        WorkflowStoredRun row,
        IWorkflowSampleInputStore sampleInputs,
        CancellationToken ct = default)
    {
        var evidence = await ReadRequiredSampleEvidenceAsync(row, sampleInputs, ct).ConfigureAwait(false);
        ValidateSamplePreparationEvidence(row, evidence);
        return evidence;
    }

    public static WorkflowResultWork? ToPendingResultWork(WorkflowStoredRun row)
    {
        if (!WorkflowRunRules.IsPendingResultWork(row.Status, row.CurrentNodeId, row.Calculations, row.Result))
        {
            return null;
        }

        return WorkflowRunRules.BuildPendingResultWork(
            row.RunId,
            row.Plan,
            row.CurrentNodeId,
            row.Scans,
            row.Calculations);
    }
}
