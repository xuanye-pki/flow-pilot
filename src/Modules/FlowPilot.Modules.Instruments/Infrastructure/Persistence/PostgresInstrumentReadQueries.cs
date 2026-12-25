using Dapper;
using FlowPilot.Modules.Instruments.Application.Ports;
using FlowPilot.Modules.Instruments.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Instruments.Infrastructure.Persistence;

internal sealed class PostgresInstrumentReadQueries : IInstrumentReadQueries
{
    private readonly string _connectionString;

    public PostgresInstrumentReadQueries(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await PostgresInstrumentRuntimeRepository
            .LoadRuntimeSnapshotAsync(conn, tx: null, instrumentId, forUpdate: false, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<InstrumentOperationRecord?> GetOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await conn.QuerySingleOrDefaultAsync<InstrumentRowMappings.OperationRow>(
            new CommandDefinition(
                $"""
                SELECT {InstrumentRowMappings.OperationColumns}
                FROM instruments.instrument_operations
                WHERE operation_id = @OperationId;
                """,
                new { OperationId = operationId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : InstrumentRowMappings.MapOperation(row);
    }

    public async Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await conn.QueryAsync<InstrumentRowMappings.OperationRow>(
            new CommandDefinition(
                """
                SELECT o.operation_id AS OperationId,
                       o.instrument_id AS InstrumentId,
                       o.device_command_id AS DeviceCommandId,
                       o.action_type AS ActionType,
                       o.action_version AS ActionVersion,
                       o.semantic_digest AS SemanticDigest,
                       o.authority_epoch AS AuthorityEpoch,
                       o.host_generation AS HostGeneration,
                       o.connection_generation AS ConnectionGeneration,
                       o.connection_session_id AS ConnectionSessionId,
                       o.access_session_id AS AccessSessionId,
                       o.state AS State,
                       o.status_detail AS StatusDetail,
                       o.version AS Version,
                       o.created_at_utc AS CreatedAtUtc,
                       o.updated_at_utc AS UpdatedAtUtc,
                       o.requires_recovery_confirmation AS RequiresRecoveryConfirmation
                FROM instruments.instrument_operations o
                WHERE o.instrument_id = @InstrumentId
                  AND (o.state = 'Unknown' OR o.requires_recovery_confirmation = true)
                  AND NOT EXISTS (
                      SELECT 1
                      FROM instruments.technical_confirmation_operations tco
                      WHERE tco.operation_id = o.operation_id
                  )
                ORDER BY o.created_at_utc DESC;
                """,
                new { InstrumentId = instrumentId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(InstrumentRowMappings.MapOperation).ToArray();
    }

    public async Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await conn.QuerySingleOrDefaultAsync<InstrumentRowMappings.TechnicalConfirmationRow>(
            new CommandDefinition(
                """
                SELECT confirmation_id AS ConfirmationId,
                       instrument_id AS InstrumentId,
                       operator_name AS OperatorName,
                       reason AS Reason,
                       expected_runtime_version AS ExpectedRuntimeVersion,
                       resulting_runtime_version AS ResultingRuntimeVersion,
                       confirmed_at_utc AS ConfirmedAtUtc
                FROM instruments.technical_confirmations
                WHERE instrument_id = @InstrumentId
                ORDER BY confirmed_at_utc DESC
                LIMIT 1;
                """,
                new { InstrumentId = instrumentId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null
            ? null
            : new TechnicalConfirmationSummary(
                row.ConfirmationId,
                row.InstrumentId,
                row.OperatorName,
                row.Reason,
                row.ExpectedRuntimeVersion,
                row.ResultingRuntimeVersion,
                new DateTimeOffset(row.ConfirmedAtUtc, TimeSpan.Zero));
    }

    public async Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = (await conn.QueryAsync<(Guid OperationId, Guid ConfirmationId, DateTime ConfirmedAtUtc)>(
            new CommandDefinition(
                """
                SELECT DISTINCT ON (tco.operation_id)
                       tco.operation_id AS OperationId,
                       tc.confirmation_id AS ConfirmationId,
                       tc.confirmed_at_utc AS ConfirmedAtUtc
                FROM instruments.technical_confirmation_operations tco
                JOIN instruments.technical_confirmations tc ON tc.confirmation_id = tco.confirmation_id
                WHERE tco.operation_id = ANY(@OperationIds)
                ORDER BY tco.operation_id, tc.confirmed_at_utc DESC;
                """,
                new { OperationIds = operationIds.ToArray() },
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToArray();

        if (rows.Length == 0)
        {
            return new ConfirmedOperationsBackfillResult([]);
        }

        var latest = rows.OrderByDescending(r => r.ConfirmedAtUtc).First();
        return new ConfirmedOperationsBackfillResult(
            rows.Select(r => r.OperationId).ToArray(),
            latest.ConfirmationId,
            new DateTimeOffset(latest.ConfirmedAtUtc, TimeSpan.Zero));
    }

    public async Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await conn.QueryAsync<(
            Guid OperationId,
            Guid ConfirmationId,
            string InstrumentId,
            string OperatorName,
            string Reason,
            long ExpectedRuntimeVersion,
            long ResultingRuntimeVersion,
            DateTime ConfirmedAtUtc)>(
            new CommandDefinition(
                """
                SELECT DISTINCT ON (tco.operation_id)
                       tco.operation_id AS OperationId,
                       tc.confirmation_id AS ConfirmationId,
                       tc.instrument_id AS InstrumentId,
                       tc.operator_name AS OperatorName,
                       tc.reason AS Reason,
                       tc.expected_runtime_version AS ExpectedRuntimeVersion,
                       tc.resulting_runtime_version AS ResultingRuntimeVersion,
                       tc.confirmed_at_utc AS ConfirmedAtUtc
                FROM instruments.technical_confirmation_operations tco
                JOIN instruments.technical_confirmations tc ON tc.confirmation_id = tco.confirmation_id
                WHERE tco.operation_id = ANY(@OperationIds)
                ORDER BY tco.operation_id, tc.confirmed_at_utc DESC;
                """,
                new { OperationIds = operationIds.ToArray() },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        var dict = new Dictionary<Guid, TechnicalConfirmationSummary>();
        foreach (var row in rows)
        {
            dict[row.OperationId] = new TechnicalConfirmationSummary(
                row.ConfirmationId,
                row.InstrumentId,
                row.OperatorName,
                row.Reason,
                row.ExpectedRuntimeVersion,
                row.ResultingRuntimeVersion,
                new DateTimeOffset(row.ConfirmedAtUtc, TimeSpan.Zero));
        }

        return dict;
    }

    public async Task<IReadOnlyList<RegisteredInstrument>> ListInstrumentsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await conn.QueryAsync<RegisteredInstrument>(
            new CommandDefinition(
                $"""
                SELECT {InstrumentRowMappings.InstrumentColumns}
                FROM instruments.instruments
                WHERE archived_at_utc IS NULL
                ORDER BY display_name, serial_number, instrument_id;
                """,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.AsList();
    }

    public async Task<RegisteredInstrument?> FindInstrumentAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await conn.QuerySingleOrDefaultAsync<RegisteredInstrument>(
            new CommandDefinition(
                $"SELECT {InstrumentRowMappings.InstrumentColumns} FROM instruments.instruments WHERE instrument_id = @instrumentId;",
                new { instrumentId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        return conn;
    }
}
