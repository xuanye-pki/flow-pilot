using Dapper;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure.Persistence;

internal sealed class PostgresMethodReceiptRepository(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction) : IMethodReceiptRepository
{
    public async Task<MethodCreateReceiptRecord?> ReadCreateReceiptAsync(
        Guid requestId,
        MethodVerifiedPrincipal? principal,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.CreationReceiptRow>(new CommandDefinition("""
            SELECT create_response::text AS ResponseJson, create_request::text AS RequestJson, create_request_digest AS Digest
            FROM method_create_receipts
            WHERE create_request_id = @RequestId
              AND create_issuer IS NOT DISTINCT FROM @Issuer AND create_subject IS NOT DISTINCT FROM @Subject
              AND (create_issuer IS NOT NULL OR create_request->>'actor' IS NULL);
            """, new { RequestId = requestId, Issuer = principal?.Issuer, Subject = principal?.Subject },
            transaction, cancellationToken: ct)).ConfigureAwait(false);
        return row is null ? null : new(row.ResponseJson, row.RequestJson, row.Digest);
    }

    public Task<bool> HasConflictingCreateReceiptAsync(
        Guid requestId,
        bool isLegacy,
        CancellationToken ct = default) =>
        connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_create_receipts
                WHERE create_request_id = @RequestId AND (
                    (create_issuer IS NULL) <> @Legacy
                    OR (create_issuer IS NULL AND create_request->>'actor' IS NOT NULL)
                ));
            """, new { RequestId = requestId, Legacy = isLegacy }, transaction, cancellationToken: ct));

    public Task InsertCreateReceiptAsync(
        Guid requestId,
        string requestJson,
        string responseJson,
        MethodVerifiedPrincipal? principal,
        byte[]? digest,
        CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_create_receipts (create_request_id, create_request, create_response, create_issuer, create_subject, create_request_digest)
            VALUES (@RequestId, CAST(@RequestJson AS jsonb), CAST(@ResponseJson AS jsonb), @Issuer, @Subject, @Digest);
            """, new
        {
            RequestId = requestId,
            RequestJson = requestJson,
            ResponseJson = responseJson,
            Issuer = principal?.Issuer,
            Subject = principal?.Subject,
            Digest = digest,
        }, transaction, cancellationToken: ct));

    public async Task<MethodPublishReceiptRecord?> ReadPublishReceiptAsync(
        Guid requestId,
        string actorKey,
        MethodVerifiedPrincipal? principal,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.PublishReceiptRow>(new CommandDefinition("""
            SELECT method_id AS MethodId, draft_version AS DraftVersion, revision_id AS RevisionId,
                   expected_library_version AS ExpectedLibraryVersion, request_digest AS Digest
            FROM method_publish_receipts
            WHERE request_id = @RequestId AND actor_key = @ActorKey
              AND issuer IS NOT DISTINCT FROM @Issuer AND subject IS NOT DISTINCT FROM @Subject;
            """, new { RequestId = requestId, ActorKey = actorKey, Issuer = principal?.Issuer, Subject = principal?.Subject },
            transaction, cancellationToken: ct)).ConfigureAwait(false);
        return row is null ? null : new(row.MethodId, row.DraftVersion, row.RevisionId, row.ExpectedLibraryVersion, row.Digest);
    }

    public Task<bool> HasConflictingPublishReceiptAsync(
        Guid requestId,
        bool isLegacy,
        string anonymousActorKey,
        CancellationToken ct = default) =>
        connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_publish_receipts
                WHERE request_id = @RequestId AND (
                    (issuer IS NULL) <> @Legacy OR (issuer IS NULL AND actor_key <> @AnonymousKey)
                ));
            """, new { RequestId = requestId, Legacy = isLegacy, AnonymousKey = anonymousActorKey },
            transaction, cancellationToken: ct));

    public Task InsertPublishReceiptAsync(
        string actorKey,
        Guid requestId,
        long? expectedLibraryVersion,
        Guid methodId,
        long draftVersion,
        Guid revisionId,
        MethodVerifiedPrincipal? principal,
        byte[]? digest,
        CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_publish_receipts (actor_key, request_id, expected_library_version, method_id, draft_version, revision_id, issuer, subject, request_digest)
            VALUES (@ActorKey, @RequestId, @ExpectedLibraryVersion, @MethodId, @DraftVersion, @RevisionId, @Issuer, @Subject, @Digest);
            """, new
        {
            ActorKey = actorKey,
            RequestId = requestId,
            expectedLibraryVersion,
            MethodId = methodId,
            DraftVersion = draftVersion,
            RevisionId = revisionId,
            Issuer = principal?.Issuer,
            Subject = principal?.Subject,
            Digest = digest,
        }, transaction, cancellationToken: ct));

    public async Task<MethodLifecycleEventRecord?> ReadLifecycleEventByRequestIdAsync(
        Guid requestId,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.LifecycleEventRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.LifecycleEventColumns}, request_digest AS RequestDigest
            FROM method_approvals
            WHERE request_id = @RequestId;
            """, new { RequestId = requestId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return row is null ? null : new(MethodRowMappings.ToLifecycleEvent(row), row.RequestDigest);
    }
}
