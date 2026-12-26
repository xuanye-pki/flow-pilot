using Dapper;
using FlowPilot.Modules.Measurement.Application.Ports;
using FlowPilot.Modules.Measurement.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Measurement.Infrastructure.Persistence;

internal sealed class PostgresMeasurementReadQueries : IMeasurementReadQueries
{
    private readonly string _connectionString;

    public PostgresMeasurementReadQueries(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task<AcquisitionRecord?> GetByIdAsync(
        Guid acquisitionId,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        var row = await conn.QuerySingleOrDefaultAsync<MeasurementRowMappings.AcquisitionRow>(
            new CommandDefinition(
                $"""
                SELECT {MeasurementRowMappings.AcquisitionColumns}
                FROM measurement.acquisitions
                WHERE acquisition_id = @AcquisitionId;
                """,
                new { AcquisitionId = acquisitionId },
                cancellationToken: ct)).ConfigureAwait(false);

        return row is null ? null : MeasurementRowMappings.MapAcquisition(row);
    }

    public async Task<AcquisitionRecord?> GetByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        var row = await conn.QuerySingleOrDefaultAsync<MeasurementRowMappings.AcquisitionRow>(
            new CommandDefinition(
                """
                SELECT a.acquisition_id AS AcquisitionId,
                       a.request_id AS RequestId,
                       a.instrument_id AS InstrumentId,
                       a.operation_id AS OperationId,
                       a.sample_label AS SampleLabel,
                       a.method_snapshot_json::text AS MethodSnapshotJson,
                       a.coverage_state AS CoverageState,
                       a.received_point_count AS ReceivedPointCount,
                       a.expected_point_count AS ExpectedPointCount,
                       a.artifact_id AS ArtifactId,
                       a.state AS State,
                       a.failure_reason AS FailureReason,
                       a.version AS Version,
                       a.created_at_utc AS CreatedAtUtc,
                       a.updated_at_utc AS UpdatedAtUtc,
                       a.method_id AS MethodId,
                       a.method_revision_id AS MethodRevisionId,
                       a.method_revision_number AS MethodRevisionNumber,
                       a.measurement_mode AS MeasurementMode,
                       a.result_unit AS ResultUnit,
                       a.device_evidence_json::text AS DeviceEvidenceJson
                FROM measurement.acquisitions a
                JOIN measurement.acquisition_requests r ON r.request_id = a.request_id
                WHERE r.idempotency_key = @IdempotencyKey;
                """,
                new { IdempotencyKey = idempotencyKey },
                cancellationToken: ct)).ConfigureAwait(false);

        return row is null ? null : MeasurementRowMappings.MapAcquisition(row);
    }

    public async Task<AcquisitionListResult> ListAsync(
        int limit,
        int offset,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        var total = await conn.ExecuteScalarAsync<int>(
            new CommandDefinition("SELECT COUNT(*) FROM measurement.acquisitions;", cancellationToken: ct)).ConfigureAwait(false);

        var rows = await conn.QueryAsync<MeasurementRowMappings.AcquisitionRow>(
            new CommandDefinition(
                $"""
                SELECT {MeasurementRowMappings.AcquisitionColumns}
                FROM measurement.acquisitions
                ORDER BY created_at_utc DESC, acquisition_id DESC
                LIMIT @Limit OFFSET @Offset;
                """,
                new { Limit = limit, Offset = offset },
                cancellationToken: ct)).ConfigureAwait(false);

        return new AcquisitionListResult(rows.Select(MeasurementRowMappings.MapAcquisition).ToArray(), total);
    }

    public async Task<IReadOnlyDictionary<Guid, AcquisitionRecord>> GetByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        var rows = await conn.QueryAsync<MeasurementRowMappings.AcquisitionRow>(
            new CommandDefinition(
                $"""
                SELECT {MeasurementRowMappings.AcquisitionColumns}
                FROM measurement.acquisitions
                WHERE operation_id = ANY(@OperationIds);
                """,
                new { OperationIds = operationIds },
                cancellationToken: ct)).ConfigureAwait(false);

        var result = new Dictionary<Guid, AcquisitionRecord>();
        foreach (var row in rows)
        {
            if (row.OperationId is { } opId)
            {
                result[opId] = MeasurementRowMappings.MapAcquisition(row);
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<AcquisitionRecord>> ListPendingAsync(
        int limit,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        var rows = await conn.QueryAsync<MeasurementRowMappings.AcquisitionRow>(
            new CommandDefinition(
                $"""
                SELECT {MeasurementRowMappings.AcquisitionColumns}
                FROM measurement.acquisitions
                WHERE state IN ('Armed', 'Running', 'Completing')
                ORDER BY updated_at_utc ASC
                LIMIT @Limit;
                """,
                new { Limit = limit },
                cancellationToken: ct)).ConfigureAwait(false);

        return rows.Select(MeasurementRowMappings.MapAcquisition).ToArray();
    }

    public async Task<int> CountNonTerminalAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        return await conn.ExecuteScalarAsync<int>(
            new CommandDefinition(
                """
                SELECT COUNT(*)::int
                FROM measurement.acquisitions
                WHERE state IN ('Accepted', 'Armed', 'Running', 'Completing');
                """,
                cancellationToken: ct)).ConfigureAwait(false);
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        return conn;
    }
}
