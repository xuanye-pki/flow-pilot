using Dapper;
using FlowPilot.Modules.Samples.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Samples.Infrastructure;

internal sealed class PostgresChiantiSamples(string connectionString) : IChiantiSamples
{
    public async Task<ChiantiSample> CreateAsync(string number, string name, CancellationToken ct)
    {
        var sample = new ChiantiSample(Guid.NewGuid(), number, name);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO samples.chianti_samples (sample_id, number, name) VALUES (@SampleId, @Number, @Name)",
            sample, cancellationToken: ct));
        return sample;
    }

    public async Task<ChiantiSample?> FindAsync(Guid id, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await connection.QuerySingleOrDefaultAsync<ChiantiSample>(new CommandDefinition(
            "SELECT sample_id AS SampleId, number, name FROM samples.chianti_samples WHERE sample_id = @Id",
            new { Id = id }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<ChiantiSample>> ListAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return (await connection.QueryAsync<ChiantiSample>(new CommandDefinition(
            "SELECT sample_id AS SampleId, number, name FROM samples.chianti_samples ORDER BY number, name, sample_id",
            cancellationToken: ct))).AsList();
    }
}
