using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Measurement.Application.Ports;
using FlowPilot.Modules.Measurement.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Measurement.Infrastructure.Persistence;

internal sealed class PostgresMeasurementAcquisitionRepository(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction) : IMeasurementAcquisitionRepository
{
    public async Task<AcquisitionRequestRow?> LockRequestByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<MeasurementRowMappings.RequestRow>(
            new CommandDefinition(
                """
                SELECT request_id AS RequestId,
                       idempotency_key AS IdempotencyKey,
                       instrument_id AS InstrumentId,
                       sample_label AS SampleLabel,
                       method_snapshot_json::text AS MethodSnapshotJson,
                       state AS State,
                       version AS Version
                FROM measurement.acquisition_requests
                WHERE idempotency_key = @IdempotencyKey
                FOR UPDATE;
                """,
                new { IdempotencyKey = idempotencyKey },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);

        return row is null
            ? null
            : new AcquisitionRequestRow(
                row.RequestId,
                row.IdempotencyKey,
                row.InstrumentId,
                row.SampleLabel,
                row.MethodSnapshotJson,
                row.State,
                row.Version);
    }

    public async Task<AcquisitionRecord?> GetByIdAsync(
        Guid acquisitionId,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<MeasurementRowMappings.AcquisitionRow>(
            new CommandDefinition(
                $"""
                SELECT {MeasurementRowMappings.AcquisitionColumns}
                FROM measurement.acquisitions
                WHERE acquisition_id = @AcquisitionId;
                """,
                new { AcquisitionId = acquisitionId },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);

        return row is null ? null : MeasurementRowMappings.MapAcquisition(row);
    }

    public async Task<AcquisitionRecord?> GetByRequestIdAsync(
        Guid requestId,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<MeasurementRowMappings.AcquisitionRow>(
            new CommandDefinition(
                $"""
                SELECT {MeasurementRowMappings.AcquisitionColumns}
                FROM measurement.acquisitions
                WHERE request_id = @RequestId;
                """,
                new { RequestId = requestId },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);

        return row is null ? null : MeasurementRowMappings.MapAcquisition(row);
    }

    public async Task InsertRequestAsync(
        NewAcquisitionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            await connection.ExecuteAsync(
                new CommandDefinition(
                    """
                    INSERT INTO measurement.acquisition_requests
                        (request_id, idempotency_key, instrument_id, sample_label, method_snapshot_json, state, version)
                    VALUES
                        (@RequestId, @IdempotencyKey, @InstrumentId, @SampleLabel, @MethodSnapshotJson::jsonb, 'Accepted', 1);
                    """,
                    new
                    {
                        request.RequestId,
                        request.IdempotencyKey,
                        request.InstrumentId,
                        request.SampleLabel,
                        request.MethodSnapshotJson,
                    },
                    transaction,
                    cancellationToken: ct)).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DuplicateAcquisitionRequestException(request.IdempotencyKey, ex);
        }
    }

    public async Task InsertAcquisitionAsync(
        NewAcquisition acquisition,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(acquisition);

        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO measurement.acquisitions
                    (acquisition_id, request_id, instrument_id, operation_id, sample_label, method_snapshot_json,
                     coverage_state, received_point_count, expected_point_count, artifact_id, state, failure_reason, version,
                     method_id, method_revision_id, method_revision_number, measurement_mode, result_unit, device_evidence_json)
                VALUES
                    (@AcquisitionId, @RequestId, @InstrumentId, NULL, @SampleLabel, @MethodSnapshotJson::jsonb,
                     'None', 0, @ExpectedPointCount, NULL, 'Accepted', NULL, 1,
                     @MethodId, @MethodRevisionId, @MethodRevisionNumber, @MeasurementMode, @ResultUnit, NULL);
                """,
                new
                {
                    acquisition.AcquisitionId,
                    acquisition.RequestId,
                    acquisition.InstrumentId,
                    acquisition.SampleLabel,
                    acquisition.MethodSnapshotJson,
                    acquisition.ExpectedPointCount,
                    acquisition.MethodId,
                    acquisition.MethodRevisionId,
                    acquisition.MethodRevisionNumber,
                    acquisition.MeasurementMode,
                    acquisition.ResultUnit,
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task MarkArmedAsync(
        Guid requestId,
        Guid acquisitionId,
        Guid operationId,
        CancellationToken ct = default)
    {
        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE measurement.acquisition_requests
                SET state = 'Armed', version = version + 1, updated_at_utc = now()
                WHERE request_id = @RequestId;

                UPDATE measurement.acquisitions
                SET operation_id = @OperationId, state = 'Armed', version = version + 1, updated_at_utc = now()
                WHERE acquisition_id = @AcquisitionId;
                """,
                new { RequestId = requestId, AcquisitionId = acquisitionId, OperationId = operationId },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task<int> UpdateDeviceEvidenceAsync(
        Guid acquisitionId,
        long expectedVersion,
        OpticalVerificationEvidence deviceEvidence,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(deviceEvidence);
        var evidenceJson = JsonSerializer.Serialize(deviceEvidence, MeasurementRowMappings.JsonOptions);

        return await connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE measurement.acquisitions
                SET device_evidence_json = @DeviceEvidenceJson::jsonb,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE acquisition_id = @AcquisitionId
                  AND version = @Version;
                """,
                new
                {
                    AcquisitionId = acquisitionId,
                    DeviceEvidenceJson = evidenceJson,
                    Version = expectedVersion,
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task UpdateProgressAsync(
        Guid acquisitionId,
        long expectedVersion,
        int receivedPointCount,
        SpectrumCoverageState coverage,
        CancellationToken ct = default)
    {
        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE measurement.acquisitions
                SET received_point_count = @ReceivedPointCount,
                    coverage_state = @CoverageState,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE acquisition_id = @AcquisitionId
                  AND version = @Version;
                """,
                new
                {
                    AcquisitionId = acquisitionId,
                    ReceivedPointCount = receivedPointCount,
                    CoverageState = coverage.ToString(),
                    Version = expectedVersion,
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task TransitionStateAsync(
        Guid acquisitionId,
        long expectedVersion,
        AcquisitionState targetState,
        CancellationToken ct = default)
    {
        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE measurement.acquisitions
                SET state = @TargetState,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE acquisition_id = @AcquisitionId
                  AND version = @Version;
                """,
                new
                {
                    AcquisitionId = acquisitionId,
                    TargetState = targetState.ToString(),
                    Version = expectedVersion,
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task<bool> SettleAsync(
        Guid requestId,
        Guid acquisitionId,
        long expectedVersion,
        AcquisitionState finalState,
        SpectrumCoverageState coverage,
        int receivedPointCount,
        Guid? artifactId,
        string? failureReason,
        CancellationToken ct = default)
    {
        // Preserve acquisition_requests -> acquisitions lock order to match LockRequestByIdempotencyKeyAsync
        // and MarkArmedAsync and avoid deadlocks. Callers must roll back the transaction when this returns false
        // so the request update is undone atomically.
        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE measurement.acquisition_requests
                SET state = @FinalState, version = version + 1, updated_at_utc = now()
                WHERE request_id = @RequestId;
                """,
                new
                {
                    RequestId = requestId,
                    FinalState = finalState.ToString(),
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);

        var acquisitionRows = await connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE measurement.acquisitions
                SET state = @FinalState,
                    coverage_state = @CoverageState,
                    received_point_count = @ReceivedPointCount,
                    artifact_id = @ArtifactId,
                    failure_reason = @FailureReason,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE acquisition_id = @AcquisitionId
                  AND version = @Version;
                """,
                new
                {
                    AcquisitionId = acquisitionId,
                    FinalState = finalState.ToString(),
                    CoverageState = coverage.ToString(),
                    ReceivedPointCount = receivedPointCount,
                    ArtifactId = artifactId,
                    FailureReason = failureReason,
                    Version = expectedVersion,
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);

        return acquisitionRows > 0;
    }
}
