using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Definitions;

internal sealed class PublishWorkflowHandler(
    IWorkflowUnitOfWork unitOfWork,
    IWorkflowDependencyLookup dependencies,
    IWorkflowFormulaValidator formulaValidator)
{
    public const string MethodsBindingLockKey = "methods.binding";

    public async Task<WorkflowPublicationResult> HandleAsync(
        string workflowId,
        long expectedVersion,
        CancellationToken ct = default,
        string? publishedBy = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        var draft = await tx.Definitions.GetDraftAsync(workflowId, forUpdate: true, ct).ConfigureAwait(false);
        var existing = await tx.Definitions.GetRevisionByDraftVersionAsync(workflowId, expectedVersion, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new(Revision: existing);
        }

        if (draft is null || draft.Version != expectedVersion)
        {
            var fallbackVersion = string.Equals(workflowId, ChiantiWorkflow.DefinitionId, StringComparison.Ordinal)
                ? ChiantiWorkflow.InitialDraft.Version
                : 0;
            return new(CurrentVersion: draft?.Version ?? fallbackVersion);
        }

        // Hold eligibility stable through commit. Methods takes the exclusive counterpart on archive.
        await tx.AcquireAdvisoryLockSharedAsync(MethodsBindingLockKey, ct).ConfigureAwait(false);
        var (plan, issues) = await WorkflowDefinitionRules.CompileAsync(
            draft.Definition,
            dependencies,
            formulaValidator,
            ct,
            expectedDefinitionId: workflowId).ConfigureAwait(false);
        if (plan is null)
        {
            return new(Issues: issues);
        }

        var revision = await tx.Definitions.InsertRevisionAsync(
            Guid.NewGuid(),
            workflowId,
            expectedVersion,
            plan,
            publishedBy,
            ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(Revision: revision);
    }
}
