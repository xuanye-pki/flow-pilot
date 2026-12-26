namespace FlowPilot.Modules.Workflow.Contracts;

public sealed record WorkflowOutputStepIdentity(int StepNumber, string VariableName);

public interface IWorkflowRunEvaluation
{
    string? NormalizeDisplayName(string? raw);

    WorkflowRunWait? ResolveActiveWait(WorkflowRun run);

    bool IsNextStepScan(WorkflowRevision? revision, string waitNodeId);

    Guid? SelectRegisteredCalculationId(WorkflowRun run, string configId);

    bool HasMatchingRegisteredSteps(
        IReadOnlyList<WorkflowRegisteredStep>? registered,
        Guid calculationId,
        string calculationNodeId,
        IReadOnlyList<WorkflowOutputStepIdentity> outputs);
}
