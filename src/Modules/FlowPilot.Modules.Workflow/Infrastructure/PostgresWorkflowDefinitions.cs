using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure;

internal sealed class PostgresWorkflowDefinitions(
    string connectionString,
    IWorkflowDependencyLookup dependencies) : IWorkflowDefinitions, IWorkflowRevisions
{
    private const string RevisionColumns = """
        revision_id AS RevisionId, definition_id AS DefinitionId, revision_number AS RevisionNumber,
        draft_version AS DraftVersion, published_at_utc AS PublishedAtUtc
        """;
    private const string PlanColumn = ", execution_plan::text AS ExecutionPlan";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<WorkflowDraft> GetDraftAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var initial = ChiantiWorkflow.InitialDraft;
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO definition_drafts (definition_id, version, definition, positions)
            VALUES (@DefinitionId, @Version, CAST(@Definition AS jsonb), CAST(@Positions AS jsonb))
            ON CONFLICT (definition_id) DO NOTHING;
            """, new
        {
            initial.Definition.DefinitionId,
            initial.Version,
            Definition = JsonSerializer.Serialize(initial.Definition, JsonOptions),
            Positions = JsonSerializer.Serialize(initial.Positions, JsonOptions),
        }, cancellationToken: ct));

        var row = await connection.QuerySingleAsync<DraftRow>(new CommandDefinition("""
            SELECT version AS Version, definition::text AS Definition, positions::text AS Positions
            FROM definition_drafts WHERE definition_id = @DefinitionId;
            """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        var latest = await GetLatestSummaryAsync(connection, ct);
        return new(row.Version, Deserialize<WorkflowDefinition>(row.Definition),
            Deserialize<Dictionary<string, WorkflowPosition>>(row.Positions), latest);
    }

    public async Task<WorkflowDraftResult> SaveDraftAsync(SaveWorkflowDraft request, CancellationToken ct = default)
    {
        var issues = WorkflowDefinitionRules.CheckDraft(request);
        if (issues.Count > 0)
        {
            return new(Issues: issues);
        }

        var definition = WorkflowFormulas.Normalize(request.Definition);
        await using var connection = new NpgsqlConnection(connectionString);
        var version = await connection.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            UPDATE definition_drafts
            SET version = version + 1, definition = CAST(@Definition AS jsonb), positions = CAST(@Positions AS jsonb)
            WHERE definition_id = @DefinitionId AND version = @ExpectedVersion
            RETURNING version;
            """, new
        {
            ChiantiWorkflow.DefinitionId,
            request.ExpectedVersion,
            Definition = JsonSerializer.Serialize(definition, JsonOptions),
            Positions = JsonSerializer.Serialize(request.Positions, JsonOptions),
        }, cancellationToken: ct));

        if (version is null)
        {
            var current = await connection.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
                SELECT version FROM definition_drafts WHERE definition_id = @DefinitionId;
                """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
            return new(CurrentVersion: current ?? ChiantiWorkflow.InitialDraft.Version);
        }

        var latest = await GetLatestSummaryAsync(connection, ct);
        return new(Draft: new(version.Value, definition, request.Positions, latest));
    }

    public async Task<IReadOnlyList<WorkflowIssue>> ValidateAsync(WorkflowDefinition definition, CancellationToken ct = default) =>
        (await WorkflowDefinitionRules.CompileAsync(definition, dependencies, ct)).Issues;

    public async Task<WorkflowPublicationResult> PublishAsync(long expectedVersion, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var draft = await connection.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition("""
            SELECT version AS Version, definition::text AS Definition
            FROM definition_drafts WHERE definition_id = @DefinitionId FOR UPDATE;
            """, new { ChiantiWorkflow.DefinitionId }, transaction, cancellationToken: ct));
        var existing = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId AND draft_version = @ExpectedVersion;
                """, new { ChiantiWorkflow.DefinitionId, ExpectedVersion = expectedVersion }, transaction, cancellationToken: ct));
        if (existing is not null)
        {
            return new(Revision: ToRevision(existing));
        }

        if (draft is null || draft.Version != expectedVersion)
        {
            return new(CurrentVersion: draft?.Version ?? ChiantiWorkflow.InitialDraft.Version);
        }

        var definition = Deserialize<WorkflowDefinition>(draft.Definition);
        var (plan, issues) = await WorkflowDefinitionRules.CompileAsync(definition, dependencies, ct);
        if (plan is null)
        {
            return new(Issues: issues.Count > 0 ? issues : definition.Nodes
                .Where(n => n.TypeId == ChiantiWorkflow.Processing && !n.Config.TryGetProperty("configId", out _))
                .Select(n => new WorkflowIssue("InlinePublicationUnavailable", "内联方程暂不支持发布。", n.Id)).ToArray());
        }

        var revisionId = Guid.NewGuid();
        var row = await connection.QuerySingleAsync<RevisionRow>(new CommandDefinition("""
            INSERT INTO definition_revisions
                (revision_id, definition_id, revision_number, draft_version, execution_plan)
            SELECT @RevisionId, @DefinitionId, COALESCE(MAX(revision_number), 0) + 1, @DraftVersion,
                CAST(@ExecutionPlan AS jsonb)
            FROM definition_revisions WHERE definition_id = @DefinitionId
            RETURNING
            """ + " " + RevisionColumns + PlanColumn + ";", new
        {
            RevisionId = revisionId,
            ChiantiWorkflow.DefinitionId,
            DraftVersion = expectedVersion,
            ExecutionPlan = JsonSerializer.Serialize(plan, JsonOptions),
        }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return new(Revision: ToRevision(row));
    }

    public async Task<WorkflowRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId AND revision_id = @RevisionId;
                """, new { ChiantiWorkflow.DefinitionId, RevisionId = revisionId }, cancellationToken: ct));
        return row is null ? null : ToRevision(row);
    }

    public async Task<WorkflowRevision?> GetLatestRevisionAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC LIMIT 1;
                """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        return row is null ? null : ToRevision(row);
    }

    public async Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC;
                """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        return rows.Select(ToSummary).ToArray();
    }

    private static async Task<WorkflowRevisionSummary?> GetLatestSummaryAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var row = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC LIMIT 1;
                """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        return row is null ? null : ToSummary(row);
    }

    private static WorkflowRevisionSummary ToSummary(RevisionRow row) =>
        new(row.RevisionId, row.DefinitionId, row.RevisionNumber, row.DraftVersion, new DateTimeOffset(row.PublishedAtUtc));

    private static WorkflowRevision ToRevision(RevisionRow row) =>
        new(row.RevisionId, row.DefinitionId, row.RevisionNumber, row.DraftVersion, new DateTimeOffset(row.PublishedAtUtc),
            Deserialize<WorkflowExecutionPlan>(row.ExecutionPlan));

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new InvalidDataException($"Missing stored {typeof(T).Name}.");

    private sealed class DraftRow
    {
        public long Version { get; init; }
        public string Definition { get; init; } = "";
        public string Positions { get; init; } = "";
    }

    private sealed class RevisionRow
    {
        public Guid RevisionId { get; init; }
        public string DefinitionId { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public DateTime PublishedAtUtc { get; init; }
        public string ExecutionPlan { get; init; } = "";
    }
}
