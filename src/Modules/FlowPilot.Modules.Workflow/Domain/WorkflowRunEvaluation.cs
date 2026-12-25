using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal sealed class WorkflowRunEvaluation : IWorkflowRunEvaluation
{
    public const int MaxDisplayNameLength = 200;

    public string? NormalizeDisplayName(string? raw)
    {
        var trimmed = raw?.Trim();
        return trimmed is null || trimmed.Length is 0 or > MaxDisplayNameLength || trimmed.Contains('\0')
            ? null
            : trimmed;
    }

    public WorkflowRunWait? ResolveActiveWait(WorkflowRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.CurrentWait ?? (run.Preparation is { } prep
            ? new WorkflowRunWait(
                prep.WaitId,
                run.CurrentStep.Id,
                run.CurrentStep.Title,
                WorkflowStepRoles.Preparation,
                prep.Instruction,
                prep.Receipt)
            : null);
    }

    public bool IsNextStepScan(WorkflowRevision? revision, string waitNodeId) =>
        revision is not null &&
        WorkflowRunRules.NextStepAfter(revision.Plan, waitNodeId)?.TypeId == WorkflowNodeTypes.MeasurementScan;

    public Guid? SelectRegisteredCalculationId(WorkflowRun run, string configId)
    {
        ArgumentNullException.ThrowIfNull(run);
        var registeredIds = run.Registration?.CalculationIds.ToHashSet();
        return run.Calculations?.FirstOrDefault(c =>
                c.ConfigId == configId &&
                c.CalculationId is { } id &&
                (registeredIds is null || registeredIds.Contains(id)))?.CalculationId
            ?? run.Result?.CalculationId;
    }

    public bool HasMatchingRegisteredSteps(
        IReadOnlyList<WorkflowRegisteredStep>? registered,
        Guid calculationId,
        string calculationNodeId,
        IReadOnlyList<WorkflowOutputStepIdentity> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        var matching = (registered ?? []).Where(step => step.CalculationId == calculationId).ToArray();
        return matching.SequenceEqual(outputs.Select(output =>
            new WorkflowRegisteredStep(calculationId, calculationNodeId, output.StepNumber, output.VariableName)));
    }
}
