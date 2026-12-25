using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Definitions;

internal sealed class ValidateWorkflowDefinitionHandler(
    IWorkflowDependencyLookup dependencies,
    IWorkflowFormulaValidator formulaValidator)
{
    public async Task<IReadOnlyList<WorkflowIssue>> HandleAsync(
        string workflowId,
        WorkflowDefinition definition,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);
        return (await WorkflowDefinitionRules.CompileAsync(
            definition,
            dependencies,
            formulaValidator,
            ct,
            expectedDefinitionId: workflowId).ConfigureAwait(false)).Issues;
    }
}
