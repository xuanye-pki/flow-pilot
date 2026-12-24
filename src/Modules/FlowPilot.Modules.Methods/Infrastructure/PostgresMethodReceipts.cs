using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    private const string VerifiedActorKey = "verified";
    private const string AnonymousActorKey = "anonymous";

    public async Task<WavelengthScanMethodDetail?> ReadCreateReceiptAsync(
        Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var receipt = await ReadCreationReceiptAsync(connection, null, requestId, principal, ct);
        return receipt is null ? null : ProjectDecimalWire(Deserialize<WavelengthScanMethodDetail>(receipt.ResponseJson));
    }

    public async Task<WavelengthScanMethodRevision?> ReadPublishReceiptAsync(
        Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var receipt = await ReadPublicationReceiptAsync(connection, null, requestId, VerifiedActorKey, principal, ct);
        return receipt is null ? null : await ReadReceiptRevisionAsync(connection, null, receipt.RevisionId, ct);
    }

    private static Task<CreationReceipt?> ReadCreationReceiptAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        Guid requestId, MethodVerifiedPrincipal? principal, CancellationToken ct) =>
        connection.QuerySingleOrDefaultAsync<CreationReceipt>(new CommandDefinition("""
            SELECT create_response::text AS ResponseJson, create_request::text AS RequestJson, create_request_digest AS Digest
            FROM method_create_receipts
            WHERE create_request_id = @RequestId
              AND create_issuer IS NOT DISTINCT FROM @Issuer AND create_subject IS NOT DISTINCT FROM @Subject
              AND (create_issuer IS NOT NULL OR create_request->>'actor' IS NULL);
            """, new { RequestId = requestId, Issuer = principal?.Issuer, Subject = principal?.Subject }, transaction, cancellationToken: ct));

    private static Task<PublishReceipt?> ReadPublicationReceiptAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        Guid requestId, string actorKey, MethodVerifiedPrincipal? principal, CancellationToken ct) =>
        connection.QuerySingleOrDefaultAsync<PublishReceipt>(new CommandDefinition("""
            SELECT method_id AS MethodId, draft_version AS DraftVersion, revision_id AS RevisionId, expected_library_version AS ExpectedLibraryVersion, request_digest AS Digest
            FROM method_publish_receipts
            WHERE request_id = @RequestId AND actor_key = @ActorKey
              AND issuer IS NOT DISTINCT FROM @Issuer AND subject IS NOT DISTINCT FROM @Subject;
            """, new { RequestId = requestId, ActorKey = actorKey, Issuer = principal?.Issuer, Subject = principal?.Subject },
            transaction, cancellationToken: ct));

    private static async Task<WavelengthScanMethodRevision> ReadReceiptRevisionAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        Guid revisionId, CancellationToken ct) => ToRevision(await connection.QuerySingleAsync<RevisionRow>(new CommandDefinition($"""
            SELECT {RevisionFullColumns} FROM method_revisions WHERE revision_id = @RevisionId;
            """, new { RevisionId = revisionId }, transaction, cancellationToken: ct)));

    private static Task RecordPublishReceiptAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string actorKey, Guid requestId, long? expectedLibraryVersion, RevisionRow revision, MethodVerifiedPrincipal? principal, byte[]? digest, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_publish_receipts (actor_key, request_id, expected_library_version, method_id, draft_version, revision_id, issuer, subject, request_digest)
            VALUES (@ActorKey, @RequestId, @ExpectedLibraryVersion, @MethodId, @DraftVersion, @RevisionId, @Issuer, @Subject, @Digest);
            """, new { ActorKey = actorKey, RequestId = requestId, expectedLibraryVersion, revision.MethodId, revision.DraftVersion, revision.RevisionId,
                         Issuer = principal?.Issuer, Subject = principal?.Subject, Digest = digest },
            transaction, cancellationToken: ct));

    // Dictionary/object key order and JSON numeric spelling are not different commands. Array order and raw input strings are.
    private static byte[] CommandDigest(JsonElement candidate)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
            WriteCanonical(writer, candidate);
        return SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var child in value.EnumerateArray())
                    WriteCanonical(writer, child);
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number when value.TryGetDecimal(out var number):
                writer.WriteRawValue(number.ToString("G29", CultureInfo.InvariantCulture));
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private sealed record PublishReceipt(Guid MethodId, long DraftVersion, Guid RevisionId, long? ExpectedLibraryVersion, byte[]? Digest);
    private sealed record CreationReceipt(string ResponseJson, string RequestJson, byte[]? Digest);
}
