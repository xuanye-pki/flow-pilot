using System.Data.Common;
using FlowPilot.Modules.Instruments.Application.Ports;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowPilot.Modules.Instruments.Application;

internal sealed class InstrumentRuntimeService : IInstrumentRuntimeService
{
    private readonly InstrumentsPersistenceOptions _options;
    private readonly IInstrumentUnitOfWork _unitOfWork;
    private readonly IInstrumentReadQueries _readQueries;
    private readonly ILogger<InstrumentRuntimeService> _logger;

    public InstrumentRuntimeService(
        InstrumentsPersistenceOptions options,
        IInstrumentUnitOfWork unitOfWork,
        IInstrumentReadQueries readQueries,
        ILogger<InstrumentRuntimeService>? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _readQueries = readQueries ?? throw new ArgumentNullException(nameof(readQueries));
        _logger = logger ?? NullLogger<InstrumentRuntimeService>.Instance;
    }

    public async Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(
        bool openGateImmediately = false,
        CancellationToken cancellationToken = default)
    {
        await using var tx = await _unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            await tx.Runtime.EnsureHostAndInstrumentSeededAsync(
                _options.DefaultDeviceHostId,
                _options.TransportMode,
                _options.DefaultInstrumentId,
                _options.DefaultInstrumentModel,
                _options.DefaultInstrumentSerialNumber,
                cancellationToken).ConfigureAwait(false);

            var existing = await tx.Runtime
                .LoadRuntimeSnapshotAsync(_options.DefaultInstrumentId, forUpdate: true, cancellationToken)
                .ConfigureAwait(false);

            if (existing is null)
            {
                var initialGate = openGateImmediately
                    ? InstrumentGateStates.Open
                    : InstrumentGateStates.BlockedReconciling;

                await tx.Runtime.InsertInitialRuntimeAsync(
                    _options.DefaultInstrumentId,
                    initialGate,
                    openGateImmediately ? null : "Awaiting initial DeviceHost handshake and reconciliation.",
                    cancellationToken).ConfigureAwait(false);
            }
            else if (InstrumentGatePolicy.ShouldResetToReconcilingOnRestart(existing, openGateImmediately))
            {
                // Server restart over an existing DB row MUST NEVER leave a prior Open gate open.
                // Revoke old permits and reconcile; restarting alone does not require operator confirmation.
                await tx.Runtime.ResetRuntimeToReconcilingOnRestartAsync(
                    _options.DefaultInstrumentId,
                    InstrumentGateStates.BlockedReconciling,
                    "Server restarted; awaiting DeviceHost reconciliation.",
                    cancellationToken).ConfigureAwait(false);
            }

            var snapshot = await tx.Runtime
                .LoadRuntimeSnapshotAsync(_options.DefaultInstrumentId, forUpdate: false, cancellationToken)
                .ConfigureAwait(false);

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return snapshot ?? throw new InvalidOperationException($"Failed to seed instrument runtime '{_options.DefaultInstrumentId}'.");
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        return _readQueries.GetRuntimeAsync(instrumentId, cancellationToken);
    }

    public Task<InstrumentOperationRecord?> GetOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty)
        {
            return Task.FromResult<InstrumentOperationRecord?>(null);
        }

        return _readQueries.GetOperationAsync(operationId, cancellationToken);
    }

    public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        return _readQueries.GetPendingConfirmationOperationsAsync(instrumentId, cancellationToken);
    }

    public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        return _readQueries.GetLatestConfirmationAsync(instrumentId, cancellationToken);
    }

    public async Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        long? hostGeneration = null,
        long? connectionGeneration = null,
        CancellationToken cancellationToken = default) =>
        (await UpdateGateStateCoreAsync(
            instrumentId,
            gateState,
            gateReason,
            requiresOperatorConfirmation,
            hostGeneration,
            connectionGeneration,
            expectedVersion: null,
            cancellationToken).ConfigureAwait(false))!;

    public Task<InstrumentRuntimeSnapshot?> TryUpdateRecoveryGateAsync(
        InstrumentRuntimeSnapshot expected,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        long hostGeneration,
        long connectionGeneration,
        CancellationToken cancellationToken = default) =>
        UpdateGateStateCoreAsync(
            expected.InstrumentId,
            gateState,
            gateReason,
            requiresOperatorConfirmation,
            hostGeneration,
            connectionGeneration,
            expected.Version,
            cancellationToken);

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

        await using var tx = await _unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await tx.Runtime
                .LoadRuntimeSnapshotAsync(instrumentId, forUpdate: true, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Instrument '{instrumentId}' not found.");

            if (expectedVersion.HasValue && current.Version != expectedVersion)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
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

            await tx.Runtime.UpdateRuntimeGateAsync(
                instrumentId,
                effectiveGateState,
                effectiveGateReason,
                effectiveRequiresConfirmation,
                shouldIncrementEpoch,
                hostGeneration,
                connectionGeneration,
                cancellationToken).ConfigureAwait(false);

            if (effectiveRequiresConfirmation && current.ActiveOperationId is { } affectedOpId &&
                effectiveGateState is InstrumentGateStates.BlockedCommunication or InstrumentGateStates.BlockedReconciling)
            {
                await tx.Runtime
                    .MarkOperationRequiresRecoveryConfirmationAsync(affectedOpId, detail: null, cancellationToken)
                    .ConfigureAwait(false);
            }

            var updated = await tx.Runtime
                .LoadRuntimeSnapshotAsync(instrumentId, forUpdate: false, cancellationToken)
                .ConfigureAwait(false);

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return updated!;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ArmOperationResult> TryArmOperationAsync(
        ArmOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var tx = await _unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await TryArmOperationCoreAsync(tx, request, cancellationToken).ConfigureAwait(false);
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
        catch (DuplicateInstrumentOperationException)
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return new ArmOperationResult(
                ArmOperationStatus.IdempotencyConflict,
                null,
                null,
                "Operation idempotency key conflicted with an existing operation.");
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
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

        await using var tx = _unitOfWork.Enlist(connection, transaction);
        try
        {
            return await TryArmOperationCoreAsync(tx, request, cancellationToken).ConfigureAwait(false);
        }
        catch (DuplicateInstrumentOperationException)
        {
            // Caller owns the enlisted transaction (ADR-0008); return conflict without rolling it back.
            return new ArmOperationResult(
                ArmOperationStatus.IdempotencyConflict,
                null,
                null,
                "Operation idempotency key conflicted with an existing operation.");
        }
    }

    private static async Task<ArmOperationResult> TryArmOperationCoreAsync(
        IInstrumentTransaction tx,
        ArmOperationRequest request,
        CancellationToken cancellationToken)
    {
        if (request.OperationId == Guid.Empty)
        {
            throw new ArgumentException("OperationId must not be empty.", nameof(request));
        }

        if (request.DeviceCommandId == Guid.Empty)
        {
            throw new ArgumentException("DeviceCommandId must not be empty.", nameof(request));
        }

        // Fixed row lock order step 2: lock instruments.instrument_runtime FOR UPDATE.
        var runtime = await tx.Runtime
            .LoadRuntimeSnapshotAsync(request.InstrumentId, forUpdate: true, cancellationToken)
            .ConfigureAwait(false);

        if (runtime is null)
        {
            return new ArmOperationResult(
                ArmOperationStatus.InstrumentNotFound,
                null,
                null,
                $"Instrument '{request.InstrumentId}' is not registered.");
        }

        var (armStatus, armDiagnostic) = InstrumentGatePolicy.EvaluateArmEligibility(runtime);
        if (armStatus != ArmOperationStatus.Armed)
        {
            return new ArmOperationResult(armStatus, null, runtime, armDiagnostic);
        }

        // Fixed row lock order step 3: insert into instruments.instrument_operations.
        var operation = await tx.Runtime
            .InsertArmedOperationAsync(request, runtime, cancellationToken)
            .ConfigureAwait(false);

        await tx.Runtime
            .SetActiveOperationAsync(request.InstrumentId, request.OperationId, cancellationToken)
            .ConfigureAwait(false);

        var updatedRuntime = await tx.Runtime
            .LoadRuntimeSnapshotAsync(request.InstrumentId, forUpdate: false, cancellationToken)
            .ConfigureAwait(false);

        return new ArmOperationResult(ArmOperationStatus.Armed, operation, updatedRuntime);
    }

    public async Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(
        AdvanceOperationStateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var tx = await _unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            // First find instrument_id so we can lock instrument_runtime BEFORE instrument_operations (fixed row lock order!).
            var instrumentId = await tx.Runtime
                .FindOperationInstrumentIdAsync(request.OperationId, cancellationToken)
                .ConfigureAwait(false);

            if (instrumentId is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new AdvanceOperationStateResult(
                    AdvanceOperationStatus.NotFound,
                    null,
                    $"Operation '{request.OperationId:D}' not found.");
            }

            // Lock instrument_runtime FOR UPDATE first (fixed lock order).
            var runtime = await tx.Runtime
                .LoadRuntimeSnapshotAsync(instrumentId, forUpdate: true, cancellationToken)
                .ConfigureAwait(false);

            // Lock instrument_operations FOR UPDATE second (fixed lock order).
            var currentOp = await tx.Runtime
                .LockOperationAsync(request.OperationId, cancellationToken)
                .ConfigureAwait(false);

            if (currentOp is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new AdvanceOperationStateResult(AdvanceOperationStatus.NotFound, null);
            }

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
            var updatedOp = await tx.Runtime
                .UpdateOperationStateAsync(request, targetStateStr, markRecoveryConfirm, cancellationToken)
                .ConfigureAwait(false);

            if (request.TargetState == InstrumentOperationState.Unknown)
            {
                // Unknown operation blocks new acceptance until partial .sp settles (active slot cleared) and operator confirms once.
                await tx.Runtime.UpdateRuntimeOnUnknownOperationAsync(
                    instrumentId,
                    InstrumentGateStates.BlockedUnknownOperation,
                    request.StatusDetail ?? $"Operation '{request.OperationId:D}' entered Unknown state.",
                    cancellationToken).ConfigureAwait(false);
            }
            else if (request.TargetState is InstrumentOperationState.Completed or InstrumentOperationState.Interrupted or InstrumentOperationState.Failed)
            {
                // Clear active_operation_id if this operation was the active one; if recovery confirmation is required and gate was Open, close gate.
                var shouldCloseGate = request.RequiresRecoveryConfirmation &&
                    runtime is not null &&
                    string.Equals(runtime.GateState, InstrumentGateStates.Open, StringComparison.Ordinal);

                await tx.Runtime.UpdateRuntimeOnTerminalOperationAsync(
                    instrumentId,
                    request.OperationId,
                    shouldCloseGate,
                    InstrumentGateStates.BlockedOperatorConfirmation,
                    request.StatusDetail,
                    request.RequiresRecoveryConfirmation,
                    cancellationToken).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new AdvanceOperationStateResult(AdvanceOperationStatus.Updated, updatedOp);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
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

        await using var tx = await _unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            var runtime = await tx.Runtime
                .LoadRuntimeSnapshotAsync(request.InstrumentId, forUpdate: true, cancellationToken)
                .ConfigureAwait(false);

            if (runtime is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TechnicalConfirmationResult(
                    TechnicalConfirmationStatus.NotFound,
                    null,
                    null,
                    $"Instrument '{request.InstrumentId}' not found.");
            }

            // Lock pending confirmation operations in fixed lock order (instrument_runtime -> instrument_operations).
            var pendingOpIds = await tx.Runtime
                .LockPendingConfirmationOperationIdsAsync(request.InstrumentId, cancellationToken)
                .ConfigureAwait(false);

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

            await tx.Runtime.ApplyTechnicalConfirmationRuntimeUpdateAsync(
                request.InstrumentId,
                InstrumentGateStates.BlockedReconciling,
                request.ExpectedRuntimeVersion,
                resultingVersion,
                cancellationToken).ConfigureAwait(false);

            var confirmedAtUtc = await tx.Runtime.InsertTechnicalConfirmationAsync(
                confirmationId,
                request.InstrumentId,
                request.OperatorName.Trim(),
                request.Reason.Trim(),
                request.ExpectedRuntimeVersion,
                resultingVersion,
                cancellationToken).ConfigureAwait(false);

            foreach (var opId in pendingOpIds)
            {
                await tx.Runtime
                    .InsertTechnicalConfirmationOperationAsync(confirmationId, opId, cancellationToken)
                    .ConfigureAwait(false);
            }

            var updated = await tx.Runtime
                .LoadRuntimeSnapshotAsync(request.InstrumentId, forUpdate: false, cancellationToken)
                .ConfigureAwait(false);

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
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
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

        await using var tx = await _unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = await tx.Runtime
                .ReleaseActiveOperationSlotAsync(instrumentId, operationId, cancellationToken)
                .ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return rows > 0;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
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

        await using var tx = await _unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            await tx.Runtime
                .MarkOperationRequiresRecoveryConfirmationAsync(operationId, detail, cancellationToken)
                .ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operationIds);
        var validIds = operationIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (validIds.Length == 0)
        {
            return Task.FromResult(new ConfirmedOperationsBackfillResult([]));
        }

        return _readQueries.GetConfirmedOperationIntersectionAsync(validIds, cancellationToken);
    }

    public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operationIds);
        var validIds = operationIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (validIds.Length == 0)
        {
            return Task.FromResult<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>>(
                new Dictionary<Guid, TechnicalConfirmationSummary>());
        }

        return _readQueries.GetConfirmationsByOperationIdsAsync(validIds, cancellationToken);
    }
}
