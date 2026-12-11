using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.AspNetCore.Mvc;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

namespace FlowPilot.Server.Endpoints;

internal static class WorkflowFormulaTraceEndpoints
{
    public static void MapRevisionFormulaTrace(RouteGroupBuilder group)
    {
        group.MapGet("/revisions/{revisionId:guid}/nodes/{nodeId}/formula-trace", GetRevisionAsync)
            .WithName("GetWorkflowRevisionFormulaTrace")
            .WithSummary("D7 frozen formula trace: node, declarations, ordered equations and frozen versions only.")
            .WithDescription("Spectrum unit is its ordinate type. Sample field source is sampleRow and fieldName matches name exactly. "
                + "Equations are in frozen order and only registerResult steps are eligible for result registration. "
                + "The frozen version lists only functions used by the formula.")
            .Produces<WorkflowFormulaTrace>()
            .Produces<ApiErrorResponse>(404)
            .Produces<ApiErrorResponse>(409)
            .Produces<ApiErrorResponse>(422);
    }

    public static void MapRunFormulaTrace(RouteGroupBuilder group)
    {
        group.MapGet("/{runId:guid}/nodes/{nodeId}/formula-trace", GetRunAsync)
            .WithName("GetWorkflowRunFormulaTrace")
            .WithSummary("D7 node trace with status; inputs only after acceptance, versions only from execution evidence.")
            .WithDescription("Projects the frozen formula and node status. Omits actualInputs until this node's calculation is accepted. "
                + "Omits executedVersions until execution evidence is recorded; entries align with equations by position. "
                + "Returns 409 if required evidence is missing or inconsistent.")
            .Produces<WorkflowExecutionFormulaTrace>()
            .Produces<ApiErrorResponse>(404)
            .Produces<ApiErrorResponse>(409);

        group.MapGet("/{runId:guid}/results/{calculationId:guid}/steps/{stepNumber:int}/formula-trace", GetResultAsync)
            .WithName("GetWorkflowRegisteredResultFormulaTrace")
            .WithSummary("D7 trace for the node of a registered calculation step, without result values.")
            .WithDescription("Uses the run's persisted registration to identify a one-based step of the specified calculation. "
                + "Returns that node's full frozen equation sequence, accepted inputs, status and recorded execution versions, "
                + "without registered or intermediate values. Returns 409 if required evidence is missing or inconsistent.")
            .Produces<WorkflowExecutionFormulaTrace>()
            .Produces<ApiErrorResponse>(404)
            .Produces<ApiErrorResponse>(409);
    }

    private static async Task<IResult> GetRevisionAsync(Guid revisionId, string nodeId,
        [FromServices] IWorkflowRevisions revisions, CancellationToken ct)
    {
        var revision = await revisions.GetRevisionAsync(revisionId, ct);
        if (revision is null)
            return NotFound("WorkflowRevisionNotFound", "未找到已发布修订。");
        var processing = FindProcessing(revision, nodeId);
        if (processing is null)
            return NotFound("WorkflowProcessingNodeNotFound", "未找到处理节点。");

        return processing.ProcessingConfigSnapshot is { } snapshot
            ? Results.Ok(Project(nodeId, snapshot))
            : MissingEvidence();
    }

    private static WorkflowProcessing? FindProcessing(WorkflowRevision revision, string nodeId) =>
        revision.Plan.Steps.FirstOrDefault(step => step.Id == nodeId)?.Processing;

    private static async Task<IResult> GetRunAsync(Guid runId, string nodeId, [FromServices] IWorkflowRuns runs,
        [FromServices] IWorkflowRevisions revisions, [FromServices] IScientificCalculations calculations,
        CancellationToken ct)
    {
        var run = await runs.GetRunAsync(runId, ct);
        return run is null
            ? NotFound("WorkflowRunNotFound", "未找到工作流运行。")
            : await ReadRunTraceAsync(run, nodeId, revisions, calculations, ct);
    }

    private static async Task<IResult> GetResultAsync(Guid runId, Guid calculationId, int stepNumber,
        [FromServices] IWorkflowRuns runs, [FromServices] IWorkflowRevisions revisions,
        [FromServices] IScientificCalculations calculations, CancellationToken ct)
    {
        var run = await runs.GetRunAsync(runId, ct);
        if (run is not { Status: WorkflowRunStatus.Completed })
            return ResultNotFound();
        if (run.Registration is not { } registration)
            return run.Calculations?.Any(node => node.CalculationId == calculationId) == true
                ? MissingEvidence() : ResultNotFound();
        if (!registration.CalculationIds.Contains(calculationId))
            return ResultNotFound();
        if (registration.Steps is not { } steps)
            return MissingEvidence();

        var matches = steps.Where(step => step.CalculationId == calculationId && step.StepNumber == stepNumber).ToArray();
        return matches switch
        {
            [var registered] => await ReadRunTraceAsync(run, registered.CalculationNodeId, revisions, calculations, ct, registered),
            [] => ResultNotFound(),
            _ => MissingEvidence(),
        };
    }

    private static async Task<IResult> ReadRunTraceAsync(WorkflowRun run, string nodeId, IWorkflowRevisions revisions,
        IScientificCalculations calculations, CancellationToken ct, WorkflowRegisteredStep? registered = null)
    {
        var revision = await revisions.GetRevisionAsync(run.Revision.RevisionId, ct);
        if (revision is null)
            return MissingEvidence();
        var processing = FindProcessing(revision, nodeId);
        if (processing is null)
            return registered is null ? NotFound("WorkflowProcessingNodeNotFound", "未找到处理节点。") : MissingEvidence();
        if (processing.ProcessingConfigSnapshot is not { } snapshot)
            return MissingEvidence();

        if (registered is not null && (registered.StepNumber < 1 || registered.StepNumber > snapshot.Steps.Count ||
            snapshot.Steps[registered.StepNumber - 1] is not { RegisterResult: true } step || step.Name != registered.VariableName))
            return MissingEvidence();

        var trace = Project(nodeId, snapshot);
        var node = run.Calculations?.FirstOrDefault(candidate => candidate.NodeId == nodeId);
        var calculation = await calculations.FindWorkflowCalculationAsync(run.RunId, nodeId, ct);
        if (calculation is null)
            return node?.CalculationId is not null || node?.Status == "Completed" || run.Status == WorkflowRunStatus.Completed
                ? MissingEvidence()
                : Results.Ok(new WorkflowExecutionFormulaTrace(trace, node?.Status ?? "Pending"));

        var expectedConfig = WorkflowFormulaAdapter.MapSnapshot(snapshot);
        if (calculation.Workflow is not { } origin || origin.RunId != run.RunId || origin.CalculationNodeId != nodeId ||
            (node?.CalculationId is { } id && id != calculation.CalculationId) ||
            (registered is not null && (registered.CalculationId != calculation.CalculationId || calculation.Status != "Completed")) ||
            JsonSerializer.Serialize(calculation.Config) != JsonSerializer.Serialize(expectedConfig))
            return MissingEvidence();

        if (!TryProjectInputs(calculation, snapshot.SampleFields, run.RunId, out var actualInputs))
            return MissingEvidence();
        var provenance = calculation.Provenance;
        if ((calculation.Status == "Completed" || node?.Status == "Completed") && provenance is null ||
            provenance is not null && !MatchesVersionBasis(calculation, provenance))
            return MissingEvidence();

        return Results.Ok(new WorkflowExecutionFormulaTrace(trace, node?.Status ?? calculation.Status, actualInputs,
            provenance?.Steps.Select(step => new FormulaTraceVersion(step.ProcessorId, step.ProcessorVersion,
                step.ParserVersion, step.ExpressionSemanticsVersion, step.Functions.Select(function =>
                    new FormulaTraceFunction(function.Name, function.Arity, function.Version)).ToArray())).ToArray()));
    }

    private static bool TryProjectInputs(CalculationExecution calculation, IReadOnlyList<WorkflowNumericVariable> declarations,
        Guid runId, out IReadOnlyList<FormulaTraceActualInput> actualInputs)
    {
        actualInputs = [];
        if (calculation.Input.SampleInput is not { } input)
            return declarations.Count == 0;
        if (input.AnalysisScopeId != runId || input.RowId == Guid.Empty || input.InputRevisionId == Guid.Empty ||
            input.Fields is null || input.Fields.Count != declarations.Count)
            return false;
        var fields = new List<FormulaTraceActualInput>(declarations.Count);
        foreach (var (declaration, field) in declarations.Zip(input.Fields))
        {
            if (field is null || field.Name != declaration.Name || field.Unit != declaration.Unit ||
                !double.IsFinite(field.Value) || field.Value <= 0)
                return false;
            fields.Add(new(field.Name, DisplayUnit(field.Unit), field.Value));
        }
        actualInputs = fields;
        return true;
    }

    private static bool MatchesVersionBasis(CalculationExecution calculation, CalculationProvenance provenance) =>
        provenance.CalculationId == calculation.CalculationId && provenance.AttemptId != Guid.Empty &&
        provenance.NumericPolicy == calculation.Config.NumericPolicy && provenance.Steps is { } steps &&
        steps.Count == calculation.Config.Steps.Count &&
        steps.Zip(calculation.Config.Steps).All(pair => pair.First is { } actual &&
            actual.ProcessorId == pair.Second.ProcessorId && actual.ProcessorVersion == pair.Second.ProcessorVersion &&
            actual.ParserVersion == pair.Second.ParserVersion &&
            actual.ExpressionSemanticsVersion == pair.Second.ExpressionSemanticsVersion &&
            actual.Functions is { } used && used.All(pair.Second.Functions.Contains)) &&
        steps.SelectMany(step => step.Functions).ToHashSet().SetEquals(calculation.Config.Steps.SelectMany(step => step.Functions));

    private static WorkflowFormulaTrace Project(string nodeId, WorkflowProcessingConfigSnapshot snapshot) =>
        new(nodeId, new(snapshot.Spectrum.Name, snapshot.Spectrum.Type, snapshot.Spectrum.Unit,
                snapshot.Spectrum.Source.NodeId, snapshot.Spectrum.Source.PortId),
            snapshot.SampleFields.Select(field => new FormulaTraceSampleField(field.Name, field.Type,
                DisplayUnit(field.Unit), "sampleRow", field.Name)).ToArray(),
            snapshot.Steps.Select(step => new FormulaTraceEquation(step.Name, step.Expression,
                DisplayUnit(step.Unit), step.RegisterResult)).ToArray(),
            snapshot.FormulaRevision, snapshot.FormatVersion, snapshot.NumericPolicy,
            new(snapshot.ProcessorId, snapshot.ProcessorVersion, snapshot.ParserVersion,
                snapshot.ExpressionSemanticsVersion, snapshot.Functions.Select(function =>
                    new FormulaTraceFunction(function.Name, function.Arity, function.Version)).ToArray()));

    private static string? DisplayUnit(string? unit) => string.IsNullOrEmpty(unit) ? null : unit;

    private static IResult NotFound(string code, string message) => Results.NotFound(new ApiErrorResponse(code, message));

    private static IResult ResultNotFound() => NotFound("WorkflowRegisteredStepNotFound", "未找到已登记的处理步骤。");

    private static IResult MissingEvidence() => Results.Conflict(new ApiErrorResponse(
        "WorkflowFormulaTraceEvidenceUnavailable", "缺少匹配的冻结公式、计算输入或执行证据，无法提供处理节点追溯。"));
}

internal record WorkflowFormulaTrace(string NodeId, FormulaTraceSpectrum Spectrum,
    IReadOnlyList<FormulaTraceSampleField> SampleFields, IReadOnlyList<FormulaTraceEquation> Steps,
    string FormulaRevision, int FormatVersion, string NumericPolicy, FormulaTraceVersion FrozenVersion);

internal sealed record WorkflowExecutionFormulaTrace(string NodeId, FormulaTraceSpectrum Spectrum,
    IReadOnlyList<FormulaTraceSampleField> SampleFields, IReadOnlyList<FormulaTraceEquation> Steps,
    string FormulaRevision, int FormatVersion, string NumericPolicy, FormulaTraceVersion FrozenVersion, string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FormulaTraceActualInput>? ActualInputs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FormulaTraceVersion>? ExecutedVersions)
    : WorkflowFormulaTrace(NodeId, Spectrum, SampleFields, Steps, FormulaRevision, FormatVersion, NumericPolicy, FrozenVersion)
{
    public WorkflowExecutionFormulaTrace(WorkflowFormulaTrace trace, string status,
        IReadOnlyList<FormulaTraceActualInput>? actualInputs = null, IReadOnlyList<FormulaTraceVersion>? executedVersions = null)
        : this(trace.NodeId, trace.Spectrum, trace.SampleFields, trace.Steps, trace.FormulaRevision, trace.FormatVersion,
            trace.NumericPolicy, trace.FrozenVersion, status, actualInputs, executedVersions) { }
}

internal sealed record FormulaTraceSpectrum(string Name, string Type, string Unit, string SourceNodeId, string SourcePortId);
internal sealed record FormulaTraceSampleField(string Name, string Type, string? Unit, string Source, string FieldName);
internal sealed record FormulaTraceEquation(string Name, string Expression, string? Unit, bool RegisterResult);
internal sealed record FormulaTraceVersion(string ProcessorId, string ProcessorVersion, string ParserVersion,
    string ExpressionSemanticsVersion, IReadOnlyList<FormulaTraceFunction> Functions);
internal sealed record FormulaTraceFunction(string Name, int Arity, string Version);
internal sealed record FormulaTraceActualInput(string Name, string? Unit, double Value);
