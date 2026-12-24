using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    private const string LifecycleEventColumns = """
        event_id AS EventId,
        method_id AS MethodId,
        action AS Action,
        from_status AS FromStatus,
        to_status AS ToStatus,
        from_version AS FromVersion,
        to_version AS ToVersion,
        draft_version AS DraftVersion,
        revision_id AS RevisionId,
        actor_name AS ActorName,
        auth_mode AS AuthMode,
        reason AS Reason,
        request_id AS RequestId,
        created_at_utc AS CreatedAtUtc
        """;

    public async Task<MethodLifecycleTransitionResult> TransitionLifecycleAsync(
        Guid methodId,
        MethodLifecycleTransitionRequest request,
        CancellationToken ct = default,
        string? authenticatedActorName = null,
        MethodVerifiedPrincipal? principal = null)
    {
        var (action, actorName, reason, authMode, issues) =
            MethodLifecycle.ValidateTransitionRequest(request, authenticatedActorName, principal);
        if (issues.Count > 0)
        {
            return new(Issues: issues);
        }

        byte[]? requestDigest = request.RequestId is null
            ? null
            : CommandDigest(JsonSerializer.SerializeToElement(new
            {
                methodId,
                action,
                request.ExpectedMethodVersion,
                request.ExpectedDraftVersion,
                actorName,
                authMode,
                issuer = principal?.Issuer,
                subject = principal?.Subject,
                reason,
            }, JsonOptions));

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        if (request.RequestId is { } reqId)
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                SELECT pg_advisory_xact_lock(hashtextextended('methods.lifecycle:' || CAST(@RequestId AS text), 0));
                """, new { RequestId = reqId }, transaction, cancellationToken: ct));

            var existingEvent = await connection.QuerySingleOrDefaultAsync<LifecycleEventRow>(new CommandDefinition($"""
                SELECT {LifecycleEventColumns}, request_digest AS RequestDigest
                FROM method_approvals
                WHERE request_id = @RequestId;
                """, new { RequestId = reqId }, transaction, cancellationToken: ct));

            if (existingEvent is not null)
            {
                if (existingEvent.MethodId != methodId ||
                    existingEvent.RequestDigest is null ||
                    requestDigest is null ||
                    !requestDigest.AsSpan().SequenceEqual(existingEvent.RequestDigest))
                {
                    await transaction.RollbackAsync(ct);
                    return new(RequestConflict: true);
                }

                var replayedRow = await ReadMethodRowAsync(connection, methodId, ct, transaction);
                if (replayedRow is null)
                {
                    await transaction.RollbackAsync(ct);
                    return new(NotFound: true);
                }

                var replayedRevisions = await ListMethodRevisionSummariesAsync(connection, transaction, methodId, ct);
                await transaction.CommitAsync(ct);
                return new(
                    Method: ToDetail(replayedRow, replayedRevisions),
                    Event: ToLifecycleEvent(existingEvent));
            }
        }

        var lockedId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT method_id FROM methods WHERE method_id = @MethodId FOR UPDATE;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct));
        var methodRow = lockedId is null ? null : await ReadMethodRowAsync(connection, methodId, ct, transaction);

        if (methodRow is null)
        {
            await transaction.RollbackAsync(ct);
            return new(NotFound: true);
        }

        if (methodRow.ArchivedAtUtc is not null)
        {
            await transaction.RollbackAsync(ct);
            return new(Archived: true);
        }

        if (methodRow.MethodVersion != request.ExpectedMethodVersion ||
            methodRow.DraftVersion != request.ExpectedDraftVersion)
        {
            var revisions = await ListMethodRevisionSummariesAsync(connection, transaction, methodId, ct);
            await transaction.CommitAsync(ct);
            return new(CurrentMethod: ToDetail(methodRow, revisions), VersionConflict: true);
        }

        var currentLifecycle = new MethodLifecycle(methodRow.LifecycleStatus, methodRow.MethodVersion);
        var nextLifecycle = currentLifecycle.Transition(action);
        if (nextLifecycle is null)
        {
            var revisions = await ListMethodRevisionSummariesAsync(connection, transaction, methodId, ct);
            await transaction.CommitAsync(ct);
            return new(CurrentMethod: ToDetail(methodRow, revisions), InvalidTransition: true);
        }

        var updatedRow = await connection.QuerySingleAsync<MethodRow>(new CommandDefinition($"""
            UPDATE method_heads
            SET lifecycle_status = @ToStatus,
                method_version = @ToVersion,
                updated_at_utc = NOW(),
                updated_by = @ActorName
            WHERE method_id = @MethodId
            RETURNING {MethodColumns};
            """, new
        {
            MethodId = methodId,
            ToStatus = nextLifecycle.Status,
            ToVersion = nextLifecycle.Version,
            ActorName = actorName,
        }, transaction, cancellationToken: ct));

        Guid? revisionId = methodRow.LatestPublishedRevisionId is { } latestRevisionId &&
                           methodRow.LatestPublishedDraftVersion == methodRow.DraftVersion
            ? latestRevisionId
            : null;

        var insertedEvent = await connection.QuerySingleAsync<LifecycleEventRow>(new CommandDefinition($"""
            UPDATE methods SET approvals = approvals || jsonb_build_object(
                'event_id', @EventId, 'action', @Action, 'from_status', @FromStatus, 'to_status', @ToStatus,
                'from_version', @FromVersion, 'to_version', @ToVersion, 'draft_version', @DraftVersion,
                'revision_id', CAST(@RevisionId AS uuid), 'actor_name', @ActorName,
                'actor_issuer', CAST(@ActorIssuer AS text), 'actor_subject', CAST(@ActorSubject AS text),
                'auth_mode', @AuthMode, 'reason', @Reason, 'request_id', CAST(@RequestId AS uuid),
                'request_digest', CAST(@RequestDigest AS bytea), 'created_at_utc', now())
            WHERE method_id = @MethodId;
            SELECT {LifecycleEventColumns}, request_digest AS RequestDigest
            FROM method_approvals WHERE method_id = @MethodId AND event_id = @EventId;
            """, new
        {
            EventId = Guid.NewGuid(),
            MethodId = methodId,
            Action = action,
            FromStatus = currentLifecycle.Status,
            ToStatus = nextLifecycle.Status,
            FromVersion = currentLifecycle.Version,
            ToVersion = nextLifecycle.Version,
            DraftVersion = methodRow.DraftVersion,
            RevisionId = revisionId,
            ActorName = actorName,
            ActorIssuer = principal?.Issuer,
            ActorSubject = principal?.Subject,
            AuthMode = authMode,
            Reason = reason,
            request.RequestId,
            RequestDigest = requestDigest,
        }, transaction, cancellationToken: ct));

        var updatedRevisions = await ListMethodRevisionSummariesAsync(connection, transaction, methodId, ct);
        await transaction.CommitAsync(ct);
        return new(
            Method: ToDetail(updatedRow, updatedRevisions),
            Event: ToLifecycleEvent(insertedEvent));
    }

    public async Task<IReadOnlyList<MethodLifecycleEvent>?> ListLifecycleEventsAsync(Guid methodId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var exists = await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_heads WHERE method_id = @MethodId);
            """, new { MethodId = methodId }, cancellationToken: ct));
        if (!exists)
        {
            return null;
        }

        var rows = await connection.QueryAsync<LifecycleEventRow>(new CommandDefinition($"""
            SELECT {LifecycleEventColumns}, request_digest AS RequestDigest
            FROM method_approvals
            WHERE method_id = @MethodId
            ORDER BY created_at_utc DESC, event_id DESC;
            """, new { MethodId = methodId }, cancellationToken: ct));

        return rows.Select(ToLifecycleEvent).ToArray();
    }

    private static MethodLifecycleEvent ToLifecycleEvent(LifecycleEventRow row) =>
        new(
            EventId: row.EventId,
            MethodId: row.MethodId,
            Action: row.Action,
            FromStatus: row.FromStatus,
            ToStatus: row.ToStatus,
            FromVersion: row.FromVersion,
            ToVersion: row.ToVersion,
            DraftVersion: row.DraftVersion,
            RevisionId: row.RevisionId,
            ActorName: row.ActorName,
            AuthMode: row.AuthMode,
            Reason: row.Reason,
            RequestId: row.RequestId,
            CreatedAtUtc: ToUtcOffset(row.CreatedAtUtc));

    private sealed class LifecycleEventRow
    {
        public Guid EventId { get; init; }
        public Guid MethodId { get; init; }
        public string Action { get; init; } = "";
        public string FromStatus { get; init; } = "";
        public string ToStatus { get; init; } = "";
        public int FromVersion { get; init; }
        public int ToVersion { get; init; }
        public long DraftVersion { get; init; }
        public Guid? RevisionId { get; init; }
        public string ActorName { get; init; } = "";
        public string AuthMode { get; init; } = "";
        public string Reason { get; init; } = "";
        public Guid? RequestId { get; init; }
        public byte[]? RequestDigest { get; init; }
        public DateTime CreatedAtUtc { get; init; }
    }
}
