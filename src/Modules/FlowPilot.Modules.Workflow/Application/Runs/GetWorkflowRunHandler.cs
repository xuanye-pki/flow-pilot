using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal sealed class GetWorkflowRunHandler(
    IWorkflowReadQueries readQueries,
    IWorkflowSampleInputStore sampleInputs)
{
    public async Task<WorkflowRun?> HandleAsync(string workflowId, Guid runId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        var row = await readQueries.GetRunAsync(workflowId, runId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var evidence = WorkflowRunProjector.NeedsSampleEvidenceForRead(row)
            ? await sampleInputs.ReadAsync(runId, null, ct).ConfigureAwait(false)
            : null;
        return WorkflowRunProjector.ProjectRun(row, evidence);
    }
}
