using System.Data.Common;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server.Integration;

internal sealed class WorkflowSampleInputStoreAdapter(IAnalysisSampleInputs inputs) : IWorkflowSampleInputStore
{
    public async Task<WorkflowSampleInputEvidence?> ReadAsync(Guid analysisScopeId, DbTransaction? transaction, CancellationToken ct)
    {
        var input = await inputs.ReadAsync(analysisScopeId, transaction, ct);
        return input is null ? null : new(input.AnalysisScopeId, input.WaitId, input.ResponseKey,
            new(input.RowId, input.InputRevisionId, input.Fields.Select(field =>
                new WorkflowSampleValue(field.Name, field.Unit, field.Value)).ToArray()));
    }

    public Task<bool> TryAddAsync(WorkflowSampleInputEvidence evidence, DbTransaction transaction, CancellationToken ct) =>
        inputs.TryAddAsync(new(evidence.AnalysisScopeId, evidence.Input.RowId, evidence.WaitId, evidence.ResponseKey,
            evidence.Input.InputRevisionId, evidence.Input.Fields.Select(field =>
                new AnalysisSampleValue(field.Name, field.Unit, field.Value)).ToArray()), transaction, ct);
}
