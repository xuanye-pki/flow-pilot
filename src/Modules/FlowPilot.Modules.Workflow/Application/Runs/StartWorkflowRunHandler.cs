using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal sealed class StartWorkflowRunHandler(
    IWorkflowReadQueries readQueries,
    IWorkflowUnitOfWork unitOfWork,
    GetWorkflowRunHandler getRun,
    IWorkflowFormulaValidator formulas)
{
    public async Task<WorkflowRun?> HandleAsync(
        string workflowId,
        WorkflowSampleSnapshot sample,
        Guid revisionId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        var revision = await readQueries.GetRevisionAsync(workflowId, revisionId, ct).ConfigureAwait(false);
        if (revision is null || revision.Plan.Steps.Count == 0)
        {
            return null;
        }

        foreach (var step in revision.Plan.Steps.Where(step => step.TypeId == ChiantiWorkflow.Processing))
        {
            if (step.Processing?.ProcessingConfigSnapshot is not { } snapshot)
            {
                throw new WorkflowCompatibilityException("WorkflowLegacyProcessingUnsupported",
                    "旧目录处理配置仅支持独立重处理。请发布包含处理步骤的新工作流修订。");
            }

            formulas.RequireExecutable(snapshot);
        }

        var runId = Guid.NewGuid();
        var firstStep = revision.Plan.Steps[0];
        var status = WorkflowRunRules.StatusForStep(firstStep);
        Guid? waitId = null;
        Guid? prepWaitId = null;

        await using var tx = await unitOfWork.BeginAsync(durableCommit: true, ct: ct).ConfigureAwait(false);
        if (firstStep.TypeId == ChiantiWorkflow.Manual)
        {
            waitId = Guid.NewGuid();
            if (firstStep.ManualConfirmation!.Role == ChiantiWorkflow.PreparationRole)
            {
                prepWaitId = waitId;
            }
        }

        await tx.Runs.InsertRunAsync(runId, revisionId, sample, status, firstStep.Id, prepWaitId, ct).ConfigureAwait(false);
        if (waitId is { } newWaitId)
        {
            await tx.Runs.InsertWaitAsync(runId, newWaitId, firstStep, ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return await getRun.HandleAsync(workflowId, runId, ct).ConfigureAwait(false);
    }
}
