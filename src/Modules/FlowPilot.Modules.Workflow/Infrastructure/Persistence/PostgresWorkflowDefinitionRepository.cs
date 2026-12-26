using Dapper;
using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure.Persistence;

internal sealed class PostgresWorkflowDefinitionRepository(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction) : IWorkflowDefinitionRepository
{
    public Task EnsureDraftExistsAsync(WorkflowDraft initialDraft, int formatVersion, CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO definition_drafts (definition_id, version, definition, positions, format_version)
            VALUES (@DefinitionId, @Version, CAST(@Definition AS jsonb), CAST(@Positions AS jsonb), @FormatVersion)
            ON CONFLICT (definition_id) DO NOTHING;
            """, new
        {
            initialDraft.Definition.DefinitionId,
            initialDraft.Version,
            FormatVersion = formatVersion,
            Definition = WorkflowRowMappings.Serialize(initialDraft.Definition),
            Positions = WorkflowRowMappings.Serialize(initialDraft.Positions),
        }, transaction, cancellationToken: ct));

    public async Task<WorkflowStoredDraft?> GetDraftAsync(string workflowId, bool forUpdate = false, CancellationToken ct = default)
    {
        var sql = """
            SELECT version AS Version, format_version AS FormatVersion, definition::text AS Definition, positions::text AS Positions
            FROM definition_drafts WHERE definition_id = @DefinitionId
            """ + (forUpdate ? " FOR UPDATE;" : ";");
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.DraftRow>(
            new CommandDefinition(sql, new { DefinitionId = workflowId }, transaction, cancellationToken: ct));
        return row is null ? null : WorkflowRowMappings.ToStoredDraft(row);
    }

    public Task<long?> TryUpdateDraftAsync(
        string workflowId,
        long expectedVersion,
        int formatVersion,
        WorkflowDefinition definition,
        IReadOnlyDictionary<string, WorkflowPosition> positions,
        CancellationToken ct = default) =>
        connection.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            UPDATE definition_drafts
            SET version = version + 1, definition = CAST(@Definition AS jsonb), positions = CAST(@Positions AS jsonb)
            WHERE definition_id = @DefinitionId AND version = @ExpectedVersion AND format_version = @FormatVersion
            RETURNING version;
            """, new
        {
            DefinitionId = workflowId,
            ExpectedVersion = expectedVersion,
            FormatVersion = formatVersion,
            Definition = WorkflowRowMappings.Serialize(definition),
            Positions = WorkflowRowMappings.Serialize(positions),
        }, transaction, cancellationToken: ct));

    public async Task<WorkflowRevision?> GetRevisionByDraftVersionAsync(
        string workflowId,
        long draftVersion,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.RevisionRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RevisionColumns + WorkflowRowMappings.PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId AND draft_version = @DraftVersion;
                """, new { DefinitionId = workflowId, DraftVersion = draftVersion }, transaction, cancellationToken: ct));
        return row is null ? null : WorkflowRowMappings.ToRevision(row);
    }

    public async Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(string workflowId, CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.RevisionRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RevisionColumns + WorkflowRowMappings.PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC LIMIT 1;
                """, new { DefinitionId = workflowId }, transaction, cancellationToken: ct));
        return row is null ? null : WorkflowRowMappings.ToSummary(row);
    }

    public async Task<WorkflowRevision> InsertRevisionAsync(
        Guid revisionId,
        string workflowId,
        long draftVersion,
        WorkflowExecutionPlan plan,
        string? publishedBy,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleAsync<WorkflowRowMappings.RevisionRow>(new CommandDefinition("""
            INSERT INTO definition_revisions
                (revision_id, definition_id, revision_number, draft_version, execution_plan, published_by)
            SELECT @RevisionId, @DefinitionId, COALESCE(MAX(revision_number), 0) + 1, @DraftVersion,
                CAST(@ExecutionPlan AS jsonb), @PublishedBy
            FROM definition_revisions WHERE definition_id = @DefinitionId
            RETURNING
            """ + " " + WorkflowRowMappings.RevisionColumns + WorkflowRowMappings.PlanColumn + ";", new
        {
            RevisionId = revisionId,
            DefinitionId = workflowId,
            DraftVersion = draftVersion,
            PublishedBy = publishedBy,
            ExecutionPlan = WorkflowRowMappings.Serialize(plan),
        }, transaction, cancellationToken: ct));
        return WorkflowRowMappings.ToRevision(row);
    }
}
