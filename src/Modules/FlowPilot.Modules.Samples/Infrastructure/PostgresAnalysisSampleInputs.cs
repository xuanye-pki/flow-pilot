using System.Data.Common;
using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Samples.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Samples.Infrastructure;

internal sealed class PostgresAnalysisSampleInputs(string connectionString, string schema) : IAnalysisSampleInputs
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _table = QuoteSchema(schema) + ".confirmed_sample_inputs";

    public async Task<ConfirmedAnalysisSampleInput?> ReadAsync(Guid analysisScopeId, DbTransaction? transaction, CancellationToken ct)
    {
        await using var ownedConnection = transaction is null ? new NpgsqlConnection(connectionString) : null;
        var connection = ownedConnection ?? transaction!.Connection!;
        var row = await connection.QuerySingleOrDefaultAsync<InputRow>(new CommandDefinition($"""
            SELECT row_id AS RowId, wait_id AS WaitId, response_key AS ResponseKey,
                input_revision_id AS InputRevisionId, fields::text AS Fields
            FROM {_table} WHERE run_id = @AnalysisScopeId;
            """, new { AnalysisScopeId = analysisScopeId }, transaction, cancellationToken: ct));
        return row is null ? null : new(analysisScopeId, row.RowId, row.WaitId, row.ResponseKey, row.InputRevisionId,
            JsonSerializer.Deserialize<AnalysisSampleValue[]>(row.Fields, JsonOptions)!);
    }

    public async Task<bool> TryAddAsync(ConfirmedAnalysisSampleInput input, DbTransaction transaction, CancellationToken ct) =>
        await transaction.Connection!.ExecuteAsync(new CommandDefinition($"""
            INSERT INTO {_table} (run_id, row_id, wait_id, response_key, input_revision_id, fields)
            VALUES (@AnalysisScopeId, @RowId, @WaitId, @ResponseKey, @InputRevisionId, CAST(@Fields AS jsonb))
            ON CONFLICT DO NOTHING;
            """, new
        {
            input.AnalysisScopeId, input.RowId, input.WaitId, input.ResponseKey, input.InputRevisionId,
            Fields = JsonSerializer.Serialize(input.Fields, JsonOptions),
        }, transaction, cancellationToken: ct)) == 1;

    private static string QuoteSchema(string schema)
    {
        using var builder = new NpgsqlCommandBuilder();
        return builder.QuoteIdentifier(schema);
    }

    private sealed record InputRow(Guid RowId, Guid WaitId, Guid ResponseKey, Guid InputRevisionId, string Fields);
}
