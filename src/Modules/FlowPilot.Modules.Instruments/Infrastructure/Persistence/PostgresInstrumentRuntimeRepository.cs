using System.Data.Common;
using Dapper;
using FlowPilot.Modules.Instruments.Application.Ports;
using FlowPilot.Modules.Instruments.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Instruments.Infrastructure.Persistence;

internal sealed class PostgresInstrumentRuntimeRepository(
    DbConnection connection,
    DbTransaction transaction) : IInstrumentRuntimeRepository
{
    public async Task EnsureHostAndInstrumentSeededAsync(
        string deviceHostId,
        string transportMode,
        string instrumentId,
        string model,
        string serialNumber,
        CancellationToken cancellationToken = default)
    {
        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO instruments.host_registrations (device_host_id, transport_mode, is_enabled)
                VALUES (@DeviceHostId, @TransportMode, true)
                ON CONFLICT (device_host_id) DO NOTHING;
                """,
                new { DeviceHostId = deviceHostId, TransportMode = transportMode },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO instruments.instruments
                    (instrument_id, device_host_id, protocol_model, serial_number, is_enabled)
                VALUES (@InstrumentId, @DeviceHostId, @Model, @SerialNumber, true)
                ON CONFLICT (instrument_id) DO NOTHING;
                """,
                new
                {
                    InstrumentId = instrumentId,
                    DeviceHostId = deviceHostId,
                    Model = model,
                    SerialNumber = serialNumber,
                },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public Task<InstrumentRuntimeSnapshot?> LoadRuntimeSnapshotAsync(
        string instrumentId,
        bool forUpdate,
        CancellationToken cancellationToken = default) =>
        LoadRuntimeSnapshotAsync(connection, transaction, instrumentId, forUpdate, cancellationToken);

    internal static async Task<InstrumentRuntimeSnapshot?> LoadRuntimeSnapshotAsync(
        DbConnection conn,
        DbTransaction? tx,
        string instrumentId,
        bool forUpdate,
        CancellationToken cancellationToken)
    {
        var sql = forUpdate
            ? """
              SELECT r.instrument_id AS InstrumentId,
                     i.device_host_id AS DeviceHostId,
                     r.authority_epoch AS AuthorityEpoch,
                     r.host_generation AS HostGeneration,
                     r.connection_generation AS ConnectionGeneration,
                     r.active_operation_id AS ActiveOperationId,
                     r.gate_state AS GateState,
                     r.gate_reason AS GateReason,
                     r.requires_operator_confirmation AS RequiresOperatorConfirmation,
                     r.version AS Version,
                     r.updated_at_utc AS UpdatedAtUtc
              FROM instruments.instrument_runtime r
              JOIN instruments.instruments i ON i.instrument_id = r.instrument_id
              WHERE r.instrument_id = @InstrumentId
              FOR UPDATE OF r;
              """
            : """
              SELECT r.instrument_id AS InstrumentId,
                     i.device_host_id AS DeviceHostId,
                     r.authority_epoch AS AuthorityEpoch,
                     r.host_generation AS HostGeneration,
                     r.connection_generation AS ConnectionGeneration,
                     r.active_operation_id AS ActiveOperationId,
                     r.gate_state AS GateState,
                     r.gate_reason AS GateReason,
                     r.requires_operator_confirmation AS RequiresOperatorConfirmation,
                     r.version AS Version,
                     r.updated_at_utc AS UpdatedAtUtc
              FROM instruments.instrument_runtime r
              JOIN instruments.instruments i ON i.instrument_id = r.instrument_id
              WHERE r.instrument_id = @InstrumentId;
              """;

        var row = await conn.QuerySingleOrDefaultAsync<InstrumentRowMappings.RuntimeRow>(
            new CommandDefinition(sql, new { InstrumentId = instrumentId }, tx, cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var hasUnknown = await conn.ExecuteScalarAsync<bool>(
            new CommandDefinition(
                """
                SELECT EXISTS(
                    SELECT 1
                    FROM instruments.instrument_operations o
                    WHERE o.instrument_id = @InstrumentId
                      AND o.state = 'Unknown'
                      AND NOT EXISTS (
                          SELECT 1
                          FROM instruments.technical_confirmation_operations tco
                          WHERE tco.operation_id = o.operation_id
                      )
                );
                """,
                new { InstrumentId = instrumentId },
                tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return new InstrumentRuntimeSnapshot(
            InstrumentId: row.InstrumentId,
            DeviceHostId: row.DeviceHostId,
            AuthorityEpoch: row.AuthorityEpoch,
            HostGeneration: row.HostGeneration,
            ConnectionGeneration: row.ConnectionGeneration,
            ActiveOperationId: row.ActiveOperationId,
            GateState: row.GateState,
            GateReason: row.GateReason,
            RequiresOperatorConfirmation: row.RequiresOperatorConfirmation,
            HasUnknownOperation: hasUnknown,
            Version: row.Version,
            UpdatedAtUtc: row.UpdatedAtUtc);
    }

    public Task InsertInitialRuntimeAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO instruments.instrument_runtime
                    (instrument_id, authority_epoch, host_generation, connection_generation,
                     active_operation_id, gate_state, gate_reason, requires_operator_confirmation, version)
                VALUES (@InstrumentId, 1, 0, 0, NULL, @GateState, @GateReason, false, 1);
                """,
                new
                {
                    InstrumentId = instrumentId,
                    GateState = gateState,
                    GateReason = gateReason,
                },
                transaction,
                cancellationToken: cancellationToken));

    public Task ResetRuntimeToReconcilingOnRestartAsync(
        string instrumentId,
        string gateState,
        string gateReason,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_runtime
                SET gate_state = @GateState,
                    gate_reason = @GateReason,
                    authority_epoch = authority_epoch + 1,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE instrument_id = @InstrumentId;
                """,
                new
                {
                    InstrumentId = instrumentId,
                    GateState = gateState,
                    GateReason = gateReason,
                },
                transaction,
                cancellationToken: cancellationToken));

    public Task UpdateRuntimeGateAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        bool incrementEpoch,
        long? hostGeneration,
        long? connectionGeneration,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_runtime
                SET gate_state = @GateState,
                    gate_reason = @GateReason,
                    requires_operator_confirmation = @RequiresOperatorConfirmation,
                    authority_epoch = CASE WHEN @IncrementEpoch THEN authority_epoch + 1 ELSE authority_epoch END,
                    host_generation = COALESCE(@HostGeneration, host_generation),
                    connection_generation = COALESCE(@ConnectionGeneration, connection_generation),
                    version = version + 1,
                    updated_at_utc = now()
                WHERE instrument_id = @InstrumentId;
                """,
                new
                {
                    InstrumentId = instrumentId,
                    GateState = gateState,
                    GateReason = gateReason,
                    RequiresOperatorConfirmation = requiresOperatorConfirmation,
                    IncrementEpoch = incrementEpoch,
                    HostGeneration = hostGeneration,
                    ConnectionGeneration = connectionGeneration,
                },
                transaction,
                cancellationToken: cancellationToken));

    public Task MarkOperationRequiresRecoveryConfirmationAsync(
        Guid operationId,
        string? detail,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_operations
                SET requires_recovery_confirmation = true,
                    status_detail = COALESCE(@Detail, status_detail),
                    version = version + 1,
                    updated_at_utc = now()
                WHERE operation_id = @OperationId;
                """,
                new { OperationId = operationId, Detail = detail },
                transaction,
                cancellationToken: cancellationToken));

    public async Task<InstrumentOperationRecord> InsertArmedOperationAsync(
        ArmOperationRequest request,
        InstrumentRuntimeSnapshot runtime,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var inserted = await connection.QuerySingleAsync<InstrumentRowMappings.OperationRow>(
                new CommandDefinition(
                    $"""
                    INSERT INTO instruments.instrument_operations
                        (operation_id, instrument_id, device_command_id, action_type, action_version,
                         semantic_digest, authority_epoch, host_generation, connection_generation,
                         connection_session_id, access_session_id, state, status_detail, version)
                    VALUES
                        (@OperationId, @InstrumentId, @DeviceCommandId, @ActionType, @ActionVersion,
                         @SemanticDigest, @AuthorityEpoch, @HostGeneration, @ConnectionGeneration,
                         @ConnectionSessionId, @AccessSessionId, 'Armed', 'Armed for dispatch', 1)
                    RETURNING {InstrumentRowMappings.OperationColumns};
                    """,
                    new
                    {
                        request.OperationId,
                        request.InstrumentId,
                        request.DeviceCommandId,
                        request.ActionType,
                        request.ActionVersion,
                        request.SemanticDigest,
                        runtime.AuthorityEpoch,
                        runtime.HostGeneration,
                        runtime.ConnectionGeneration,
                        request.ConnectionSessionId,
                        request.AccessSessionId,
                    },
                    transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            return InstrumentRowMappings.MapOperation(inserted);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DuplicateInstrumentOperationException(request.OperationId, ex);
        }
    }

    public Task SetActiveOperationAsync(
        string instrumentId,
        Guid operationId,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_runtime
                SET active_operation_id = @OperationId,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE instrument_id = @InstrumentId;
                """,
                new { OperationId = operationId, InstrumentId = instrumentId },
                transaction,
                cancellationToken: cancellationToken));

    public Task<string?> FindOperationInstrumentIdAsync(
        Guid operationId,
        CancellationToken cancellationToken = default) =>
        connection.QuerySingleOrDefaultAsync<string>(
            new CommandDefinition(
                "SELECT instrument_id FROM instruments.instrument_operations WHERE operation_id = @OperationId;",
                new { OperationId = operationId },
                transaction,
                cancellationToken: cancellationToken));

    public async Task<InstrumentOperationRecord?> LockOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<InstrumentRowMappings.OperationRow>(
            new CommandDefinition(
                $"""
                SELECT {InstrumentRowMappings.OperationColumns}
                FROM instruments.instrument_operations
                WHERE operation_id = @OperationId
                FOR UPDATE;
                """,
                new { OperationId = operationId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : InstrumentRowMappings.MapOperation(row);
    }

    public async Task<InstrumentOperationRecord> UpdateOperationStateAsync(
        AdvanceOperationStateRequest request,
        string targetState,
        bool markRecoveryConfirm,
        CancellationToken cancellationToken = default)
    {
        var updatedRow = await connection.QuerySingleAsync<InstrumentRowMappings.OperationRow>(
            new CommandDefinition(
                $"""
                UPDATE instruments.instrument_operations
                SET state = @TargetState,
                    host_generation = COALESCE(@HostGeneration, host_generation),
                    connection_generation = COALESCE(@ConnectionGeneration, connection_generation),
                    status_detail = COALESCE(@StatusDetail, status_detail),
                    requires_recovery_confirmation = CASE WHEN @MarkRecoveryConfirm THEN true ELSE requires_recovery_confirmation END,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE operation_id = @OperationId
                  AND version = @ExpectedVersion
                RETURNING {InstrumentRowMappings.OperationColumns};
                """,
                new
                {
                    request.OperationId,
                    TargetState = targetState,
                    request.HostGeneration,
                    request.ConnectionGeneration,
                    request.StatusDetail,
                    MarkRecoveryConfirm = markRecoveryConfirm,
                    request.ExpectedVersion,
                },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return InstrumentRowMappings.MapOperation(updatedRow);
    }

    public Task UpdateRuntimeOnUnknownOperationAsync(
        string instrumentId,
        string gateState,
        string reason,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_runtime
                SET gate_state = @BlockedUnknown,
                    gate_reason = @Reason,
                    requires_operator_confirmation = true,
                    authority_epoch = authority_epoch + 1,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE instrument_id = @InstrumentId;
                """,
                new
                {
                    InstrumentId = instrumentId,
                    BlockedUnknown = gateState,
                    Reason = reason,
                },
                transaction,
                cancellationToken: cancellationToken));

    public Task UpdateRuntimeOnTerminalOperationAsync(
        string instrumentId,
        Guid operationId,
        bool shouldCloseGate,
        string blockedConfirmState,
        string? statusDetail,
        bool requiresRecoveryConfirmation,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_runtime
                SET active_operation_id = CASE WHEN active_operation_id = @OperationId THEN NULL ELSE active_operation_id END,
                    gate_state = CASE WHEN @ShouldCloseGate THEN @BlockedConfirm ELSE gate_state END,
                    gate_reason = CASE WHEN @ShouldCloseGate THEN COALESCE(@StatusDetail, gate_reason) ELSE gate_reason END,
                    requires_operator_confirmation = CASE WHEN @RequiresRecoveryConfirmation THEN true ELSE requires_operator_confirmation END,
                    authority_epoch = CASE WHEN @ShouldCloseGate THEN authority_epoch + 1 ELSE authority_epoch END,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE instrument_id = @InstrumentId;
                """,
                new
                {
                    InstrumentId = instrumentId,
                    OperationId = operationId,
                    ShouldCloseGate = shouldCloseGate,
                    BlockedConfirm = blockedConfirmState,
                    StatusDetail = statusDetail,
                    RequiresRecoveryConfirmation = requiresRecoveryConfirmation,
                },
                transaction,
                cancellationToken: cancellationToken));

    public async Task<Guid[]> LockPendingConfirmationOperationIdsAsync(
        string instrumentId,
        CancellationToken cancellationToken = default) =>
        (await connection.QueryAsync<Guid>(
            new CommandDefinition(
                """
                SELECT o.operation_id
                FROM instruments.instrument_operations o
                WHERE o.instrument_id = @InstrumentId
                  AND (o.state = 'Unknown' OR o.requires_recovery_confirmation = true)
                  AND NOT EXISTS (
                      SELECT 1
                      FROM instruments.technical_confirmation_operations tco
                      WHERE tco.operation_id = o.operation_id
                  )
                ORDER BY o.created_at_utc ASC
                FOR UPDATE OF o;
                """,
                new { InstrumentId = instrumentId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToArray();

    public Task ApplyTechnicalConfirmationRuntimeUpdateAsync(
        string instrumentId,
        string reconcilingState,
        long expectedVersion,
        long resultingVersion,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_runtime
                SET gate_state = @ReconcilingState,
                    gate_reason = 'Confirmation saved; waiting for DeviceHost synchronization and recovery verification.',
                    requires_operator_confirmation = false,
                    authority_epoch = authority_epoch + 1,
                    version = @ResultingVersion,
                    updated_at_utc = now()
                WHERE instrument_id = @InstrumentId
                  AND version = @ExpectedVersion;
                """,
                new
                {
                    InstrumentId = instrumentId,
                    ReconcilingState = reconcilingState,
                    ResultingVersion = resultingVersion,
                    ExpectedVersion = expectedVersion,
                },
                transaction,
                cancellationToken: cancellationToken));

    public async Task<DateTimeOffset> InsertTechnicalConfirmationAsync(
        Guid confirmationId,
        string instrumentId,
        string operatorName,
        string reason,
        long expectedRuntimeVersion,
        long resultingRuntimeVersion,
        CancellationToken cancellationToken = default)
    {
        var confirmedAtRaw = await connection.ExecuteScalarAsync<DateTime>(
            new CommandDefinition(
                """
                INSERT INTO instruments.technical_confirmations
                    (confirmation_id, instrument_id, operator_name, reason,
                     expected_runtime_version, resulting_runtime_version)
                VALUES
                    (@ConfirmationId, @InstrumentId, @OperatorName, @Reason,
                     @ExpectedRuntimeVersion, @ResultingRuntimeVersion)
                RETURNING confirmed_at_utc;
                """,
                new
                {
                    ConfirmationId = confirmationId,
                    InstrumentId = instrumentId,
                    OperatorName = operatorName,
                    Reason = reason,
                    ExpectedRuntimeVersion = expectedRuntimeVersion,
                    ResultingRuntimeVersion = resultingRuntimeVersion,
                },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return new DateTimeOffset(DateTime.SpecifyKind(confirmedAtRaw, DateTimeKind.Utc));
    }

    public Task InsertTechnicalConfirmationOperationAsync(
        Guid confirmationId,
        Guid operationId,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO instruments.technical_confirmation_operations (confirmation_id, operation_id)
                VALUES (@ConfirmationId, @OperationId)
                ON CONFLICT DO NOTHING;
                """,
                new { ConfirmationId = confirmationId, OperationId = operationId },
                transaction,
                cancellationToken: cancellationToken));

    public Task<int> ReleaseActiveOperationSlotAsync(
        string instrumentId,
        Guid operationId,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_runtime
                SET active_operation_id = NULL,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE instrument_id = @InstrumentId
                  AND active_operation_id = @OperationId;
                """,
                new { InstrumentId = instrumentId, OperationId = operationId },
                transaction,
                cancellationToken: cancellationToken));
}
