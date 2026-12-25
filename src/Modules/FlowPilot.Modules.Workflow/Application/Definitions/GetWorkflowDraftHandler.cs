using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Definitions;

internal sealed class GetWorkflowDraftHandler(
    IWorkflowReadQueries readQueries,
    IWorkflowUnitOfWork unitOfWork)
{
    public async Task<WorkflowDraft?> HandleAsync(string workflowId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        var existing = await readQueries.GetDraftAsync(workflowId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        if (!string.Equals(workflowId, ChiantiWorkflow.DefinitionId, StringComparison.Ordinal))
        {
            return null;
        }

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        await tx.Definitions.EnsureDraftExistsAsync(
            ChiantiWorkflow.InitialDraft,
            WorkflowFormulas.FormatVersion,
            ct).ConfigureAwait(false);
        var stored = await tx.Definitions.GetDraftAsync(workflowId, forUpdate: false, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"Missing workflow draft for '{workflowId}'.");
        var latest = await tx.Definitions.GetLatestRevisionSummaryAsync(workflowId, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(stored.Version, stored.Definition, stored.Positions, latest);
    }
}
