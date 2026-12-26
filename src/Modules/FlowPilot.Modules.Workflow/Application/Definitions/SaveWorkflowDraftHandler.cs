using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Definitions;

internal sealed class SaveWorkflowDraftHandler(IWorkflowUnitOfWork unitOfWork)
{
    public async Task<WorkflowDraftResult> HandleAsync(
        string workflowId,
        SaveWorkflowDraft request,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);
        ArgumentNullException.ThrowIfNull(request);

        var issues = WorkflowDefinitionRules.CheckDraft(request, out var definition, expectedDefinitionId: workflowId);
        if (issues.Count > 0)
        {
            return new(Issues: issues);
        }

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        var version = await tx.Definitions.TryUpdateDraftAsync(
            workflowId,
            request.ExpectedVersion,
            WorkflowFormulas.FormatVersion,
            definition,
            request.Positions,
            ct).ConfigureAwait(false);

        if (version is null)
        {
            var current = await tx.Definitions.GetDraftAsync(workflowId, forUpdate: false, ct).ConfigureAwait(false);
            var fallbackVersion = string.Equals(workflowId, ChiantiWorkflow.DefinitionId, StringComparison.Ordinal)
                ? ChiantiWorkflow.InitialDraft.Version
                : 0;
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new(CurrentVersion: current?.Version ?? fallbackVersion);
        }

        var latest = await tx.Definitions.GetLatestRevisionSummaryAsync(workflowId, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(Draft: new(version.Value, definition, request.Positions, latest));
    }
}
