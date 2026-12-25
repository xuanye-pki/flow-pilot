using System.Text.Json;
using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Infrastructure.Persistence;

internal static class WorkflowRowMappings
{
    public const string RevisionColumns = """
        revision_id AS RevisionId, definition_id AS DefinitionId, revision_number AS RevisionNumber,
        draft_version AS DraftVersion, published_at_utc AS PublishedAtUtc, published_by AS PublishedBy
        """;

    public const string PlanColumn = ", execution_plan::text AS ExecutionPlan";

    public const string RunColumns = """
        r.run_id AS RunId, v.definition_id AS DefinitionId, r.sample_id AS SampleId, r.sample_name AS SampleName,
        r.status AS Status, r.started_at_utc AS StartedAtUtc, v.revision_number AS RevisionNumber
        """;

    public const string RunDetailExtraColumns = """
        , r.revision_id AS RevisionId, r.current_node_id AS CurrentNodeId, r.preparation_wait_id AS WaitId,
          r.sample_row_id AS SampleRowId,
          r.preparation_response_key AS ResponseKey, r.preparation_operator_name AS OperatorName,
          r.preparation_confirmed_at_utc AS ConfirmedAtUtc, v.draft_version AS DraftVersion,
          v.published_at_utc AS PublishedAtUtc, v.published_by AS PublishedBy, v.execution_plan::text AS ExecutionPlan,
          r.scan_execution::text AS ScanExecution, r.scan_executions::text AS ScanExecutions,
          r.result_execution::text AS ResultExecution, r.calculation_executions::text AS CalculationExecutions,
          r.registration_execution::text AS RegistrationExecution
        """;

    public const string FromWorkflowRuns = """
        FROM runs r JOIN definition_revisions v ON r.revision_id = v.revision_id
        WHERE v.definition_id = @DefinitionId
        """;

    public const string WaitQuery = """
        SELECT w.wait_id AS WaitId, w.run_id AS RunId, w.node_id AS NodeId, w.node_title AS NodeTitle,
               w.role AS Role, w.instruction AS Instruction, w.response_key AS ResponseKey,
               w.operator_name AS OperatorName, w.confirmed_at_utc AS ConfirmedAtUtc, w.next_node_id AS NextNodeId
        FROM run_waits w
        WHERE w.run_id = @RunId
        """;

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new InvalidDataException($"Missing stored {typeof(T).Name}.");

    public static WorkflowRevisionSummary ToSummary(RevisionRow row)
    {
        _ = WorkflowStoredFormat.ReadPlan(row.ExecutionPlan);
        return new(row.RevisionId, row.DefinitionId, row.RevisionNumber, row.DraftVersion,
            new DateTimeOffset(row.PublishedAtUtc), row.PublishedBy);
    }

    public static WorkflowRevision ToRevision(RevisionRow row) =>
        new(row.RevisionId, row.DefinitionId, row.RevisionNumber, row.DraftVersion, new DateTimeOffset(row.PublishedAtUtc),
            WorkflowStoredFormat.ReadPlan(row.ExecutionPlan), row.PublishedBy);

    public static WorkflowStoredDraft ToStoredDraft(DraftRow row)
    {
        WorkflowStoredFormat.CheckDraftVersion(row.FormatVersion);
        return new(
            row.Version,
            row.FormatVersion,
            Deserialize<WorkflowDefinition>(row.Definition),
            Deserialize<Dictionary<string, WorkflowPosition>>(row.Positions));
    }

    public static WorkflowStoredWait ToStoredWait(WaitRow row) =>
        new(row.WaitId, row.RunId, row.NodeId, row.NodeTitle, row.Role, row.Instruction,
            row.ResponseKey, row.OperatorName, row.ConfirmedAtUtc, row.NextNodeId);

    public static WorkflowStoredRun ToStoredRun(RunRow row, IReadOnlyList<WaitRow> waits)
    {
        var plan = WorkflowStoredFormat.ReadPlan(row.ExecutionPlan);
        return new(
            row.RunId,
            row.DefinitionId,
            row.SampleId,
            row.SampleName,
            row.Status,
            row.StartedAtUtc,
            row.RevisionId,
            row.RevisionNumber,
            row.DraftVersion,
            row.PublishedAtUtc,
            row.PublishedBy,
            plan,
            row.CurrentNodeId,
            row.SampleRowId,
            waits.Select(ToStoredWait).ToArray(),
            ReadScans(row),
            row.ResultExecution is null ? null : Deserialize<WorkflowResultExecution>(row.ResultExecution),
            ReadCalculations(row),
            ReadRegistration(row));
    }

    public static WorkflowScanExecution[] ReadScans(RunRow row)
    {
        if (!string.IsNullOrWhiteSpace(row.ScanExecutions))
        {
            var list = JsonSerializer.Deserialize<WorkflowScanExecution[]>(row.ScanExecutions, JsonOptions);
            if (list is { Length: > 0 })
            {
                return list;
            }
        }

        if (row.ScanExecution is not null)
        {
            var single = JsonSerializer.Deserialize<WorkflowScanExecution>(row.ScanExecution, JsonOptions);
            if (single is not null)
            {
                return [single];
            }
        }

        return [];
    }

    public static WorkflowCalculationExecution[] ReadCalculations(RunRow row) =>
        string.IsNullOrWhiteSpace(row.CalculationExecutions)
            ? []
            : JsonSerializer.Deserialize<WorkflowCalculationExecution[]>(row.CalculationExecutions, JsonOptions) ?? [];

    public static WorkflowRegistrationExecution? ReadRegistration(RunRow row) =>
        string.IsNullOrWhiteSpace(row.RegistrationExecution)
            ? null
            : JsonSerializer.Deserialize<WorkflowRegistrationExecution>(row.RegistrationExecution, JsonOptions);

    internal sealed class DraftRow
    {
        public long Version { get; init; }
        public int? FormatVersion { get; init; }
        public string Definition { get; init; } = "";
        public string Positions { get; init; } = "";
    }

    internal sealed class RevisionRow
    {
        public Guid RevisionId { get; init; }
        public string DefinitionId { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public DateTime PublishedAtUtc { get; init; }
        public string? PublishedBy { get; init; }
        public string ExecutionPlan { get; init; } = "";
    }

    internal sealed class RunRow
    {
        public Guid RunId { get; init; }
        public string DefinitionId { get; init; } = "";
        public Guid SampleId { get; init; }
        public string SampleName { get; init; } = "";
        public string Status { get; init; } = "";
        public DateTime StartedAtUtc { get; init; }
        public Guid RevisionId { get; init; }
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public DateTime PublishedAtUtc { get; init; }
        public string ExecutionPlan { get; init; } = "";
        public string? PublishedBy { get; init; }
        public string? ScanExecution { get; init; }
        public string ScanExecutions { get; init; } = "[]";
        public string? ResultExecution { get; init; }
        public string CalculationExecutions { get; init; } = "[]";
        public string? RegistrationExecution { get; init; }
        public string CurrentNodeId { get; init; } = "";
        public Guid? SampleRowId { get; init; }
        public Guid? WaitId { get; init; }
        public Guid? ResponseKey { get; init; }
        public string? OperatorName { get; init; }
        public DateTime? ConfirmedAtUtc { get; init; }
    }

    internal sealed class WaitRow
    {
        public Guid WaitId { get; init; }
        public Guid RunId { get; init; }
        public string NodeId { get; init; } = "";
        public string NodeTitle { get; init; } = "";
        public string Role { get; init; } = "";
        public string Instruction { get; init; } = "";
        public Guid? ResponseKey { get; init; }
        public string? OperatorName { get; init; }
        public DateTime? ConfirmedAtUtc { get; init; }
        public string? NextNodeId { get; init; }
    }
}
