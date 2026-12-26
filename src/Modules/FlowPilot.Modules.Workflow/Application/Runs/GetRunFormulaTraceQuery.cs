using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal sealed class GetRunFormulaTraceQuery(
    IWorkflowReadQueries readQueries,
    IWorkflowSampleInputStore sampleInputs)
{
    private const string CompletedStatus = "Completed";
    private const string PendingStatus = "Pending";

    public async Task<WorkflowFormulaTraceResult> GetRevisionTraceAsync(
        string workflowId,
        Guid revisionId,
        string nodeId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);

        var revision = await readQueries.GetRevisionAsync(workflowId, revisionId, ct).ConfigureAwait(false);
        if (revision is null)
        {
            return new(WorkflowFormulaTraceStatus.RevisionNotFound);
        }

        var processing = FindProcessing(revision, nodeId);
        if (processing is null)
        {
            return new(WorkflowFormulaTraceStatus.ProcessingNodeNotFound);
        }

        return processing.ProcessingConfigSnapshot is { } snapshot
            ? new(WorkflowFormulaTraceStatus.Ok, Trace: Project(nodeId, snapshot))
            : new(WorkflowFormulaTraceStatus.MissingEvidence);
    }

    public async Task<WorkflowFormulaTraceResult> GetRunTraceAsync(
        string workflowId,
        Guid runId,
        string nodeId,
        IWorkflowCalculationEvidenceReader calculationEvidence,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);
        ArgumentNullException.ThrowIfNull(calculationEvidence);

        var run = await readQueries.GetRunAsync(workflowId, runId, ct).ConfigureAwait(false);
        if (run is null)
        {
            return new(WorkflowFormulaTraceStatus.RunNotFound);
        }

        await WorkflowRunProjector.ReadAndValidateSampleEvidenceAsync(run, sampleInputs, ct).ConfigureAwait(false);
        return await ReadRunTraceAsync(workflowId, run, nodeId, calculationEvidence, ct).ConfigureAwait(false);
    }

    public async Task<WorkflowFormulaTraceResult> GetRegisteredResultTraceAsync(
        string workflowId,
        Guid runId,
        Guid calculationId,
        int stepNumber,
        IWorkflowCalculationEvidenceReader calculationEvidence,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);
        ArgumentNullException.ThrowIfNull(calculationEvidence);

        var run = await readQueries.GetRunAsync(workflowId, runId, ct).ConfigureAwait(false);
        if (run is null)
        {
            return new(WorkflowFormulaTraceStatus.RegisteredStepNotFound);
        }

        await WorkflowRunProjector.ReadAndValidateSampleEvidenceAsync(run, sampleInputs, ct).ConfigureAwait(false);
        if (run.Status != nameof(WorkflowRunStatus.Completed))
        {
            return new(WorkflowFormulaTraceStatus.RegisteredStepNotFound);
        }

        if (run.Registration is not { } registration)
        {
            return run.Calculations.Any(node => node.CalculationId == calculationId)
                ? new(WorkflowFormulaTraceStatus.MissingEvidence)
                : new(WorkflowFormulaTraceStatus.RegisteredStepNotFound);
        }

        if (!registration.CalculationIds.Contains(calculationId))
        {
            return new(WorkflowFormulaTraceStatus.RegisteredStepNotFound);
        }

        if (registration.Steps is not { } steps)
        {
            return new(WorkflowFormulaTraceStatus.MissingEvidence);
        }

        var matches = steps.Where(step => step.CalculationId == calculationId && step.StepNumber == stepNumber).ToArray();
        return matches switch
        {
            [var registered] => await ReadRunTraceAsync(
                workflowId, run, registered.CalculationNodeId, calculationEvidence, ct, registered).ConfigureAwait(false),
            [] => new(WorkflowFormulaTraceStatus.RegisteredStepNotFound),
            _ => new(WorkflowFormulaTraceStatus.MissingEvidence),
        };
    }

    private async Task<WorkflowFormulaTraceResult> ReadRunTraceAsync(
        string workflowId,
        WorkflowStoredRun run,
        string nodeId,
        IWorkflowCalculationEvidenceReader calculationEvidence,
        CancellationToken ct,
        WorkflowRegisteredStep? registered = null)
    {
        var revision = await readQueries.GetRevisionAsync(workflowId, run.RevisionId, ct).ConfigureAwait(false);
        if (revision is null)
        {
            return new(WorkflowFormulaTraceStatus.MissingEvidence);
        }

        var processing = FindProcessing(revision, nodeId);
        if (processing is null)
        {
            return registered is null
                ? new(WorkflowFormulaTraceStatus.ProcessingNodeNotFound)
                : new(WorkflowFormulaTraceStatus.MissingEvidence);
        }

        if (processing.ProcessingConfigSnapshot is not { } snapshot)
        {
            return new(WorkflowFormulaTraceStatus.MissingEvidence);
        }

        if (registered is not null &&
            (registered.StepNumber < 1 ||
             registered.StepNumber > snapshot.Steps.Count ||
             snapshot.Steps[registered.StepNumber - 1] is not { RegisterResult: true } step ||
             step.Name != registered.VariableName))
        {
            return new(WorkflowFormulaTraceStatus.MissingEvidence);
        }

        var trace = Project(nodeId, snapshot);
        var node = run.Calculations.FirstOrDefault(candidate => candidate.NodeId == nodeId);
        var calculation = await calculationEvidence
            .FindWorkflowCalculationAsync(run.RunId, nodeId, snapshot, ct)
            .ConfigureAwait(false);

        if (calculation is null)
        {
            return node?.CalculationId is not null ||
                   node?.Status == CompletedStatus ||
                   run.Status == nameof(WorkflowRunStatus.Completed)
                ? new(WorkflowFormulaTraceStatus.MissingEvidence)
                : new(
                    WorkflowFormulaTraceStatus.Ok,
                    ExecutionTrace: new WorkflowExecutionFormulaTraceData(trace, node?.Status ?? PendingStatus));
        }

        if (calculation.OriginRunId != run.RunId ||
            calculation.OriginCalculationNodeId != nodeId ||
            (node?.CalculationId is { } id && id != calculation.CalculationId) ||
            (registered is not null &&
             (registered.CalculationId != calculation.CalculationId || calculation.Status != CompletedStatus)) ||
            !calculation.ConfigMatchesExpectedSnapshot)
        {
            return new(WorkflowFormulaTraceStatus.MissingEvidence);
        }

        if (!TryProjectInputs(calculation.SampleInput, snapshot.SampleFields, run.RunId, out var actualInputs))
        {
            return new(WorkflowFormulaTraceStatus.MissingEvidence);
        }

        if ((calculation.Status == CompletedStatus || node?.Status == CompletedStatus) && !calculation.HasProvenance ||
            calculation.HasProvenance && !calculation.VersionBasisMatches)
        {
            return new(WorkflowFormulaTraceStatus.MissingEvidence);
        }

        return new(
            WorkflowFormulaTraceStatus.Ok,
            ExecutionTrace: new WorkflowExecutionFormulaTraceData(
                trace,
                node?.Status ?? calculation.Status,
                actualInputs,
                calculation.HasProvenance ? calculation.ExecutedVersions : null));
    }

    private static bool TryProjectInputs(
        WorkflowCalculationSampleInputEvidence? input,
        IReadOnlyList<WorkflowNumericVariable> declarations,
        Guid runId,
        out IReadOnlyList<WorkflowFormulaTraceActualInput> actualInputs)
    {
        actualInputs = [];
        if (input is null)
        {
            return declarations.Count == 0;
        }

        if (input.AnalysisScopeId != runId ||
            input.RowId == Guid.Empty ||
            input.InputRevisionId == Guid.Empty ||
            input.Fields is null ||
            input.Fields.Count != declarations.Count)
        {
            return false;
        }

        var fields = new List<WorkflowFormulaTraceActualInput>(declarations.Count);
        foreach (var (declaration, field) in declarations.Zip(input.Fields))
        {
            if (field is null ||
                field.Name != declaration.Name ||
                field.Unit != declaration.Unit ||
                !double.IsFinite(field.Value) ||
                field.Value <= 0)
            {
                return false;
            }

            fields.Add(new(field.Name, DisplayUnit(field.Unit), field.Value));
        }

        actualInputs = fields;
        return true;
    }

    private static WorkflowProcessing? FindProcessing(WorkflowRevision revision, string nodeId) =>
        revision.Plan.Steps.FirstOrDefault(step => step.Id == nodeId)?.Processing;

    private static WorkflowFormulaTraceData Project(string nodeId, WorkflowProcessingConfigSnapshot snapshot) =>
        new(
            nodeId,
            new(
                snapshot.Spectrum.Name,
                snapshot.Spectrum.Type,
                snapshot.Spectrum.Unit,
                snapshot.Spectrum.Source.NodeId,
                snapshot.Spectrum.Source.PortId),
            snapshot.SampleFields.Select(field => new WorkflowFormulaTraceSampleField(
                field.Name,
                field.Type,
                DisplayUnit(field.Unit),
                "sampleRow",
                field.Name)).ToArray(),
            snapshot.Steps.Select(step => new WorkflowFormulaTraceEquation(
                step.Name,
                step.Expression,
                DisplayUnit(step.Unit),
                step.RegisterResult)).ToArray(),
            snapshot.FormulaRevision,
            snapshot.FormatVersion,
            snapshot.NumericPolicy,
            new(
                snapshot.ProcessorId,
                snapshot.ProcessorVersion,
                snapshot.ParserVersion,
                snapshot.ExpressionSemanticsVersion,
                snapshot.Functions.Select(function => new WorkflowFormulaTraceFunction(
                    function.Name, function.Arity, function.Version)).ToArray()),
            snapshot.MethodBinding);

    private static string? DisplayUnit(string? unit) => string.IsNullOrEmpty(unit) ? null : unit;
}
