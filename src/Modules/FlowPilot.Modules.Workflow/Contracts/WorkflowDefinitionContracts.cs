using System.Text.Json;

namespace FlowPilot.Modules.Workflow.Contracts;

public sealed record WorkflowDefinition(
    int SchemaVersion,
    string DefinitionId,
    string Title,
    IReadOnlyList<WorkflowNode> Nodes,
    IReadOnlyList<WorkflowEdge> Edges,
    IReadOnlyList<WorkflowBinding> Bindings);

public sealed record WorkflowNode(string Id, string Title, string TypeId, string TypeVersion, JsonElement Config);
public sealed record WorkflowEdge(string Id, string Source, string Target);
public sealed record WorkflowPortReference(string NodeId, string PortId);
public sealed record WorkflowBinding(WorkflowPortReference From, WorkflowPortReference To);
public sealed record WorkflowPosition(double X, double Y);
public sealed record WorkflowIssue(string Code, string Message, string? NodeId = null, string? EdgeId = null, WorkflowBinding? Binding = null);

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
    WorkflowExecutionPlan Plan);

public sealed record WorkflowRevisionSummary(
    Guid RevisionId,
    string DefinitionId,
    int RevisionNumber,
    long DraftVersion,
    DateTimeOffset PublishedAtUtc);

public sealed record WorkflowExecutionPlan(
    string Title,
    IReadOnlyList<WorkflowPlanStep> Steps,
    IReadOnlyList<WorkflowBinding> Bindings);

public sealed record WorkflowPlanStep(
    string Id,
    string Title,
    string TypeId,
    string TypeVersion,
    WorkflowManualConfirmation? ManualConfirmation = null,
    WorkflowScan? Scan = null,
    WorkflowColourIntensity? ColourIntensity = null);

public sealed record WorkflowManualConfirmation(string Instruction);
public sealed record WorkflowScan(double StartNm, double EndNm, double IntervalNm, int SpeedCode);
public sealed record WorkflowColourIntensity(double PathlengthMm);

public interface IWorkflowDefinitions
{
    Task<WorkflowDraft> GetDraftAsync(CancellationToken ct = default);
    Task<WorkflowDraftResult> SaveDraftAsync(SaveWorkflowDraft request, CancellationToken ct = default);
    IReadOnlyList<WorkflowIssue> Validate(WorkflowDefinition definition);
    Task<WorkflowPublicationResult> PublishAsync(long expectedVersion, CancellationToken ct = default);
}

public interface IWorkflowRevisions
{
    Task<WorkflowRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default);
    Task<WorkflowRevision?> GetLatestRevisionAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(CancellationToken ct = default);
}
