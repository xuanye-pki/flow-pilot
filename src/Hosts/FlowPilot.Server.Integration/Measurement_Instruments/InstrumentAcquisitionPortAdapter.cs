using System.Buffers.Binary;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Server.Integration;

/// <summary>
/// Implements Measurement's IAcquisitionInstrumentPort using Instruments' public Contracts ONLY.
/// </summary>
internal sealed class InstrumentAcquisitionPortAdapter(
    IInstrumentRuntimeService runtimeService,
    IDeviceHostGateway deviceHostGateway,
    IWorkstationInstrumentService? workstation = null) : IAcquisitionInstrumentPort
{
    public string? GetReconciliationInstrumentId(string defaultInstrumentId) =>
        workstation is null ? defaultInstrumentId : workstation.Selection.ActiveInstrumentId;

    public async Task<ArmInstrumentOperationOutcome> TryArmOperationInTransactionAsync(
        DbConnection connection,
        DbTransaction transaction,
        ArmInstrumentOperationCommand command,
        CancellationToken cancellationToken = default)
    {
        var boundSession = deviceHostGateway.GetSessionSnapshot();
        if (!boundSession.CanAcceptNewOrdinaryWork || !boundSession.CanExecuteNewScan ||
            (workstation is not null && (command.InstrumentId != workstation.Selection.ActiveInstrumentId ||
                                        command.InstrumentId != boundSession.SelectedInstrumentId)))
        {
            return new ArmInstrumentOperationOutcome(
                PortArmStatus.GateClosed, boundSession.AuthorityEpoch, 0,
                boundSession.BlockingReasons?.FirstOrDefault()?.Summary ??
                boundSession.LastGateReason ?? "Current DeviceHost recovery verification is incomplete.");
        }

        var result = await runtimeService.TryArmOperationInTransactionAsync(
            connection,
            transaction,
            new ArmOperationRequest(
                command.OperationId,
                command.InstrumentId,
                command.DeviceCommandId,
                command.ActionType,
                command.ActionVersion,
                command.SemanticDigest,
                ConnectionSessionId: boundSession.ConnectionSessionId,
                AccessSessionId: boundSession.AccessSessionId),
            cancellationToken).ConfigureAwait(false);

        var status = result.Status switch
        {
            ArmOperationStatus.Armed => PortArmStatus.Armed,
            ArmOperationStatus.GateClosed => PortArmStatus.GateClosed,
            ArmOperationStatus.InstrumentBusy => PortArmStatus.InstrumentBusy,
            ArmOperationStatus.UnknownOperationBlocking => PortArmStatus.UnknownOperationBlocking,
            ArmOperationStatus.InstrumentNotFound => PortArmStatus.InstrumentNotFound,
            ArmOperationStatus.IdempotencyConflict => PortArmStatus.IdempotencyConflict,
            _ => PortArmStatus.GateClosed,
        };

        return new ArmInstrumentOperationOutcome(
            status,
            result.Operation?.AuthorityEpoch ?? result.Runtime?.AuthorityEpoch ?? 0,
            result.Operation?.Version ?? 0,
            result.DiagnosticMessage);
    }

    public async Task<InstrumentOperationEvidence?> GetOperationEvidenceAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        var op = await runtimeService.GetOperationAsync(operationId, cancellationToken).ConfigureAwait(false);
        if (op is null)
        {
            return null;
        }

        return new InstrumentOperationEvidence(
            op.OperationId,
            op.InstrumentId,
            op.DeviceCommandId,
            op.AuthorityEpoch,
            op.HostGeneration,
            op.ConnectionGeneration,
            MapFromInstrumentState(op.State),
            op.Version,
            op.StatusDetail,
            op.ConnectionSessionId,
            op.AccessSessionId);
    }

    public async Task<DispatchInstrumentScanOutcome> DispatchScanAsync(
        DispatchInstrumentScanCommand command,
        CancellationToken cancellationToken = default)
    {
        var opticalSetup = BuildOpticalSetupParameters(command);

        try
        {
            var result = await deviceHostGateway.DispatchPassiveScanAsync(
                new PassiveScanCommandRequest(
                    OperationId: command.OperationId.ToString("D"),
                    DeviceCommandId: command.DeviceCommandId.ToString("D"),
                    ActionType: command.ActionType,
                    ActionVersion: command.ActionVersion.ToString(CultureInfo.InvariantCulture),
                    SemanticDigest: command.SemanticDigest,
                    StartWavelengthNm: command.StartWavelengthNm,
                    EndWavelengthNm: command.EndWavelengthNm,
                    IntervalNm: command.IntervalNm,
                    ScanSpeedCode: command.ScanSpeedCode,
                    ExpectedConnectionSessionId: command.ExpectedConnectionSessionId ?? string.Empty,
                    ExpectedAccessSessionId: command.ExpectedAccessSessionId ?? string.Empty,
                    AuthorityEpoch: command.AuthorityEpoch,
                    OpticalSetup: opticalSetup,
                    SampleLabel: command.SampleLabel),
                cancellationToken).ConfigureAwait(false);

            var status = result.Status switch
            {
                DeviceCommandStatus.Accepted => PortDispatchStatus.Accepted,
                DeviceCommandStatus.IdempotentReplay => PortDispatchStatus.IdempotentReplay,
                DeviceCommandStatus.StalePermit => PortDispatchStatus.RejectedNotExecuted,
                DeviceCommandStatus.InstrumentDisconnected => PortDispatchStatus.TransientCommunicationError,
                _ when result.ExecutionState == DeviceOperationState.NotExecuted => PortDispatchStatus.RejectedNotExecuted,
                _ => PortDispatchStatus.TransientCommunicationError,
            };

            return new DispatchInstrumentScanOutcome(
                status,
                result.HostGeneration,
                result.ConnectionGeneration,
                result.Detail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Timeout or transport error NEVER proves the physical command failed.
            return new DispatchInstrumentScanOutcome(
                PortDispatchStatus.TransientCommunicationError,
                HostGeneration: 0,
                ConnectionGeneration: 0,
                Detail: ex.Message);
        }
    }

    private static OpticalSetupCommandParameters? BuildOpticalSetupParameters(DispatchInstrumentScanCommand command)
    {
        var hasAnyOpticalField =
            command.SlitPositionIndex.HasValue ||
            command.SlitBandwidthNm.HasValue ||
            command.UvLampEnabled.HasValue ||
            command.VisibleLampEnabled.HasValue ||
            command.LampSwitchWavelengthNm.HasValue;

        if (!hasAnyOpticalField)
        {
            return null;
        }

        if (command.SlitPositionIndex is not { } slitPositionIndex)
        {
            throw new ArgumentException("Optical setup requires an explicit SlitPositionIndex.", nameof(command));
        }

        if (command.SlitBandwidthNm is not { } slitBandwidthNm || !double.IsFinite(slitBandwidthNm))
        {
            throw new ArgumentException("Optical setup requires an explicit finite SlitBandwidthNm.", nameof(command));
        }

        if (command.UvLampEnabled is not { } uvLampEnabled)
        {
            throw new ArgumentException("Optical setup requires an explicit UvLampEnabled flag.", nameof(command));
        }

        if (command.VisibleLampEnabled is not { } visibleLampEnabled)
        {
            throw new ArgumentException("Optical setup requires an explicit VisibleLampEnabled flag.", nameof(command));
        }

        if (uvLampEnabled && visibleLampEnabled && command.LampSwitchWavelengthNm is null)
        {
            throw new ArgumentException("Dual-lamp optical setup requires an explicit LampSwitchWavelengthNm.", nameof(command));
        }

        if (string.IsNullOrWhiteSpace(command.MeasurementMode))
        {
            throw new ArgumentException("Optical setup requires an explicit MeasurementMode.", nameof(command));
        }

        return new OpticalSetupCommandParameters(
            SlitPositionIndex: slitPositionIndex,
            SlitBandwidthNm: slitBandwidthNm,
            UvLampEnabled: uvLampEnabled,
            VisibleLampEnabled: visibleLampEnabled,
            LampSwitchWavelengthNm: command.LampSwitchWavelengthNm,
            MeasurementMode: command.MeasurementMode);
    }

    public async Task<StopInstrumentScanOutcome> DispatchStopAsync(
        StopInstrumentScanCommand command,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await deviceHostGateway.DispatchStopAsync(
                new DeviceStopRequest(
                    command.StopOperationId.ToString("D"),
                    command.TargetOperationId.ToString("D"),
                    command.Reason,
                    PriorityUrgent: true),
                cancellationToken).ConfigureAwait(false);

            var status = result.Status switch
            {
                DeviceStopStatus.Stopped => PortStopStatus.Stopped,
                DeviceStopStatus.AlreadyCompleted => PortStopStatus.AlreadyCompleted,
                DeviceStopStatus.TargetNotFound => PortStopStatus.TargetNotFound,
                DeviceStopStatus.TimedOutIsolated => PortStopStatus.TimedOutIsolated,
                DeviceStopStatus.StopLogDegradedStopped => PortStopStatus.StopLogDegradedStopped,
                _ => PortStopStatus.Failed,
            };

            return new StopInstrumentScanOutcome(status, result.EvidenceGap, result.ObservedPoints, result.Detail);
        }
        catch (InvalidOperationException ex)
        {
            return new StopInstrumentScanOutcome(PortStopStatus.DeviceUnavailable, EvidenceGap: true, ObservedPoints: 0, Detail: ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new StopInstrumentScanOutcome(PortStopStatus.Failed, EvidenceGap: true, ObservedPoints: 0, Detail: ex.Message);
        }
    }

    public async Task<QueryInstrumentOperationOutcome> QueryOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await deviceHostGateway.QueryOperationAsync(
                operationId.ToString("D"),
                cancellationToken).ConfigureAwait(false);

            var deviceEvidence = result.OpticalEvidence is { } ev
                ? new OpticalVerificationEvidence(
                    ev.Stage,
                    ev.BlockingReason,
                    ev.SlitApplied,
                    ev.VerifiedSlitPositionIndex,
                    ev.VerifiedSlitBandwidthNm,
                    ev.LampsApplied,
                    ev.VerifiedUvLampEnabled,
                    ev.VerifiedVisibleLampEnabled,
                    ev.LampSwitchApplied,
                    ev.VerifiedLampSwitchWavelengthNm,
                    ev.SpeedApplied,
                    ev.VerifiedScanSpeedCode,
                    ev.ReadinessVerified,
                    ev.BaselineOrReferenceVerified,
                    ev.UnverifiedFields,
                    ev.ObservedAtUtc)
                : null;

            return new QueryInstrumentOperationOutcome(
                Reachable: true,
                Found: result.Found,
                ExecutionState: MapFromDeviceState(result.ExecutionState),
                HostGeneration: result.HostGeneration,
                ConnectionGeneration: result.ConnectionGeneration,
                ObservedPoints: result.ObservedPoints,
                UnackedChunkCount: result.UnackedChunkCount,
                EvidenceGap: result.EvidenceGap,
                Detail: result.Detail,
                RequiresRecoveryConfirmation: result.RequiresRecoveryConfirmation,
                DeviceEvidence: deviceEvidence);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new QueryInstrumentOperationOutcome(
                Reachable: false,
                Found: false,
                ExecutionState: PortOperationExecutionState.Running,
                HostGeneration: 0,
                ConnectionGeneration: 0,
                ObservedPoints: 0,
                UnackedChunkCount: 0,
                EvidenceGap: false,
                Detail: ex.Message);
        }
    }

    public async Task<FetchSpoolBatchOutcome> FetchSpoolChunksAsync(
        Guid operationId,
        string streamId,
        uint fromChunkIndex,
        uint maxChunks = 64,
        uint maxBytes = 1024 * 1024,
        string? measurementMode = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var batch = await deviceHostGateway.FetchSpoolChunksAsync(
                operationId.ToString("D"),
                streamId,
                fromChunkIndex,
                maxChunks,
                maxBytes,
                cancellationToken).ConfigureAwait(false);

            var decoded = new List<DecodedSpoolChunk>(batch.Chunks.Count);
            foreach (var chunk in batch.Chunks)
            {
                VerifyChunkDigest(chunk.Payload, chunk.ChunkDigest, operationId, chunk.StreamId, chunk.ChunkIndex);
                var points = DecodeRawPhoenixPoints(chunk.Payload, (int)chunk.PointCount, measurementMode);
                decoded.Add(new DecodedSpoolChunk(
                    chunk.StreamId,
                    chunk.ChunkIndex,
                    chunk.StartPointIndex,
                    chunk.PointCount,
                    points,
                    chunk.IsFinalChunk));
            }

            return new FetchSpoolBatchOutcome(
                Reachable: true,
                Chunks: decoded,
                HasMore: batch.HasMore,
                TotalUnackedRemaining: batch.TotalUnackedRemaining);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new FetchSpoolBatchOutcome(
                Reachable: false,
                Chunks: [],
                HasMore: false,
                TotalUnackedRemaining: 0,
                Detail: ex.Message);
        }
    }

    public async Task<AckSpoolRangeOutcome> AckSpoolRangeAsync(
        Guid operationId,
        string streamId,
        uint fromChunkIndex,
        uint toChunkIndexInclusive,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var ack = await deviceHostGateway.AckSpoolRangeAsync(
                operationId.ToString("D"),
                streamId,
                fromChunkIndex,
                toChunkIndexInclusive,
                cancellationToken).ConfigureAwait(false);

            return new AckSpoolRangeOutcome(ack.Accepted, ack.DeletedCount, ack.Detail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AckSpoolRangeOutcome(false, 0, ex.Message);
        }
    }

    public async Task<AdvanceInstrumentOperationOutcome> AdvanceOperationStateAsync(
        AdvanceInstrumentOperationCommand command,
        CancellationToken cancellationToken = default)
    {
        var result = await runtimeService.TryAdvanceOperationAsync(
            new AdvanceOperationStateRequest(
                command.OperationId,
                MapToInstrumentState(command.TargetState),
                command.ExpectedVersion,
                command.ExpectedAuthorityEpoch,
                command.HostGeneration,
                command.ConnectionGeneration,
                command.StatusDetail,
                command.RequiresRecoveryConfirmation),
            cancellationToken).ConfigureAwait(false);

        return new AdvanceInstrumentOperationOutcome(
            result.Status == AdvanceOperationStatus.Updated,
            result.DiagnosticMessage);
    }

    public Task<bool> ReleaseActiveOperationSlotAsync(
        string instrumentId,
        Guid operationId,
        CancellationToken cancellationToken = default)
        => runtimeService.ReleaseActiveOperationSlotAsync(instrumentId, operationId, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, RecoveryConfirmationInfo>> GetRecoveryConfirmationsByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default)
    {
        var summaries = await runtimeService.GetConfirmationsByOperationIdsAsync(operationIds, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<Guid, RecoveryConfirmationInfo>(summaries.Count);
        foreach (var kvp in summaries)
        {
            result[kvp.Key] = new RecoveryConfirmationInfo(
                kvp.Value.ConfirmationId,
                kvp.Value.OperatorName,
                kvp.Value.Reason,
                kvp.Value.ConfirmedAtUtc);
        }

        return result;
    }

    public async Task<ReconciliationCompletionOutcome> TryCompleteReconciliationAsync(
        string instrumentId,
        bool hasPendingAcquisitions,
        CancellationToken cancellationToken = default)
    {
        var runtime = await runtimeService.GetRuntimeAsync(instrumentId, cancellationToken).ConfigureAwait(false);
        if (runtime is null)
        {
            return new ReconciliationCompletionOutcome(false, null, null);
        }

        var session = deviceHostGateway.GetSessionSnapshot();
        if (!session.ControlStreamConnected || !session.SpectrumStreamConnected ||
            (workstation is not null && (instrumentId != workstation.Selection.ActiveInstrumentId ||
                                        instrumentId != session.SelectedInstrumentId)) ||
            session.RecoveryRevocationPending ||
            (runtime.GateState == InstrumentGateStates.Open && session.CanAcceptNewOrdinaryWork))
        {
            return new ReconciliationCompletionOutcome(false, runtime.GateState, runtime.GateReason);
        }

        if (runtime.GateState is InstrumentGateStates.Open or InstrumentGateStates.BlockedCommunication)
        {
            var waiting = await runtimeService.TryUpdateRecoveryGateAsync(runtime, InstrumentGateStates.BlockedReconciling,
                "Verifying the current DeviceHost session and original operations.",
                runtime.RequiresOperatorConfirmation, session.HostGeneration, session.ConnectionGeneration,
                cancellationToken).ConfigureAwait(false);
            return new ReconciliationCompletionOutcome(waiting is not null, waiting?.GateState, waiting?.GateReason);
        }

        if (hasPendingAcquisitions)
        {
            return new ReconciliationCompletionOutcome(false, runtime.GateState, runtime.GateReason);
        }

        var liveState = await deviceHostGateway.QueryHostSessionStateAsync(cancellationToken).ConfigureAwait(false);
        if (!liveState.Reachable ||
            !liveState.InstrumentConnected ||
            liveState.InstrumentLinkState != InstrumentLinkState.Connected ||
            liveState.InstrumentState != "Idle" ||
            liveState.PendingSpoolChunks > 0 ||
            !string.IsNullOrWhiteSpace(liveState.ActiveOperationId))
        {
            return new ReconciliationCompletionOutcome(false, runtime.GateState, runtime.GateReason);
        }

        if (!session.IsSameRecoverySession(deviceHostGateway.GetSessionSnapshot()) ||
            liveState.BlockingReasons is null || liveState.BlockingReasons.Any(r => !r.AllowsRecoveryConfirmation))
        {
            return new ReconciliationCompletionOutcome(false, runtime.GateState, runtime.GateReason);
        }

        // Crash-window recovery: if Server previously crashed after Acquisition reached terminal state
        // but before ReleaseActiveOperationSlotAsync cleared active_operation_id, release the terminal slot now.
        if (runtime.ActiveOperationId is { } staleActiveOpId)
        {
            var activeOp = await runtimeService.GetOperationAsync(staleActiveOpId, cancellationToken).ConfigureAwait(false);
            var isTerminalOp = activeOp is null || activeOp.State is
                InstrumentOperationState.Completed or
                InstrumentOperationState.Interrupted or
                InstrumentOperationState.Failed or
                InstrumentOperationState.Unknown;

            if (!isTerminalOp)
            {
                return new ReconciliationCompletionOutcome(false, runtime.GateState, runtime.GateReason);
            }

            await runtimeService.ReleaseActiveOperationSlotAsync(instrumentId, staleActiveOpId, cancellationToken).ConfigureAwait(false);
            runtime = await runtimeService.GetRuntimeAsync(instrumentId, cancellationToken).ConfigureAwait(false);
            if (runtime is null || runtime.ActiveOperationId is not null)
            {
                return new ReconciliationCompletionOutcome(false, runtime?.GateState, runtime?.GateReason);
            }
        }

        var localRecoveryIds = liveState.LocalRecoveryOperationIds ?? [];
        var saved = localRecoveryIds.Count == 0
            ? null
            : await runtimeService.GetConfirmationsByOperationIdsAsync(localRecoveryIds, cancellationToken).ConfigureAwait(false);
        foreach (var operationId in localRecoveryIds.Where(id => saved?.ContainsKey(id) != true))
        {
            var operation = await runtimeService.GetOperationAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (operation is { RequiresRecoveryConfirmation: false } && operation.InstrumentId == instrumentId)
            {
                await runtimeService.MarkOperationRequiresRecoveryConfirmationAsync(operationId,
                    operation.StatusDetail, cancellationToken).ConfigureAwait(false);
            }
        }

        var pendingConfirmations = await runtimeService.GetPendingConfirmationOperationsAsync(
            instrumentId, cancellationToken).ConfigureAwait(false);
        var hostRequiresConfirmation = session.RequiresOperatorConfirmation ||
            localRecoveryIds.Count > 0 ||
            liveState.BlockingReasons.Any(r => r.Code is
                HostBlockingReasonCode.RecoveryConfirmationRequired or HostBlockingReasonCode.UnconfirmedUnknownOperation);
        TechnicalConfirmationSummary? savedConfirmation = null;
        if (!runtime.RequiresOperatorConfirmation && pendingConfirmations.Count == 0 && hostRequiresConfirmation)
        {
            if (saved is not null)
            {
                var group = saved.Where(entry => entry.Value.InstrumentId == instrumentId)
                    .GroupBy(entry => entry.Value.ConfirmationId).FirstOrDefault();
                if (group is not null)
                {
                    savedConfirmation = group.First().Value with { ConfirmedOperationIds = group.Select(entry => entry.Key).ToArray() };
                }
            }
            else
            {
                var latest = await runtimeService.GetLatestConfirmationAsync(instrumentId, cancellationToken).ConfigureAwait(false);
                if (latest?.ResultingRuntimeVersion == runtime.Version)
                {
                    savedConfirmation = latest;
                }
            }
        }

        if (runtime.HasUnknownOperation || pendingConfirmations.Count > 0 || runtime.RequiresOperatorConfirmation ||
            (hostRequiresConfirmation && savedConfirmation is null))
        {
            var state = runtime.HasUnknownOperation
                ? InstrumentGateStates.BlockedUnknownOperation
                : InstrumentGateStates.BlockedOperatorConfirmation;
            var updatedForConfirmation = runtime.GateState == state && runtime.RequiresOperatorConfirmation
                ? runtime
                : await runtimeService.TryUpdateRecoveryGateAsync(
                    runtime, state, "Reconciliation complete; operator PreSecurityTechnicalConfirmation required.",
                    true, session.HostGeneration, session.ConnectionGeneration, cancellationToken).ConfigureAwait(false);
            var ready = updatedForConfirmation is not null && deviceHostGateway.TryMarkRecoveryReadyForConfirmation(session);
            return new ReconciliationCompletionOutcome(ready && updatedForConfirmation != runtime,
                updatedForConfirmation?.GateState, updatedForConfirmation?.GateReason);
        }

        if (!hostRequiresConfirmation && (runtime.HostGeneration != session.HostGeneration ||
            runtime.ConnectionGeneration != session.ConnectionGeneration))
        {
            await runtimeService.TryUpdateRecoveryGateAsync(runtime, InstrumentGateStates.BlockedReconciling,
                runtime.GateReason, false, session.HostGeneration, session.ConnectionGeneration, cancellationToken)
                .ConfigureAwait(false);
            return new ReconciliationCompletionOutcome(false, runtime.GateState, runtime.GateReason);
        }

        if (!deviceHostGateway.SynchronizeRecoveryAcceptance(session, runtime.AuthorityEpoch, savedConfirmation) ||
            !liveState.CanExecuteNewScan)
        {
            return new ReconciliationCompletionOutcome(false, runtime.GateState, runtime.GateReason);
        }

        var opened = await runtimeService.TryUpdateRecoveryGateAsync(runtime, InstrumentGateStates.Open, null,
            false, session.HostGeneration, session.ConnectionGeneration, cancellationToken).ConfigureAwait(false);
        if (opened?.CanAcceptNewWork == true &&
            deviceHostGateway.TryReopenAcceptanceAfterReconciliation(session, opened.AuthorityEpoch))
        {
            return new ReconciliationCompletionOutcome(true, opened.GateState, opened.GateReason);
        }

        if (opened?.CanAcceptNewWork == true)
        {
            await runtimeService.TryUpdateRecoveryGateAsync(opened, InstrumentGateStates.BlockedReconciling,
                "DeviceHost recovery evidence changed; verifying the current session.",
                false, session.HostGeneration, session.ConnectionGeneration, cancellationToken).ConfigureAwait(false);
        }

        return new ReconciliationCompletionOutcome(false, runtime.GateState, runtime.GateReason);
    }

    internal static void VerifyChunkDigest(
        byte[] payload,
        string? expectedDigest,
        Guid operationId,
        string streamId,
        uint chunkIndex)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (string.IsNullOrWhiteSpace(expectedDigest))
        {
            throw new InvalidDataException(
                $"Missing ChunkDigest for raw spool chunk ({operationId:D}, {streamId}, {chunkIndex}).");
        }

        var actualDigest = Convert.ToHexStringLower(SHA256.HashData(payload));
        if (!string.Equals(actualDigest, expectedDigest.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Raw spool chunk digest mismatch for ({operationId:D}, {streamId}, {chunkIndex}): expected '{expectedDigest}', actual '{actualDigest}'.");
        }
    }

    /// <summary>
    /// Decodes raw 12-byte little-endian (float WavelengthNm, int SampleAdc, int ReferenceAdc) tuples
    /// preserving the exact discrete instrument wavelength coordinate without snapping to any uniform grid.
    /// Validates exact byte length (expectedPointCount * 12) and never silently fabricates 0.0 for non-positive ADC values.
    /// </summary>
    internal static IReadOnlyList<SpectrumPointDto> DecodeRawPhoenixPoints(
        byte[] payload,
        int expectedPointCount,
        string? measurementMode = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (expectedPointCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedPointCount), "Expected point count must not be negative.");
        }

        const int bytesPerPoint = 12;
        var expectedByteLength = checked(expectedPointCount * bytesPerPoint);
        if (payload.Length != expectedByteLength)
        {
            throw new InvalidDataException(
                $"Raw Phoenix spool chunk byte length mismatch: expected {expectedByteLength} bytes for {expectedPointCount} point(s), got {payload.Length} bytes.");
        }

        var points = new SpectrumPointDto[expectedPointCount];
        var span = payload.AsSpan();

        for (var i = 0; i < expectedPointCount; i++)
        {
            var offset = i * bytesPerPoint;
            var wavelengthNm = (double)BinaryPrimitives.ReadSingleLittleEndian(span.Slice(offset, 4));
            var sampleAdc = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(offset + 4, 4));
            var referenceAdc = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(offset + 8, 4));

            // Never fabricate 0.0 for invalid ADC pairs; preserve honest IEEE-754 NaN.
            var signalValue = PhoenixSpectrumQuantityConverter.ConvertAdcPair(sampleAdc, referenceAdc, measurementMode);

            points[i] = new SpectrumPointDto(wavelengthNm, signalValue);
        }

        return points;
    }

    private static PortOperationExecutionState MapFromInstrumentState(InstrumentOperationState state) => state switch
    {
        InstrumentOperationState.Prepared => PortOperationExecutionState.Prepared,
        InstrumentOperationState.Armed => PortOperationExecutionState.Armed,
        InstrumentOperationState.Running => PortOperationExecutionState.Running,
        InstrumentOperationState.Completed => PortOperationExecutionState.Completed,
        InstrumentOperationState.Interrupted => PortOperationExecutionState.Interrupted,
        InstrumentOperationState.Failed => PortOperationExecutionState.Failed,
        _ => PortOperationExecutionState.Unknown,
    };

    private static InstrumentOperationState MapToInstrumentState(PortOperationExecutionState state) => state switch
    {
        PortOperationExecutionState.Prepared => InstrumentOperationState.Prepared,
        PortOperationExecutionState.Armed => InstrumentOperationState.Armed,
        PortOperationExecutionState.Running => InstrumentOperationState.Running,
        PortOperationExecutionState.Completed => InstrumentOperationState.Completed,
        PortOperationExecutionState.Interrupted => InstrumentOperationState.Interrupted,
        PortOperationExecutionState.Failed or PortOperationExecutionState.NotExecuted => InstrumentOperationState.Failed,
        _ => InstrumentOperationState.Unknown,
    };

    private static PortOperationExecutionState MapFromDeviceState(DeviceOperationState state) => state switch
    {
        DeviceOperationState.PreInvokeJournaled or DeviceOperationState.InFlight => PortOperationExecutionState.Running,
        DeviceOperationState.Completed => PortOperationExecutionState.Completed,
        DeviceOperationState.Interrupted => PortOperationExecutionState.Interrupted,
        DeviceOperationState.Failed or DeviceOperationState.SemanticConflict => PortOperationExecutionState.Failed,
        DeviceOperationState.NotExecuted => PortOperationExecutionState.NotExecuted,
        _ => PortOperationExecutionState.Unknown,
    };
}
