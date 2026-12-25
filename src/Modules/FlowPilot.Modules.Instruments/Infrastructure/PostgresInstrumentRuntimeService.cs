using System.Data.Common;
using Dapper;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FlowPilot.Modules.Instruments.Infrastructure;

internal sealed class PostgresInstrumentRuntimeService : IInstrumentRuntimeService
{
    private readonly InstrumentsPersistenceOptions _options;
    private readonly ILogger<PostgresInstrumentRuntimeService> _logger;

    public PostgresInstrumentRuntimeService(
        InstrumentsPersistenceOptions options,
        ILogger<PostgresInstrumentRuntimeService>? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? NullLogger<PostgresInstrumentRuntimeService>.Instance;
    }

    public async Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(
        bool openGateImmediately = false,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);

            await conn.ExecuteAsync(
                new CommandDefinition(
                    """
                    INSERT INTO instruments.host_registrations (device_host_id, transport_mode, is_enabled)
                    VALUES (@DeviceHostId, @TransportMode, true)
                    ON CONFLICT (device_host_id) DO NOTHING;
                    """,
                    new { DeviceHostId = _options.DefaultDeviceHostId, TransportMode = _options.TransportMode },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            await conn.ExecuteAsync(
                new CommandDefinition(
                    """
                    INSERT INTO instruments.instruments
                        (instrument_id, device_host_id, protocol_model, serial_number, is_enabled)
                    VALUES (@InstrumentId, @DeviceHostId, @Model, @SerialNumber, true)
                    ON CONFLICT (instrument_id) DO NOTHING;
                    """,
                    new
                    {
                        InstrumentId = _options.DefaultInstrumentId,
                        DeviceHostId = _options.DefaultDeviceHostId,
                        Model = _options.DefaultInstrumentModel,
                        SerialNumber = _options.DefaultInstrumentSerialNumber,
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            var existing = await LoadRuntimeSnapshotAsync(conn, tx, _options.DefaultInstrumentId, forUpdate: true, cancellationToken).ConfigureAwait(false);
            if (existing is null)
            {
                var initialGate = openGateImmediately
                    ? InstrumentGateStates.Open
                    : InstrumentGateStates.BlockedReconciling;

                await conn.ExecuteAsync(
                    new CommandDefinition(
                        """
                        INSERT INTO instruments.instrument_runtime
                            (instrument_id, authority_epoch, host_generation, connection_generation,
                             active_operation_id, gate_state, gate_reason, requires_operator_confirmation, version)
                        VALUES (@InstrumentId, 1, 0, 0, NULL, @GateState, @GateReason, false, 1);
                        """,
                        new
                        {
                            InstrumentId = _options.DefaultInstrumentId,
                            GateState = initialGate,
                            GateReason = openGateImmediately ? (string?)null : "Awaiting initial DeviceHost handshake and reconciliation.",
                        },
                        tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);
            }
            else if (InstrumentGatePolicy.ShouldResetToReconcilingOnRestart(existing, openGateImmediately))
            {
                // Server restart over an existing DB row MUST NEVER leave a prior Open gate open.
                // Revoke old permits and reconcile; restarting alone does not require operator confirmation.
                await conn.ExecuteAsync(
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
                            InstrumentId = _options.DefaultInstrumentId,
                            GateState = InstrumentGateStates.BlockedReconciling,
                            GateReason = "Server restarted; awaiting DeviceHost reconciliation.",
                        },
                        tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            var snapshot = await LoadRuntimeSnapshotAsync(conn, tx, _options.DefaultInstrumentId, forUpdate: false, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return snapshot ?? throw new InvalidOperationException($"Failed to seed instrument runtime '{_options.DefaultInstrumentId}'.");
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await LoadRuntimeSnapshotAsync(conn, transaction: null, instrumentId, forUpdate: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<InstrumentOperationRecord?> GetOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty)
        {
            return null;
        }

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await conn.QuerySingleOrDefaultAsync<OperationRow>(
            new CommandDefinition(
                """
                SELECT operation_id AS OperationId,
                       instrument_id AS InstrumentId,
                       device_command_id AS DeviceCommandId,
                       action_type AS ActionType,
                       action_version AS ActionVersion,
                       semantic_digest AS SemanticDigest,
                       authority_epoch AS AuthorityEpoch,
                       host_generation AS HostGeneration,
                       connection_generation AS ConnectionGeneration,
                       connection_session_id AS ConnectionSessionId,
                       access_session_id AS AccessSessionId,
                       state AS State,
                       status_detail AS StatusDetail,
                       version AS Version,
                       created_at_utc AS CreatedAtUtc,
                       updated_at_utc AS UpdatedAtUtc,
                       requires_recovery_confirmation AS RequiresRecoveryConfirmation
                FROM instruments.instrument_operations
                WHERE operation_id = @OperationId;
                """,
                new { OperationId = operationId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : MapOperation(row);
    }

    public async Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await conn.QueryAsync<OperationRow>(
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

        return rows.Select(MapOperation).ToArray();
    }

    public async Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await conn.QuerySingleOrDefaultAsync<TechnicalConfirmationRow>(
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
        return row is null ? null : new TechnicalConfirmationSummary(
            row.ConfirmationId, row.InstrumentId, row.OperatorName, row.Reason,
            row.ExpectedRuntimeVersion, row.ResultingRuntimeVersion, new DateTimeOffset(row.ConfirmedAtUtc, TimeSpan.Zero));
    }

    public async Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        long? hostGeneration = null,
        long? connectionGeneration = null,
        CancellationToken cancellationToken = default) =>
        (await UpdateGateStateCoreAsync(instrumentId, gateState, gateReason, requiresOperatorConfirmation,
            hostGeneration, connectionGeneration, expectedVersion: null, cancellationToken).ConfigureAwait(false))!;

    public Task<InstrumentRuntimeSnapshot?> TryUpdateRecoveryGateAsync(
        InstrumentRuntimeSnapshot expected,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        long hostGeneration,
        long connectionGeneration,
        CancellationToken cancellationToken = default) =>
        UpdateGateStateCoreAsync(expected.InstrumentId, gateState, gateReason, requiresOperatorConfirmation,
            hostGeneration, connectionGeneration, expected.Version, cancellationToken);

    private async Task<InstrumentRuntimeSnapshot?> UpdateGateStateCoreAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        long? hostGeneration,
        long? connectionGeneration,
        long? expectedVersion,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(gateState);

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);

            var current = await LoadRuntimeSnapshotAsync(conn, tx, instrumentId, forUpdate: true, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Instrument '{instrumentId}' not found.");

            if (expectedVersion.HasValue && current.Version != expectedVersion)
            {
                return null;
            }

            var (effectiveGateState, effectiveGateReason, effectiveRequiresConfirmation) =
                InstrumentGatePolicy.EvaluateGateTransition(
                    current,
                    gateState,
                    gateReason,
                    requiresOperatorConfirmation,
                    hostGeneration);

            var shouldIncrementEpoch = InstrumentGatePolicy.ShouldIncrementAuthorityEpochOnGateTransition(
                current,
                effectiveGateState,
                effectiveRequiresConfirmation);

            await conn.ExecuteAsync(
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
                        GateState = effectiveGateState,
                        GateReason = effectiveGateReason,
                        RequiresOperatorConfirmation = effectiveRequiresConfirmation,
                        IncrementEpoch = shouldIncrementEpoch,
                        HostGeneration = hostGeneration,
                        ConnectionGeneration = connectionGeneration,
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (effectiveRequiresConfirmation && current.ActiveOperationId is { } affectedOpId &&
                effectiveGateState is InstrumentGateStates.BlockedCommunication or InstrumentGateStates.BlockedReconciling)
            {
                await conn.ExecuteAsync(
                    new CommandDefinition(
                        """
                        UPDATE instruments.instrument_operations
                        SET requires_recovery_confirmation = true,
                            version = version + 1,
                            updated_at_utc = now()
                        WHERE operation_id = @OperationId;
                        """,
                        new { OperationId = affectedOpId },
                        tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            var updated = await LoadRuntimeSnapshotAsync(conn, tx, instrumentId, forUpdate: false, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return updated!;
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ArmOperationResult> TryArmOperationAsync(
        ArmOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);
            var result = await TryArmOperationInTransactionAsync(conn, tx, request, cancellationToken).ConfigureAwait(false);
            if (result.Status == ArmOperationStatus.Armed)
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new ArmOperationResult(
                ArmOperationStatus.IdempotencyConflict,
                null,
                null,
                "Operation idempotency key conflicted with an existing operation.");
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ArmOperationResult> TryArmOperationInTransactionAsync(
        DbConnection connection,
        DbTransaction transaction,
        ArmOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(request);

        if (request.OperationId == Guid.Empty)
        {
            throw new ArgumentException("OperationId must not be empty.", nameof(request));
        }

        if (request.DeviceCommandId == Guid.Empty)
        {
            throw new ArgumentException("DeviceCommandId must not be empty.", nameof(request));
        }

        // Fixed row lock order step 2: lock instruments.instrument_runtime FOR UPDATE.
        var runtime = await LoadRuntimeSnapshotAsync(connection, transaction, request.InstrumentId, forUpdate: true, cancellationToken).ConfigureAwait(false);
        if (runtime is null)
        {
            return new ArmOperationResult(ArmOperationStatus.InstrumentNotFound, null, null, $"Instrument '{request.InstrumentId}' is not registered.");
        }

        var (armStatus, armDiagnostic) = InstrumentGatePolicy.EvaluateArmEligibility(runtime);
        if (armStatus != ArmOperationStatus.Armed)
        {
            return new ArmOperationResult(armStatus, null, runtime, armDiagnostic);
        }

        // Fixed row lock order step 3: insert into instruments.instrument_operations.
        var inserted = await connection.QuerySingleAsync<OperationRow>(
            new CommandDefinition(
                """
                INSERT INTO instruments.instrument_operations
                    (operation_id, instrument_id, device_command_id, action_type, action_version,
                     semantic_digest, authority_epoch, host_generation, connection_generation,
                     connection_session_id, access_session_id, state, status_detail, version)
                VALUES
                    (@OperationId, @InstrumentId, @DeviceCommandId, @ActionType, @ActionVersion,
                     @SemanticDigest, @AuthorityEpoch, @HostGeneration, @ConnectionGeneration,
                     @ConnectionSessionId, @AccessSessionId, 'Armed', 'Armed for dispatch', 1)
                RETURNING operation_id AS OperationId,
                          instrument_id AS InstrumentId,
                          device_command_id AS DeviceCommandId,
                          action_type AS ActionType,
                          action_version AS ActionVersion,
                          semantic_digest AS SemanticDigest,
                          authority_epoch AS AuthorityEpoch,
                          host_generation AS HostGeneration,
                          connection_generation AS ConnectionGeneration,
                          connection_session_id AS ConnectionSessionId,
                          access_session_id AS AccessSessionId,
                          state AS State,
                          status_detail AS StatusDetail,
                          version AS Version,
                          created_at_utc AS CreatedAtUtc,
                          updated_at_utc AS UpdatedAtUtc,
                          requires_recovery_confirmation AS RequiresRecoveryConfirmation;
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

        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.instrument_runtime
                SET active_operation_id = @OperationId,
                    version = version + 1,
                    updated_at_utc = now()
                WHERE instrument_id = @InstrumentId;
                """,
                new { request.OperationId, request.InstrumentId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        var updatedRuntime = await LoadRuntimeSnapshotAsync(connection, transaction, request.InstrumentId, forUpdate: false, cancellationToken).ConfigureAwait(false);
        return new ArmOperationResult(ArmOperationStatus.Armed, MapOperation(inserted), updatedRuntime);
    }

    public async Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(
        AdvanceOperationStateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);

            // First find instrument_id so we can lock instrument_runtime BEFORE instrument_operations (fixed row lock order!).
            var instrumentId = await conn.QuerySingleOrDefaultAsync<string>(
                new CommandDefinition(
                    "SELECT instrument_id FROM instruments.instrument_operations WHERE operation_id = @OperationId;",
                    new { request.OperationId },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (instrumentId is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new AdvanceOperationStateResult(AdvanceOperationStatus.NotFound, null, $"Operation '{request.OperationId:D}' not found.");
            }

            // Lock instrument_runtime FOR UPDATE first (fixed lock order).
            var runtime = await LoadRuntimeSnapshotAsync(conn, tx, instrumentId, forUpdate: true, cancellationToken).ConfigureAwait(false);

            // Lock instrument_operations FOR UPDATE second (fixed lock order).
            var opRow = await conn.QuerySingleOrDefaultAsync<OperationRow>(
                new CommandDefinition(
                    """
                    SELECT operation_id AS OperationId,
                           instrument_id AS InstrumentId,
                           device_command_id AS DeviceCommandId,
                           action_type AS ActionType,
                           action_version AS ActionVersion,
                           semantic_digest AS SemanticDigest,
                           authority_epoch AS AuthorityEpoch,
                           host_generation AS HostGeneration,
                           connection_generation AS ConnectionGeneration,
                           connection_session_id AS ConnectionSessionId,
                           access_session_id AS AccessSessionId,
                           state AS State,
                           status_detail AS StatusDetail,
                           version AS Version,
                           created_at_utc AS CreatedAtUtc,
                           updated_at_utc AS UpdatedAtUtc,
                           requires_recovery_confirmation AS RequiresRecoveryConfirmation
                    FROM instruments.instrument_operations
                    WHERE operation_id = @OperationId
                    FOR UPDATE;
                    """,
                    new { request.OperationId },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (opRow is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new AdvanceOperationStateResult(AdvanceOperationStatus.NotFound, null);
            }

            var currentOp = MapOperation(opRow);

            var (advanceStatus, advanceDiagnostic) = OperationTransitionPolicy.ValidateAdvance(
                currentOp,
                runtime,
                request.ExpectedVersion,
                request.ExpectedAuthorityEpoch);
            if (advanceStatus != AdvanceOperationStatus.Updated)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new AdvanceOperationStateResult(advanceStatus, currentOp, advanceDiagnostic);
            }

            var targetStateStr = request.TargetState.ToString();
            var markRecoveryConfirm = request.TargetState == InstrumentOperationState.Unknown || request.RequiresRecoveryConfirmation;
            var updatedRow = await conn.QuerySingleAsync<OperationRow>(
                new CommandDefinition(
                    """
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
                    RETURNING operation_id AS OperationId,
                              instrument_id AS InstrumentId,
                              device_command_id AS DeviceCommandId,
                              action_type AS ActionType,
                              action_version AS ActionVersion,
                              semantic_digest AS SemanticDigest,
                              authority_epoch AS AuthorityEpoch,
                              host_generation AS HostGeneration,
                              connection_generation AS ConnectionGeneration,
                              connection_session_id AS ConnectionSessionId,
                              access_session_id AS AccessSessionId,
                              state AS State,
                              status_detail AS StatusDetail,
                              version AS Version,
                              created_at_utc AS CreatedAtUtc,
                              updated_at_utc AS UpdatedAtUtc,
                              requires_recovery_confirmation AS RequiresRecoveryConfirmation;
                    """,
                    new
                    {
                        request.OperationId,
                        TargetState = targetStateStr,
                        request.HostGeneration,
                        request.ConnectionGeneration,
                        request.StatusDetail,
                        MarkRecoveryConfirm = markRecoveryConfirm,
                        request.ExpectedVersion,
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (request.TargetState == InstrumentOperationState.Unknown)
            {
                // Unknown operation blocks new acceptance until partial .sp settles (active slot cleared) and operator confirms once.
                await conn.ExecuteAsync(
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
                            BlockedUnknown = InstrumentGateStates.BlockedUnknownOperation,
                            Reason = request.StatusDetail ?? $"Operation '{request.OperationId:D}' entered Unknown state.",
                        },
                        tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);
            }
            else if (request.TargetState is InstrumentOperationState.Completed or InstrumentOperationState.Interrupted or InstrumentOperationState.Failed)
            {
                // Clear active_operation_id if this operation was the active one; if recovery confirmation is required and gate was Open, close gate.
                var shouldCloseGate = request.RequiresRecoveryConfirmation &&
                    runtime is not null &&
                    string.Equals(runtime.GateState, InstrumentGateStates.Open, StringComparison.Ordinal);

                await conn.ExecuteAsync(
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
                            request.OperationId,
                            ShouldCloseGate = shouldCloseGate,
                            BlockedConfirm = InstrumentGateStates.BlockedOperatorConfirmation,
                            request.StatusDetail,
                            request.RequiresRecoveryConfirmation,
                        },
                        tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new AdvanceOperationStateResult(AdvanceOperationStatus.Updated, MapOperation(updatedRow));
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<TechnicalConfirmationResult> TryApplyTechnicalConfirmationAsync(
        TechnicalConfirmationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.InstrumentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OperatorName);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);

            var runtime = await LoadRuntimeSnapshotAsync(conn, tx, request.InstrumentId, forUpdate: true, cancellationToken).ConfigureAwait(false);
            if (runtime is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TechnicalConfirmationResult(TechnicalConfirmationStatus.NotFound, null, null, $"Instrument '{request.InstrumentId}' not found.");
            }

            // Lock pending confirmation operations in fixed lock order (instrument_runtime -> instrument_operations).
            var pendingOpIds = (await conn.QueryAsync<Guid>(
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
                    new { request.InstrumentId },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false)).ToArray();

            var (confirmStatus, confirmDiagnostic) = InstrumentGatePolicy.EvaluateTechnicalConfirmation(
                runtime,
                request.ExpectedRuntimeVersion,
                pendingOpIds,
                request.ConfirmedOperationIds);
            if (confirmStatus != TechnicalConfirmationStatus.Confirmed)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TechnicalConfirmationResult(confirmStatus, null, runtime, confirmDiagnostic);
            }

            var confirmationId = Guid.NewGuid();
            var resultingVersion = runtime.Version + 1;

            await conn.ExecuteAsync(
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
                        request.InstrumentId,
                        ReconcilingState = InstrumentGateStates.BlockedReconciling,
                        ResultingVersion = resultingVersion,
                        ExpectedVersion = request.ExpectedRuntimeVersion,
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            var confirmedAtRaw = await conn.ExecuteScalarAsync<DateTime>(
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
                        request.InstrumentId,
                        OperatorName = request.OperatorName.Trim(),
                        Reason = request.Reason.Trim(),
                        request.ExpectedRuntimeVersion,
                        ResultingRuntimeVersion = resultingVersion,
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
            var confirmedAtUtc = new DateTimeOffset(DateTime.SpecifyKind(confirmedAtRaw, DateTimeKind.Utc));

            foreach (var opId in pendingOpIds)
            {
                await conn.ExecuteAsync(
                    new CommandDefinition(
                        """
                        INSERT INTO instruments.technical_confirmation_operations (confirmation_id, operation_id)
                        VALUES (@ConfirmationId, @OperationId)
                        ON CONFLICT DO NOTHING;
                        """,
                        new { ConfirmationId = confirmationId, OperationId = opId },
                        tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            var updated = await LoadRuntimeSnapshotAsync(conn, tx, request.InstrumentId, forUpdate: false, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "PreSecurityTechnicalConfirmation {ConfirmationId} applied by '{Operator}' for '{InstrumentId}' covering {OpCount} operation(s) (version {OldVersion} -> {NewVersion}).",
                confirmationId,
                request.OperatorName,
                request.InstrumentId,
                pendingOpIds.Length,
                runtime.Version,
                resultingVersion);

            return new TechnicalConfirmationResult(
                TechnicalConfirmationStatus.Confirmed,
                confirmationId,
                updated,
                ConfirmedOperationIds: pendingOpIds,
                ConfirmedAtUtc: confirmedAtUtc);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<bool> ReleaseActiveOperationSlotAsync(
        string instrumentId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        if (operationId == Guid.Empty)
        {
            return false;
        }

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);
            var rows = await conn.ExecuteAsync(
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
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return rows > 0;
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task MarkOperationRequiresRecoveryConfirmationAsync(
        Guid operationId,
        string? detail = null,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty)
        {
            return;
        }

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);
            await conn.ExecuteAsync(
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
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operationIds);
        var validIds = operationIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (validIds.Length == 0)
        {
            return new ConfirmedOperationsBackfillResult([]);
        }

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
                new { OperationIds = validIds },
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
        ArgumentNullException.ThrowIfNull(operationIds);
        var validIds = operationIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (validIds.Length == 0)
        {
            return new Dictionary<Guid, TechnicalConfirmationSummary>();
        }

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
                new { OperationIds = validIds },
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

    private async Task<InstrumentRuntimeSnapshot?> LoadRuntimeSnapshotAsync(
        DbConnection conn,
        DbTransaction? transaction,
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

        var row = await conn.QuerySingleOrDefaultAsync<RuntimeRow>(
            new CommandDefinition(sql, new { InstrumentId = instrumentId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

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
                transaction,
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

    private async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var conn = new NpgsqlConnection(_options.ConnectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        return conn;
    }

    private static Task SetSynchronousCommitOnAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        CancellationToken cancellationToken) =>
        conn.ExecuteAsync(
            new CommandDefinition("SET LOCAL synchronous_commit = on;", transaction: tx, cancellationToken: cancellationToken));

    private static InstrumentOperationRecord MapOperation(OperationRow row) =>
        new(
            row.OperationId,
            row.InstrumentId,
            row.DeviceCommandId,
            row.ActionType,
            row.ActionVersion,
            row.SemanticDigest,
            row.AuthorityEpoch,
            row.HostGeneration,
            row.ConnectionGeneration,
            Enum.Parse<InstrumentOperationState>(row.State, ignoreCase: false),
            row.StatusDetail,
            row.Version,
            row.CreatedAtUtc,
            row.UpdatedAtUtc,
            row.ConnectionSessionId,
            row.AccessSessionId,
            row.RequiresRecoveryConfirmation);

    private sealed record TechnicalConfirmationRow(
        Guid ConfirmationId,
        string InstrumentId,
        string OperatorName,
        string Reason,
        long ExpectedRuntimeVersion,
        long ResultingRuntimeVersion,
        DateTime ConfirmedAtUtc);

    private sealed class RuntimeRow
    {
        public string InstrumentId { get; init; } = string.Empty;
        public string DeviceHostId { get; init; } = string.Empty;
        public long AuthorityEpoch { get; init; }
        public long HostGeneration { get; init; }
        public long ConnectionGeneration { get; init; }
        public Guid? ActiveOperationId { get; init; }
        public string GateState { get; init; } = string.Empty;
        public string? GateReason { get; init; }
        public bool RequiresOperatorConfirmation { get; init; }
        public long Version { get; init; }
        public DateTimeOffset UpdatedAtUtc { get; init; }
    }

    private sealed class OperationRow
    {
        public Guid OperationId { get; init; }
        public string InstrumentId { get; init; } = string.Empty;
        public Guid DeviceCommandId { get; init; }
        public string ActionType { get; init; } = string.Empty;
        public int ActionVersion { get; init; }
        public string SemanticDigest { get; init; } = string.Empty;
        public long AuthorityEpoch { get; init; }
        public long HostGeneration { get; init; }
        public long ConnectionGeneration { get; init; }
        public string? ConnectionSessionId { get; init; }
        public string? AccessSessionId { get; init; }
        public string State { get; init; } = string.Empty;
        public string? StatusDetail { get; init; }
        public long Version { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset UpdatedAtUtc { get; init; }
        public bool RequiresRecoveryConfirmation { get; init; }
    }
}
