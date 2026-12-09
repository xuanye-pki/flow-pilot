using System.Security.Cryptography;
using Dapper;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using Npgsql;

namespace FlowPilot.Modules.ScientificData.Infrastructure.Storage;

internal sealed class PostgresCalculationArtifactStorage(string connectionString) : ICalculationArtifactStorage
{
    private const string FormatId = "flowpilot.calculation-result+json/v1";

    public async Task<(CalculationArtifact Artifact, byte[] Content)?> ReadAsync(Guid calculationId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadAsync(connection, calculationId, null, ct);
        return row is null ? null : (ToArtifact(row), row.Content);
    }

    public async Task<CalculationArtifact> CommitAsync(Guid calculationId, byte[] content, CancellationToken ct)
    {
        var hash = Hash(content);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("SET LOCAL synchronous_commit = on;", transaction: tx, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO calculation_artifacts (calculation_id, artifact_id, format_id, content_sha256, content)
            VALUES (@CalculationId, @ArtifactId, @FormatId, @Hash, @Content) ON CONFLICT (calculation_id) DO NOTHING;
            """, new { CalculationId = calculationId, ArtifactId = Guid.NewGuid(), FormatId, Hash = hash, Content = content },
            tx, cancellationToken: ct));
        var committed = await ReadAsync(connection, calculationId, tx, ct)
            ?? throw new InvalidDataException("The committed calculation artifact could not be read.");
        if (FormatId != committed.FormatId || !content.AsSpan().SequenceEqual(committed.Content))
        {
            throw new InvalidDataException("The calculation already has a different formal artifact.");
        }

        var receipt = ToArtifact(committed);
        await tx.CommitAsync(ct);
        return receipt;
    }

    private static async Task<ArtifactRow?> ReadAsync(NpgsqlConnection connection, Guid calculationId,
        NpgsqlTransaction? transaction, CancellationToken ct) =>
        await connection.QuerySingleOrDefaultAsync<ArtifactRow>(new CommandDefinition("""
            SELECT artifact_id AS ArtifactId, format_id AS FormatId, content_sha256 AS ContentSha256, content AS Content
            FROM calculation_artifacts WHERE calculation_id = @CalculationId;
            """, new { CalculationId = calculationId }, transaction, cancellationToken: ct));

    private static CalculationArtifact ToArtifact(ArtifactRow row) => Hash(row.Content) == row.ContentSha256
        ? new(row.ArtifactId, row.FormatId, row.ContentSha256, row.Content.LongLength)
        : throw new InvalidDataException("The calculation artifact failed content verification.");

    private static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private sealed record ArtifactRow(Guid ArtifactId, string FormatId, string ContentSha256, byte[] Content);
}
