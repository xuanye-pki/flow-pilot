using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server.Integration;
using Microsoft.AspNetCore.Mvc;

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

    private static async Task<IResult> GetRevisionAsync(
        Guid revisionId,
        string nodeId,
        [FromServices] IWorkflowFormulaTraceQueries traceQueries,
        CancellationToken ct) =>
        MapResult(await traceQueries.GetRevisionTraceAsync(revisionId, nodeId, ct));

    private static async Task<IResult> GetRunAsync(
        Guid runId,
        string nodeId,
        [FromServices] IWorkflowFormulaTraceQueries traceQueries,
        [FromServices] IScientificCalculations calculations,
        [FromServices] ICalculationEvidenceVerifier evidenceVerifier,
        CancellationToken ct) =>
        MapResult(await traceQueries.GetRunTraceAsync(
            runId,
            nodeId,
            new CalculationEvidenceReader(calculations, evidenceVerifier),
            ct));

    private static async Task<IResult> GetResultAsync(
        Guid runId,
        Guid calculationId,
        int stepNumber,
        [FromServices] IWorkflowFormulaTraceQueries traceQueries,
        [FromServices] IScientificCalculations calculations,
        [FromServices] ICalculationEvidenceVerifier evidenceVerifier,
        CancellationToken ct) =>
        MapResult(await traceQueries.GetRegisteredResultTraceAsync(
            runId,
            calculationId,
            stepNumber,
            new CalculationEvidenceReader(calculations, evidenceVerifier),
            ct));

    private static IResult MapResult(WorkflowFormulaTraceResult result) => result.Status switch
    {
        WorkflowFormulaTraceStatus.Ok when result.ExecutionTrace is { } execution =>
            Results.Ok(ToExecutionDto(execution)),
        WorkflowFormulaTraceStatus.Ok when result.Trace is { } trace =>
            Results.Ok(ToTraceDto(trace)),
        WorkflowFormulaTraceStatus.RevisionNotFound =>
            NotFound("WorkflowRevisionNotFound", "未找到已发布修订。"),
        WorkflowFormulaTraceStatus.RunNotFound =>
            NotFound("WorkflowRunNotFound", "未找到工作流运行。"),
        WorkflowFormulaTraceStatus.ProcessingNodeNotFound =>
            NotFound("WorkflowProcessingNodeNotFound", "未找到处理节点。"),
        WorkflowFormulaTraceStatus.RegisteredStepNotFound =>
            NotFound("WorkflowRegisteredStepNotFound", "未找到已登记的处理步骤。"),
        WorkflowFormulaTraceStatus.MissingEvidence =>
            Results.Conflict(new ApiErrorResponse(
                "WorkflowFormulaTraceEvidenceUnavailable",
                "缺少匹配的冻结公式、计算输入或执行证据，无法提供处理节点追溯。")),
        _ => throw new InvalidOperationException($"Unexpected formula trace status '{result.Status}'."),
    };

    private static WorkflowFormulaTrace ToTraceDto(WorkflowFormulaTraceData data) =>
        new(
            data.NodeId,
            new(data.Spectrum.Name, data.Spectrum.Type, data.Spectrum.Unit,
                data.Spectrum.SourceNodeId, data.Spectrum.SourcePortId),
            data.SampleFields.Select(f => new FormulaTraceSampleField(f.Name, f.Type, f.Unit, f.Source, f.FieldName)).ToArray(),
            data.Steps.Select(s => new FormulaTraceEquation(s.Name, s.Expression, s.Unit, s.RegisterResult)).ToArray(),
            data.FormulaRevision,
            data.FormatVersion,
            data.NumericPolicy,
            ToVersionDto(data.FrozenVersion),
            data.MethodBinding);

    private static WorkflowExecutionFormulaTrace ToExecutionDto(WorkflowExecutionFormulaTraceData data) =>
        new(
            ToTraceDto(data.Trace),
            data.Status,
            data.ActualInputs?.Select(i => new FormulaTraceActualInput(i.Name, i.Unit, i.Value)).ToArray(),
            data.ExecutedVersions?.Select(ToVersionDto).ToArray());

    private static FormulaTraceVersion ToVersionDto(WorkflowFormulaTraceVersion version) =>
        new(
            version.ProcessorId,
            version.ProcessorVersion,
            version.ParserVersion,
            version.ExpressionSemanticsVersion,
            version.Functions.Select(f => new FormulaTraceFunction(f.Name, f.Arity, f.Version)).ToArray());

    private static IResult NotFound(string code, string message) =>
        Results.NotFound(new ApiErrorResponse(code, message));

    private sealed class CalculationEvidenceReader(
        IScientificCalculations calculations,
        ICalculationEvidenceVerifier evidenceVerifier) : IWorkflowCalculationEvidenceReader
    {
        public async Task<WorkflowCalculationEvidence?> FindWorkflowCalculationAsync(
            Guid runId,
            string nodeId,
            WorkflowProcessingConfigSnapshot expectedSnapshot,
            CancellationToken ct = default)
        {
            var calculation = await calculations.FindWorkflowCalculationAsync(runId, nodeId, ct);
            if (calculation is null)
            {
                return null;
            }

            var expectedConfig = WorkflowFormulaAdapter.MapSnapshot(expectedSnapshot);
            var configMatches = JsonSerializer.Serialize(calculation.Config) == JsonSerializer.Serialize(expectedConfig);
            var sampleInput = calculation.Input.SampleInput is { } input
                ? new WorkflowCalculationSampleInputEvidence(
                    input.AnalysisScopeId,
                    input.RowId,
                    input.InputRevisionId,
                    input.Fields is null
                        ? null!
                        : input.Fields.Select(f => f is null ? null! : new WorkflowCalculationSampleFieldValue(f.Name, f.Unit, f.Value)).ToArray())
                : null;
            var provenance = calculation.Provenance;
            var executedVersions = provenance?.Steps.Select(step => new WorkflowFormulaTraceVersion(
                step.ProcessorId,
                step.ProcessorVersion,
                step.ParserVersion,
                step.ExpressionSemanticsVersion,
                step.Functions.Select(f => new WorkflowFormulaTraceFunction(f.Name, f.Arity, f.Version)).ToArray())).ToArray();

            return new WorkflowCalculationEvidence(
                calculation.CalculationId,
                calculation.Workflow?.RunId,
                calculation.Workflow?.CalculationNodeId,
                calculation.Status,
                configMatches,
                sampleInput,
                provenance is not null,
                provenance is not null && evidenceVerifier.MatchesVersionBasis(calculation, provenance),
                executedVersions);
        }
    }
}

internal record WorkflowFormulaTrace(string NodeId, FormulaTraceSpectrum Spectrum,
    IReadOnlyList<FormulaTraceSampleField> SampleFields, IReadOnlyList<FormulaTraceEquation> Steps,
    string FormulaRevision, int FormatVersion, string NumericPolicy, FormulaTraceVersion FrozenVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkflowProcessingMethodBinding? MethodBinding = null);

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
            trace.NumericPolicy, trace.FrozenVersion, status, actualInputs, executedVersions)
    {
        MethodBinding = trace.MethodBinding;
    }
}

internal sealed record FormulaTraceSpectrum(string Name, string Type, string Unit, string SourceNodeId, string SourcePortId);
internal sealed record FormulaTraceSampleField(string Name, string Type, string? Unit, string Source, string FieldName);
internal sealed record FormulaTraceEquation(string Name, string Expression, string? Unit, bool RegisterResult);
internal sealed record FormulaTraceVersion(string ProcessorId, string ProcessorVersion, string ParserVersion,
    string ExpressionSemanticsVersion, IReadOnlyList<FormulaTraceFunction> Functions);
internal sealed record FormulaTraceFunction(string Name, int Arity, string Version);
internal sealed record FormulaTraceActualInput(string Name, string? Unit, double Value);
