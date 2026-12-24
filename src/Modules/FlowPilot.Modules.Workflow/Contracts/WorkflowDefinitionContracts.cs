using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Workflow.Contracts;

public static class WorkflowNodeTypes
{
    public const string ManualConfirm = "manual.confirm";
    public const string MeasurementScan = "measurement.scan";
    public const string ProcessingScientific = "processing.scientific";
    public const string ResultRegister = "result.register";
}

public static class WorkflowStepRoles
{
    public const string Preparation = "preparation";
    public const string Review = "review";
}

public sealed record WorkflowDefinition(
    int SchemaVersion,
    string DefinitionId,
    string Title,
    IReadOnlyList<WorkflowNode> Nodes,
    IReadOnlyList<WorkflowEdge> Edges,
    IReadOnlyList<WorkflowBinding> Bindings);

public sealed record WorkflowNode(string Id, string Title, string TypeId, string TypeVersion, JsonElement Config);
public sealed record WorkflowFormula(
    IReadOnlyList<WorkflowNumericVariable> NumericVariables,
    IReadOnlyList<WorkflowEquation> Steps,
    string SpectrumName = "Spectrum");
public sealed record WorkflowNumericVariable(string Name, string Type, string? Unit = null);
public sealed record WorkflowEquation(string Name, string Expression, bool RegisterResult, string? Unit = null);
public sealed record WorkflowEdge(string Id, string Source, string Target);
public sealed record WorkflowPortReference(string NodeId, string PortId);
public sealed record WorkflowBinding(WorkflowPortReference From, WorkflowPortReference To);
public sealed record WorkflowPosition(double X, double Y);
// Steps and variable rows are one-based (spectrum first). Character offsets are zero-based UTF-16.
public sealed record WorkflowIssue(
    string Code, string Message, string? NodeId = null, string? EdgeId = null, WorkflowBinding? Binding = null,
    int? StepNumber = null, int? VariableRow = null, string? Field = null, int? Start = null, int? Length = null);

public sealed record WorkflowDraft(
    long Version,
    WorkflowDefinition Definition,
    IReadOnlyDictionary<string, WorkflowPosition> Positions,
    WorkflowRevisionSummary? LatestRevision);

public sealed record SaveWorkflowDraft(
    long ExpectedVersion,
    WorkflowDefinition Definition,
    IReadOnlyDictionary<string, WorkflowPosition> Positions);

public sealed record WorkflowDraftResult(
    WorkflowDraft? Draft = null,
    long? CurrentVersion = null,
    IReadOnlyList<WorkflowIssue>? Issues = null);

public sealed record WorkflowPublicationResult(
    WorkflowRevision? Revision = null,
    long? CurrentVersion = null,
    IReadOnlyList<WorkflowIssue>? Issues = null);

public sealed record WorkflowRevision(
    Guid RevisionId,
    string DefinitionId,
    int RevisionNumber,
    long DraftVersion,
    DateTimeOffset PublishedAtUtc,
    WorkflowExecutionPlan Plan,
    string? PublishedBy = null);

public sealed record WorkflowRevisionSummary(
    Guid RevisionId,
    string DefinitionId,
    int RevisionNumber,
    long DraftVersion,
    DateTimeOffset PublishedAtUtc,
    string? PublishedBy = null);

public sealed record WorkflowExecutionPlan(
    string Title,
    IReadOnlyList<WorkflowPlanStep> Steps,
    IReadOnlyList<WorkflowBinding> Bindings,
    int FormatVersion,
    IReadOnlyList<WorkflowNumericVariable> SampleFields);

public sealed record WorkflowPlanStep(
    string Id,
    string Title,
    string TypeId,
    string TypeVersion,
    WorkflowManualConfirmation? ManualConfirmation = null,
    WorkflowScan? Scan = null,
    WorkflowProcessing? Processing = null);

public sealed record WorkflowManualConfirmation(string Instruction, string Role = "preparation");

public sealed record WorkflowScan(
    Guid MethodRevisionId,
    Guid MethodId,
    string MethodCode,
    string MethodName,
    int MethodRevisionNumber,
    double StartNm,
    double EndNm,
    double IntervalNm,
    int SpeedCode,
    string MeasurementMode,
    string ResultUnit,
    int ExpectedPointCount);

public sealed record WorkflowProcessing(
    string ConfigId,
    string DisplayName,
    string FormulaRevision,
    string? OutputUnit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? PathlengthMm = null,
    WorkflowProcessingConfigSnapshot? ProcessingConfigSnapshot = null);

public sealed record WorkflowProcessingMethodBinding(
    string BindingMode,
    Guid MethodRevisionId,
    Guid MethodId,
    string MethodName,
    int MethodRevisionNumber,
    string InstrumentModel,
    string MethodType);

public sealed record WorkflowProcessingMethodSource(
    Guid MethodRevisionId,
    Guid MethodId,
    string MethodName,
    int MethodRevisionNumber,
    string InstrumentModel,
    string MethodType,
    WorkflowFormula Formula);

public sealed record WorkflowProcessingMethodLookupResult(
    WorkflowMethodLookupStatus Status,
    WorkflowProcessingMethodSource? Source = null,
    string? DiagnosticMessage = null);

public sealed record WorkflowProcessingConfigSnapshot(
    int FormatVersion,
    string ConfigId,
    string FormulaRevision,
    WorkflowSpectrumDeclaration Spectrum,
    IReadOnlyList<WorkflowNumericVariable> SampleFields,
    IReadOnlyList<WorkflowEquation> Steps,
    string NumericPolicy,
    string ProcessorId,
    string ProcessorVersion,
    string ParserVersion,
    string ExpressionSemanticsVersion,
    IReadOnlyList<WorkflowFunctionVersion> Functions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkflowProcessingMethodBinding? MethodBinding = null);

public sealed record WorkflowSpectrumDeclaration(string Name, string Type, string Unit, WorkflowPortReference Source);
public sealed record WorkflowFunctionVersion(string Name, int Arity, string Version);

public sealed record WorkflowFormulaAnalysis(
    IReadOnlyList<WorkflowIssue> Issues,
    string? SpectrumUnit,
    string NumericPolicy,
    string ProcessorId,
    string ProcessorVersion,
    string ParserVersion,
    string ExpressionSemanticsVersion,
    IReadOnlyList<WorkflowFunctionVersion> Functions);

public sealed class WorkflowCompatibilityException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowMethodLookupStatus>))]
public enum WorkflowMethodLookupStatus
{
    Published,
    DraftOnly,
    NotFound,
    Unavailable,
}

public sealed record WorkflowMethodLookupResult(
    WorkflowMethodLookupStatus Status,
    WorkflowScan? FrozenScan = null,
    string? DiagnosticMessage = null);

public sealed record WorkflowProcessingConfigSummary(
    string ConfigId,
    string DisplayName,
    string FormulaRevision,
    string OutputUnit,
    double ReferencePathLengthMm);

public interface IWorkflowFormulaValidator
{
    WorkflowFormulaAnalysis Analyze(string nodeId, WorkflowFormula formula, WorkflowScan? scan);
    void RequireExecutable(WorkflowProcessingConfigSnapshot snapshot);
}

public interface IWorkflowDependencyLookup
{
    Task<WorkflowMethodLookupResult> LookupMethodRevisionAsync(Guid methodRevisionId, CancellationToken ct = default);
    Task<WorkflowProcessingMethodLookupResult> LookupProcessingMethodRevisionAsync(Guid methodRevisionId, CancellationToken ct = default) =>
        Task.FromResult(new WorkflowProcessingMethodLookupResult(
            WorkflowMethodLookupStatus.NotFound, DiagnosticMessage: "未找到指定的已发布处理方法修订。"));
    Task<WorkflowProcessingConfigSummary?> LookupProcessingConfigAsync(string configId, CancellationToken ct = default);
}

public interface IWorkflowDefinitions
{
    Task<WorkflowDraft> GetDraftAsync(CancellationToken ct = default);
    Task<WorkflowDraftResult> SaveDraftAsync(SaveWorkflowDraft request, CancellationToken ct = default);
    Task<IReadOnlyList<WorkflowIssue>> ValidateAsync(WorkflowDefinition definition, CancellationToken ct = default);
    Task<WorkflowPublicationResult> PublishAsync(long expectedVersion, CancellationToken ct = default, string? publishedBy = null);
}

public sealed record WorkflowDraftMethodReference(string DefinitionId, long Version);
public sealed record WorkflowMethodReferences(
    [property: JsonRequired] Guid[] PublishedWorkflowRevisionIds,
    [property: JsonRequired] WorkflowDraftMethodReference[] Drafts);

public interface IWorkflowRevisions
{
    Task<WorkflowMethodReferences> FindMethodReferencesAsync(
        Guid methodId, Guid[] methodRevisionIds, CancellationToken ct = default);
    Task<WorkflowRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default);
    Task<WorkflowRevision?> GetLatestRevisionAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(CancellationToken ct = default);
}
