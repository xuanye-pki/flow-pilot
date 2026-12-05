using Dapper;
using FlowPilot.Modules.Samples.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Samples.Infrastructure;

internal sealed class PostgresSamples(string connectionString) : ISamples
{
    public async Task<SampleRecord> CreateAsync(string name, CancellationToken ct = default)
    {
        var sample = new SampleRecord(Guid.NewGuid(), name);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO samples (sample_id, name) VALUES (@SampleId, @Name);
            """, sample, cancellationToken: ct));
        return sample;
    }

    public async Task<SampleRecord?> GetAsync(Guid sampleId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await connection.QuerySingleOrDefaultAsync<SampleRecord>(new CommandDefinition("""
            SELECT sample_id AS SampleId, name AS Name
            FROM samples WHERE sample_id = @SampleId;
            """, new { SampleId = sampleId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<SampleRecord>> ListAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<SampleRecord>(new CommandDefinition("""
            SELECT sample_id AS SampleId, name AS Name
            FROM samples ORDER BY created_at_utc DESC, sample_id;
            """, cancellationToken: ct));
        return rows.AsList();
    }
}
