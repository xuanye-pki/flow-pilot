namespace FlowPilot.Modules.Workflow.Contracts;

public enum WorkflowFormulaTraceStatus
{
    Ok,
    RevisionNotFound,
    RunNotFound,
    ProcessingNodeNotFound,
    RegisteredStepNotFound,
    MissingEvidence,
}

public sealed record WorkflowFormulaTraceSpectrum(
    string Name,
    string Type,
    string Unit,
    string SourceNodeId,
    string SourcePortId);

public sealed record WorkflowFormulaTraceSampleField(
    string Name,
    string Type,
    string? Unit,
    string Source,
    string FieldName);

public sealed record WorkflowFormulaTraceEquation(
    string Name,
    string Expression,
    string? Unit,
    bool RegisterResult);

public sealed record WorkflowFormulaTraceFunction(
    string Name,
    int Arity,
    string Version);

public sealed record WorkflowFormulaTraceVersion(
    string ProcessorId,
    string ProcessorVersion,
    string ParserVersion,
    string ExpressionSemanticsVersion,
    IReadOnlyList<WorkflowFormulaTraceFunction> Functions);

public sealed record WorkflowFormulaTraceActualInput(
    string Name,
    string? Unit,
    double Value);

public sealed record WorkflowFormulaTraceData(
    string NodeId,
    WorkflowFormulaTraceSpectrum Spectrum,
    IReadOnlyList<WorkflowFormulaTraceSampleField> SampleFields,
    IReadOnlyList<WorkflowFormulaTraceEquation> Steps,
    string FormulaRevision,
    int FormatVersion,
    string NumericPolicy,
    WorkflowFormulaTraceVersion FrozenVersion,
    WorkflowProcessingMethodBinding? MethodBinding = null);

public sealed record WorkflowExecutionFormulaTraceData(
    WorkflowFormulaTraceData Trace,
    string Status,
    IReadOnlyList<WorkflowFormulaTraceActualInput>? ActualInputs = null,
    IReadOnlyList<WorkflowFormulaTraceVersion>? ExecutedVersions = null);

public sealed record WorkflowFormulaTraceResult(
    WorkflowFormulaTraceStatus Status,
    WorkflowFormulaTraceData? Trace = null,
    WorkflowExecutionFormulaTraceData? ExecutionTrace = null);

public sealed record WorkflowCalculationSampleFieldValue(
    string Name,
    string? Unit,
    double Value);

public sealed record WorkflowCalculationSampleInputEvidence(
    Guid AnalysisScopeId,
    Guid RowId,
    Guid InputRevisionId,
    IReadOnlyList<WorkflowCalculationSampleFieldValue> Fields);

public sealed record WorkflowCalculationEvidence(
    Guid CalculationId,
    Guid? OriginRunId,
    string? OriginCalculationNodeId,
    string Status,
    bool ConfigMatchesExpectedSnapshot,
    WorkflowCalculationSampleInputEvidence? SampleInput,
    bool HasProvenance,
    bool VersionBasisMatches,
    IReadOnlyList<WorkflowFormulaTraceVersion>? ExecutedVersions);

public interface IWorkflowCalculationEvidenceReader
{
    Task<WorkflowCalculationEvidence?> FindWorkflowCalculationAsync(
        Guid runId,
        string nodeId,
        WorkflowProcessingConfigSnapshot expectedSnapshot,
        CancellationToken ct = default);
}

public interface IWorkflowFormulaTraceQueries
{
    Task<WorkflowFormulaTraceResult> GetRevisionTraceAsync(
        Guid revisionId,
        string nodeId,
        CancellationToken ct = default);

    Task<WorkflowFormulaTraceResult> GetRunTraceAsync(
        Guid runId,
        string nodeId,
        IWorkflowCalculationEvidenceReader calculationEvidence,
        CancellationToken ct = default);

    Task<WorkflowFormulaTraceResult> GetRegisteredResultTraceAsync(
        Guid runId,
        Guid calculationId,
        int stepNumber,
        IWorkflowCalculationEvidenceReader calculationEvidence,
        CancellationToken ct = default);
}
