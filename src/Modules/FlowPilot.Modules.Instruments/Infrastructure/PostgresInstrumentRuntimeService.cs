using System.Data.Common;
using Dapper;
using FlowPilot.Modules.Instruments.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FlowPilot.Modules.Instruments.Infrastructure;

internal sealed class DefaultExclusivityLossProvider : IExclusivityLossProvider
{
    public static readonly DefaultExclusivityLossProvider Instance = new();

    public bool IsExclusivityLost => false;

    public string? ExclusivityLossReason => null;
}

internal sealed class PostgresInstrumentRuntimeService : IInstrumentRuntimeService
{
    private readonly InstrumentsPersistenceOptions _options;
    private readonly IExclusivityLossProvider _exclusivityLossProvider;
    private readonly ILogger<PostgresInstrumentRuntimeService> _logger;

    public PostgresInstrumentRuntimeService(
        InstrumentsPersistenceOptions options,
        IExclusivityLossProvider? exclusivityLossProvider = null,
        ILogger<PostgresInstrumentRuntimeService>? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _exclusivityLossProvider = exclusivityLossProvider ?? DefaultExclusivityLossProvider.Instance;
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
                        (instrument_id, device_host_id, model, serial_number, is_enabled)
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

            var initialGate = openGateImmediately
                ? InstrumentGateStates.Open
                : InstrumentGateStates.BlockedReconciling;

            await conn.ExecuteAsync(
                new CommandDefinition(
                    """
                    INSERT INTO instruments.instrument_runtime
                        (instrument_id, authority_epoch, host_generation, connection_generation,
                         active_operation_id, gate_state, gate_reason, requires_operator_confirmation, version)
                    VALUES (@InstrumentId, 1, 0, 0, NULL, @GateState, @GateReason, false, 1)
                    ON CONFLICT (instrument_id) DO NOTHING;
                    """,
                    new
                    {
                        InstrumentId = _options.DefaultInstrumentId,
                        GateState = initialGate,
                        GateReason = openGateImmediately ? (string?)null : "Awaiting initial DeviceHost handshake and reconciliation.",
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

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
                       state AS State,
                       status_detail AS StatusDetail,
                       version AS Version,
                       created_at_utc AS CreatedAtUtc,
                       updated_at_utc AS UpdatedAtUtc
                FROM instruments.instrument_operations
                WHERE operation_id = @OperationId;
                """,
                new { OperationId = operationId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : MapOperation(row);
    }

    public async Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        long? hostGeneration = null,
        long? connectionGeneration = null,
        CancellationToken cancellationToken = default)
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

            // Never reopen gate if process exclusivity is lost or an Unknown operation exists.
            var effectiveGateState = gateState;
            var effectiveGateReason = gateReason;
            var effectiveRequiresConfirmation = requiresOperatorConfirmation;

            if (_exclusivityLossProvider.IsExclusivityLost)
            {
                effectiveGateState = InstrumentGateStates.BlockedExclusivityLost;
                effectiveGateReason = _exclusivityLossProvider.ExclusivityLossReason ?? "Server exclusivity lock lost.";
            }
            else if (current.HasUnknownOperation && string.Equals(effectiveGateState, InstrumentGateStates.Open, StringComparison.Ordinal))
            {
                effectiveGateState = InstrumentGateStates.BlockedUnknownOperation;
                effectiveGateReason = "Unresolved Unknown operation blocks new acceptance.";
            }
            else if (hostGeneration.HasValue &&
                     current.HostGeneration > 0 &&
                     hostGeneration.Value != current.HostGeneration &&
                     string.Equals(effectiveGateState, InstrumentGateStates.Open, StringComparison.Ordinal))
            {
                // FT-15: A HostGeneration jump MUST NOT automatically reopen ordinary execution rights.
                effectiveGateState = InstrumentGateStates.BlockedOperatorConfirmation;
                effectiveGateReason = $"HostGeneration changed ({current.HostGeneration} -> {hostGeneration.Value}); operator confirmation required.";
                effectiveRequiresConfirmation = true;
            }

            await conn.ExecuteAsync(
                new CommandDefinition(
                    """
                    UPDATE instruments.instrument_runtime
                    SET gate_state = @GateState,
                        gate_reason = @GateReason,
                        requires_operator_confirmation = @RequiresOperatorConfirmation,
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
                        HostGeneration = hostGeneration,
                        ConnectionGeneration = connectionGeneration,
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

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

        if (_exclusivityLossProvider.IsExclusivityLost ||
            string.Equals(runtime.GateState, InstrumentGateStates.BlockedExclusivityLost, StringComparison.Ordinal))
        {
            return new ArmOperationResult(
                ArmOperationStatus.ExclusivityLost,
                null,
                runtime,
                _exclusivityLossProvider.ExclusivityLossReason ?? runtime.GateReason ?? "Server exclusivity lock lost.");
        }

        if (runtime.HasUnknownOperation ||
            string.Equals(runtime.GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal))
        {
            return new ArmOperationResult(
                ArmOperationStatus.UnknownOperationBlocking,
                null,
                runtime,
                "An unresolved Unknown operation is blocking new acquisition acceptance.");
        }

        if (!string.Equals(runtime.GateState, InstrumentGateStates.Open, StringComparison.Ordinal) ||
            runtime.RequiresOperatorConfirmation)
        {
            return new ArmOperationResult(
                ArmOperationStatus.GateClosed,
                null,
                runtime,
                runtime.GateReason ?? $"Instrument gate is '{runtime.GateState}' (requiresConfirmation={runtime.RequiresOperatorConfirmation}).");
        }

        if (runtime.ActiveOperationId is not null)
        {
            return new ArmOperationResult(
                ArmOperationStatus.InstrumentBusy,
                null,
                runtime,
                $"Instrument '{request.InstrumentId}' already has active operation '{runtime.ActiveOperationId:D}'.");
        }

        // Fixed row lock order step 3: insert into instruments.instrument_operations.
        var inserted = await connection.QuerySingleAsync<OperationRow>(
            new CommandDefinition(
                """
                INSERT INTO instruments.instrument_operations
                    (operation_id, instrument_id, device_command_id, action_type, action_version,
                     semantic_digest, authority_epoch, host_generation, connection_generation,
                     state, status_detail, version)
                VALUES
                    (@OperationId, @InstrumentId, @DeviceCommandId, @ActionType, @ActionVersion,
                     @SemanticDigest, @AuthorityEpoch, @HostGeneration, @ConnectionGeneration,
                     'Armed', 'Armed for dispatch', 1)
                RETURNING operation_id AS OperationId,
                          instrument_id AS InstrumentId,
                          device_command_id AS DeviceCommandId,
                          action_type AS ActionType,
                          action_version AS ActionVersion,
                          semantic_digest AS SemanticDigest,
                          authority_epoch AS AuthorityEpoch,
                          host_generation AS HostGeneration,
                          connection_generation AS ConnectionGeneration,
                          state AS State,
                          status_detail AS StatusDetail,
                          version AS Version,
                          created_at_utc AS CreatedAtUtc,
                          updated_at_utc AS UpdatedAtUtc;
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
                           state AS State,
                           status_detail AS StatusDetail,
                           version AS Version,
                           created_at_utc AS CreatedAtUtc,
                           updated_at_utc AS UpdatedAtUtc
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

            // FT-04: Reject stale AuthorityEpoch.
            if (currentOp.AuthorityEpoch != request.ExpectedAuthorityEpoch ||
                (runtime is not null && runtime.AuthorityEpoch != request.ExpectedAuthorityEpoch && !IsTerminal(currentOp.State)))
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new AdvanceOperationStateResult(
                    AdvanceOperationStatus.RejectedStaleEpoch,
                    currentOp,
                    $"Stale authority epoch: expected {request.ExpectedAuthorityEpoch}, current operation epoch is {currentOp.AuthorityEpoch} (runtime epoch {runtime?.AuthorityEpoch}).");
            }

            // FT-04: Reject stale Version.
            if (currentOp.Version != request.ExpectedVersion)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new AdvanceOperationStateResult(
                    AdvanceOperationStatus.RejectedStaleVersion,
                    currentOp,
                    $"Stale operation version: expected {request.ExpectedVersion}, current is {currentOp.Version}.");
            }

            // Never overwrite terminal evidence with a late/stale transition.
            if (IsTerminal(currentOp.State))
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new AdvanceOperationStateResult(
                    AdvanceOperationStatus.RejectedTerminalState,
                    currentOp,
                    $"Operation '{request.OperationId:D}' is already in terminal state '{currentOp.State}'.");
            }

            var targetStateStr = request.TargetState.ToString();
            var updatedRow = await conn.QuerySingleAsync<OperationRow>(
                new CommandDefinition(
                    """
                    UPDATE instruments.instrument_operations
                    SET state = @TargetState,
                        host_generation = COALESCE(@HostGeneration, host_generation),
                        connection_generation = COALESCE(@ConnectionGeneration, connection_generation),
                        status_detail = COALESCE(@StatusDetail, status_detail),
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
                              state AS State,
                              status_detail AS StatusDetail,
                              version AS Version,
                              created_at_utc AS CreatedAtUtc,
                              updated_at_utc AS UpdatedAtUtc;
                    """,
                    new
                    {
                        request.OperationId,
                        TargetState = targetStateStr,
                        request.HostGeneration,
                        request.ConnectionGeneration,
                        request.StatusDetail,
                        request.ExpectedVersion,
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (request.TargetState == InstrumentOperationState.Unknown)
            {
                // Unknown operation MUST block new acceptance and cannot be cleared by operator confirmation!
                await conn.ExecuteAsync(
                    new CommandDefinition(
                        """
                        UPDATE instruments.instrument_runtime
                        SET gate_state = @BlockedUnknown,
                            gate_reason = @Reason,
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
                // Clear active_operation_id if this operation was the active one.
                await conn.ExecuteAsync(
                    new CommandDefinition(
                        """
                        UPDATE instruments.instrument_runtime
                        SET active_operation_id = CASE WHEN active_operation_id = @OperationId THEN NULL ELSE active_operation_id END,
                            version = version + 1,
                            updated_at_utc = now()
                        WHERE instrument_id = @InstrumentId;
                        """,
                        new { InstrumentId = instrumentId, request.OperationId },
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

            // NEVER bypass process exclusivity-loss latch!
            if (_exclusivityLossProvider.IsExclusivityLost ||
                string.Equals(runtime.GateState, InstrumentGateStates.BlockedExclusivityLost, StringComparison.Ordinal))
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TechnicalConfirmationResult(
                    TechnicalConfirmationStatus.BlockedByExclusivityLoss,
                    null,
                    runtime,
                    "Exclusivity loss is irreversible for this Server process; operator confirmation cannot reopen acceptance.");
            }

            // NEVER bypass Unknown operation!
            if (runtime.HasUnknownOperation ||
                string.Equals(runtime.GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal))
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TechnicalConfirmationResult(
                    TechnicalConfirmationStatus.BlockedByUnknownOperation,
                    null,
                    runtime,
                    "An unresolved Unknown operation exists; operator confirmation cannot bypass Unknown.");
            }

            if (string.Equals(runtime.GateState, InstrumentGateStates.BlockedCommunication, StringComparison.Ordinal))
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TechnicalConfirmationResult(
                    TechnicalConfirmationStatus.BlockedByCommunicationDown,
                    null,
                    runtime,
                    "DeviceHost communication is currently down; reconnect and reconcile before confirming.");
            }

            if (string.Equals(runtime.GateState, InstrumentGateStates.BlockedReconciling, StringComparison.Ordinal))
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TechnicalConfirmationResult(
                    TechnicalConfirmationStatus.BlockedByReconciling,
                    null,
                    runtime,
                    "Reconciliation is still in progress; wait until reconciliation completes before confirming.");
            }

            // Optimistic concurrency lock on expectedRuntimeVersion.
            if (runtime.Version != request.ExpectedRuntimeVersion)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TechnicalConfirmationResult(
                    TechnicalConfirmationStatus.RejectedStaleVersion,
                    null,
                    runtime,
                    $"Stale runtime version: expected {request.ExpectedRuntimeVersion}, actual is {runtime.Version}.");
            }

            var confirmationId = Guid.NewGuid();
            var resultingVersion = runtime.Version + 1;

            await conn.ExecuteAsync(
                new CommandDefinition(
                    """
                    UPDATE instruments.instrument_runtime
                    SET gate_state = @OpenState,
                        gate_reason = NULL,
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
                        OpenState = InstrumentGateStates.Open,
                        ResultingVersion = resultingVersion,
                        ExpectedVersion = request.ExpectedRuntimeVersion,
                    },
                    tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            await conn.ExecuteAsync(
                new CommandDefinition(
                    """
                    INSERT INTO instruments.technical_confirmations
                        (confirmation_id, instrument_id, operator_name, reason,
                         expected_runtime_version, resulting_runtime_version)
                    VALUES
                        (@ConfirmationId, @InstrumentId, @OperatorName, @Reason,
                         @ExpectedRuntimeVersion, @ResultingRuntimeVersion);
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

            var updated = await LoadRuntimeSnapshotAsync(conn, tx, request.InstrumentId, forUpdate: false, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "PreSecurityTechnicalConfirmation {ConfirmationId} applied by '{Operator}' for '{InstrumentId}' (version {OldVersion} -> {NewVersion}).",
                confirmationId,
                request.OperatorName,
                request.InstrumentId,
                runtime.Version,
                resultingVersion);

            return new TechnicalConfirmationResult(TechnicalConfirmationStatus.Confirmed, confirmationId, updated);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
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
                    FROM instruments.instrument_operations
                    WHERE instrument_id = @InstrumentId
                      AND state = 'Unknown'
                );
                """,
                new { InstrumentId = instrumentId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        var isExclusivityLost = _exclusivityLossProvider.IsExclusivityLost ||
            string.Equals(row.GateState, InstrumentGateStates.BlockedExclusivityLost, StringComparison.Ordinal);

        return new InstrumentRuntimeSnapshot(
            InstrumentId: row.InstrumentId,
            DeviceHostId: row.DeviceHostId,
            AuthorityEpoch: row.AuthorityEpoch,
            HostGeneration: row.HostGeneration,
            ConnectionGeneration: row.ConnectionGeneration,
            ActiveOperationId: row.ActiveOperationId,
            GateState: isExclusivityLost ? InstrumentGateStates.BlockedExclusivityLost : row.GateState,
            GateReason: isExclusivityLost ? (_exclusivityLossProvider.ExclusivityLossReason ?? row.GateReason) : row.GateReason,
            RequiresOperatorConfirmation: row.RequiresOperatorConfirmation,
            HasUnknownOperation: hasUnknown,
            IsExclusivityLost: isExclusivityLost,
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

    private static bool IsTerminal(InstrumentOperationState state) =>
        state is InstrumentOperationState.Completed or InstrumentOperationState.Interrupted or InstrumentOperationState.Failed or InstrumentOperationState.Unknown;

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
            row.UpdatedAtUtc);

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
        public string State { get; init; } = string.Empty;
        public string? StatusDetail { get; init; }
        public long Version { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset UpdatedAtUtc { get; init; }
    }
}
