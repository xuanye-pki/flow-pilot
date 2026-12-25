using System.Text.Json;
using FlowPilot.Modules.Measurement.Application.Ports;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Measurement.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowPilot.Modules.Measurement.Infrastructure;

internal sealed class MeasurementAcquisitionService : IMeasurementAcquisitionService
{
    private const string PrimaryStreamId = "primary";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly MeasurementPersistenceOptions _persistenceOptions;
    private readonly MeasurementAdvancementOptions _advancementOptions;
    private readonly IMeasurementUnitOfWork _unitOfWork;
    private readonly IMeasurementReadQueries _readQueries;
    private readonly IAcquisitionInstrumentPort _instrumentPort;
    private readonly IAcquisitionScientificDataPort _scientificDataPort;
    private readonly ISignalDispatcher _signalDispatcher;
    private readonly IAcquisitionEventPublisher _eventPublisher;
    private readonly IMethodRevisionLookupPort? _methodRevisionLookup;
    private readonly ILogger<MeasurementAcquisitionService> _logger;

    public MeasurementAcquisitionService(
        MeasurementPersistenceOptions persistenceOptions,
        MeasurementAdvancementOptions advancementOptions,
        IMeasurementUnitOfWork unitOfWork,
        IMeasurementReadQueries readQueries,
        IAcquisitionInstrumentPort instrumentPort,
        IAcquisitionScientificDataPort scientificDataPort,
        ISignalDispatcher signalDispatcher,
        IAcquisitionEventPublisher? eventPublisher = null,
        ILogger<MeasurementAcquisitionService>? logger = null,
        IMethodRevisionLookupPort? methodRevisionLookup = null)
    {
        _persistenceOptions = persistenceOptions ?? throw new ArgumentNullException(nameof(persistenceOptions));
        _advancementOptions = advancementOptions ?? throw new ArgumentNullException(nameof(advancementOptions));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _readQueries = readQueries ?? throw new ArgumentNullException(nameof(readQueries));
        _instrumentPort = instrumentPort ?? throw new ArgumentNullException(nameof(instrumentPort));
        _scientificDataPort = scientificDataPort ?? throw new ArgumentNullException(nameof(scientificDataPort));
        _signalDispatcher = signalDispatcher ?? throw new ArgumentNullException(nameof(signalDispatcher));
        _eventPublisher = eventPublisher ?? NoOpAcquisitionEventPublisher.Instance;
        _logger = logger ?? NullLogger<MeasurementAcquisitionService>.Instance;
        _methodRevisionLookup = methodRevisionLookup;
    }

    public async Task<StartAcquisitionResult> StartAcquisitionAsync(
        StartAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        PassiveScanMethodSnapshot methodSnapshot;
        if (request.MethodRevisionId is { } methodRevisionId)
        {
            if (methodRevisionId == Guid.Empty || _methodRevisionLookup is null)
            {
                return new StartAcquisitionResult(
                    StartAcquisitionStatus.MethodRevisionNotFound,
                    null,
                    "未找到已发布的方法修订。");
            }

            var lookup = await _methodRevisionLookup
                .LookupRevisionAsync(methodRevisionId, cancellationToken)
                .ConfigureAwait(false);

            if (lookup.Status == MethodRevisionLookupStatus.DraftOnly)
            {
                return new StartAcquisitionResult(
                    StartAcquisitionStatus.MethodRevisionNotPublished,
                    null,
                    "指定标识对应尚未发布的方法草稿，仅已发布修订可用于采集。");
            }

            if (lookup.Status != MethodRevisionLookupStatus.Published || lookup.RevisionId != methodRevisionId)
            {
                return new StartAcquisitionResult(
                    StartAcquisitionStatus.MethodRevisionNotFound,
                    null,
                    "未找到已发布的方法修订。");
            }

            var revisionError = PassiveScanMethodRules.ValidateMethodRevision(lookup);
            if (revisionError is not null)
            {
                return new StartAcquisitionResult(StartAcquisitionStatus.InvalidParameters, null, revisionError);
            }

            methodSnapshot = PassiveScanMethodRules.CreateSnapshotFromMethodRevision(lookup);
        }
        else
        {
            var validationError = PassiveScanMethodRules.ValidateParameters(request);
            if (validationError is not null)
            {
                return new StartAcquisitionResult(StartAcquisitionStatus.InvalidParameters, null, validationError);
            }

            methodSnapshot = PassiveScanMethodRules.CreateSnapshot(request);
        }

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : request.IdempotencyKey.Trim();
        var instrumentId = string.IsNullOrWhiteSpace(request.InstrumentId)
            ? _persistenceOptions.DefaultInstrumentId
            : request.InstrumentId.Trim();

        var expectedPoints = methodSnapshot.ExpectedPointCount;
        var semanticDigest = methodSnapshot.SemanticDigest;
        var snapshotJson = JsonSerializer.Serialize(methodSnapshot, JsonOptions);
        var sampleLabel = string.IsNullOrWhiteSpace(request.SampleLabel) ? null : request.SampleLabel.Trim();

        await using var tx = await _unitOfWork.BeginAsync(ct: cancellationToken).ConfigureAwait(false);
        try
        {
            // Fixed row lock order step 1: measurement.acquisition_requests / measurement.acquisitions.
            var existingRequest = await tx.Acquisitions
                .LockRequestByIdempotencyKeyAsync(idempotencyKey, cancellationToken)
                .ConfigureAwait(false);

            if (existingRequest is not null)
            {
                var existingSnapshot = JsonSerializer.Deserialize<PassiveScanMethodSnapshot>(existingRequest.MethodSnapshotJson, JsonOptions);
                var sameSemantics =
                    string.Equals(existingRequest.InstrumentId, instrumentId, StringComparison.Ordinal) &&
                    existingSnapshot is not null &&
                    string.Equals(existingSnapshot.SemanticDigest, semanticDigest, StringComparison.Ordinal);

                if (!sameSemantics)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return new StartAcquisitionResult(
                        StartAcquisitionStatus.IdempotencyConflict,
                        null,
                        $"IdempotencyKey '{idempotencyKey}' was already used with different scan parameters.");
                }

                var existingAcq = await tx.Acquisitions
                    .GetByRequestIdAsync(existingRequest.RequestId, cancellationToken)
                    .ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new StartAcquisitionResult(StartAcquisitionStatus.IdempotentReplay, existingAcq);
            }

            var publicationReadiness = await _scientificDataPort
                .GetArtifactPublicationReadinessAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!publicationReadiness.IsReady)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new StartAcquisitionResult(
                    StartAcquisitionStatus.GateClosed,
                    null,
                    publicationReadiness.Reason ??
                        "Durable formal artifact publication is unavailable on this host.");
            }

            var requestId = Guid.NewGuid();
            var acquisitionId = Guid.NewGuid();
            var operationId = Guid.NewGuid();
            var deviceCommandId = Guid.NewGuid();

            await tx.Acquisitions.InsertRequestAsync(
                new NewAcquisitionRequest(
                    requestId,
                    idempotencyKey,
                    instrumentId,
                    sampleLabel,
                    snapshotJson),
                cancellationToken).ConfigureAwait(false);

            await tx.Acquisitions.InsertAcquisitionAsync(
                new NewAcquisition(
                    acquisitionId,
                    requestId,
                    instrumentId,
                    sampleLabel,
                    snapshotJson,
                    expectedPoints,
                    methodSnapshot.MethodId,
                    methodSnapshot.MethodRevisionId,
                    methodSnapshot.MethodRevisionNumber,
                    methodSnapshot.MeasurementMode,
                    methodSnapshot.ResultUnit),
                cancellationToken).ConfigureAwait(false);

            // Fixed row lock order steps 2 & 3: instruments.instrument_runtime -> instruments.instrument_operations.
            var armOutcome = await _instrumentPort.TryArmOperationInTransactionAsync(
                tx.Connection,
                tx.Transaction,
                new ArmInstrumentOperationCommand(
                    operationId,
                    instrumentId,
                    deviceCommandId,
                    PassiveScanMethodRules.PassiveScanActionType,
                    PassiveScanMethodRules.PassiveScanActionVersion,
                    semanticDigest),
                cancellationToken).ConfigureAwait(false);

            if (armOutcome.Status != PortArmStatus.Armed)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new StartAcquisitionResult(
                    AcquisitionStateMachine.MapArmFailureStatus(armOutcome.Status),
                    null,
                    armOutcome.DiagnosticMessage);
            }

            await tx.Acquisitions
                .MarkArmedAsync(requestId, acquisitionId, operationId, cancellationToken)
                .ConfigureAwait(false);

            var armed = await tx.Acquisitions.GetByIdAsync(acquisitionId, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            // Signal single background advancement loop outside DB transaction (Seam A).
            await _signalDispatcher.SignalWorkAvailableAsync("acquisition-armed", cancellationToken).ConfigureAwait(false);
            if (armed is not null)
            {
                await _eventPublisher.PublishAcquisitionUpdatedAsync(armed, cancellationToken).ConfigureAwait(false);
            }

            return new StartAcquisitionResult(StartAcquisitionStatus.Accepted, armed);
        }
        catch (DuplicateAcquisitionRequestException)
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            // Concurrent idempotency race: re-read winning request.
            var existing = await GetAcquisitionByIdempotencyKeyAsync(idempotencyKey, cancellationToken).ConfigureAwait(false);
            if (existing is not null &&
                string.Equals(existing.InstrumentId, instrumentId, StringComparison.Ordinal) &&
                string.Equals(existing.MethodSnapshot.SemanticDigest, semanticDigest, StringComparison.Ordinal))
            {
                return new StartAcquisitionResult(StartAcquisitionStatus.IdempotentReplay, existing);
            }

            return new StartAcquisitionResult(
                StartAcquisitionStatus.IdempotencyConflict,
                null,
                $"Concurrent idempotency conflict for key '{idempotencyKey}'.");
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<StopAcquisitionResult> StopAcquisitionAsync(
        Guid acquisitionId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var acquisition = await GetAcquisitionAsync(acquisitionId, cancellationToken).ConfigureAwait(false);
        if (acquisition is null)
        {
            return new StopAcquisitionResult(StopAcquisitionStatus.NotFound, null, $"Acquisition '{acquisitionId:D}' not found.");
        }

        if (AcquisitionStateMachine.IsTerminal(acquisition.State))
        {
            return new StopAcquisitionResult(
                StopAcquisitionStatus.AlreadyTerminal,
                acquisition,
                $"Acquisition '{acquisitionId:D}' is already in terminal state '{acquisition.State}'.");
        }

        if (acquisition.OperationId is null)
        {
            return new StopAcquisitionResult(
                StopAcquisitionStatus.Failed,
                acquisition,
                "Acquisition has no armed operation to stop.");
        }

        var stopReason = string.IsNullOrWhiteSpace(reason) ? "Operator requested stop." : reason.Trim();
        var stopOutcome = await _instrumentPort.DispatchStopAsync(
            new StopInstrumentScanCommand(Guid.NewGuid(), acquisition.OperationId.Value, stopReason),
            cancellationToken).ConfigureAwait(false);

        if (stopOutcome.Status == PortStopStatus.DeviceUnavailable)
        {
            return new StopAcquisitionResult(StopAcquisitionStatus.DeviceUnavailable, acquisition, stopOutcome.Detail);
        }

        if (stopOutcome.Status == PortStopStatus.TimedOutIsolated)
        {
            var evidence = await _instrumentPort.GetOperationEvidenceAsync(acquisition.OperationId.Value, cancellationToken).ConfigureAwait(false);
            if (evidence is not null && !AcquisitionStateMachine.IsTerminalOperation(evidence.State))
            {
                await _instrumentPort.AdvanceOperationStateAsync(
                    new AdvanceInstrumentOperationCommand(
                        evidence.OperationId,
                        PortOperationExecutionState.Unknown,
                        evidence.Version,
                        evidence.AuthorityEpoch,
                        evidence.HostGeneration,
                        evidence.ConnectionGeneration,
                        stopOutcome.Detail ?? "Stop timed out; instrument isolated."),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        await _signalDispatcher.SignalWorkAvailableAsync("stop-requested", cancellationToken).ConfigureAwait(false);
        var refreshed = await GetAcquisitionAsync(acquisitionId, cancellationToken).ConfigureAwait(false);

        var status = stopOutcome.Status switch
        {
            PortStopStatus.Stopped or PortStopStatus.StopLogDegradedStopped or PortStopStatus.AlreadyCompleted => StopAcquisitionStatus.StopRequested,
            PortStopStatus.TimedOutIsolated => StopAcquisitionStatus.StopRequested,
            _ => StopAcquisitionStatus.Failed,
        };

        return new StopAcquisitionResult(status, refreshed ?? acquisition, stopOutcome.Detail);
    }

    public async Task<AcquisitionRecord?> GetAcquisitionAsync(
        Guid acquisitionId,
        CancellationToken cancellationToken = default)
    {
        if (acquisitionId == Guid.Empty)
        {
            return null;
        }

        var acq = await _readQueries.GetByIdAsync(acquisitionId, cancellationToken).ConfigureAwait(false);
        if (acq is null || acq.OperationId is null)
        {
            return acq;
        }

        var confirmations = await _instrumentPort.GetRecoveryConfirmationsByOperationIdsAsync(
            [acq.OperationId.Value],
            cancellationToken).ConfigureAwait(false);
        return confirmations.TryGetValue(acq.OperationId.Value, out var info)
            ? acq with { RecoveryConfirmation = info }
            : acq;
    }

    public async Task<AcquisitionListResult> ListAcquisitionsAsync(
        int limit = 50,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var clampedLimit = Math.Clamp(limit, 1, 200);
        var clampedOffset = Math.Max(0, offset);

        var list = await _readQueries.ListAsync(clampedLimit, clampedOffset, cancellationToken).ConfigureAwait(false);
        var items = list.Items.ToArray();
        var opIds = items.Where(a => a.OperationId.HasValue).Select(a => a.OperationId!.Value).Distinct().ToArray();
        if (opIds.Length > 0)
        {
            var confirmations = await _instrumentPort.GetRecoveryConfirmationsByOperationIdsAsync(
                opIds,
                cancellationToken).ConfigureAwait(false);
            if (confirmations.Count > 0)
            {
                for (var i = 0; i < items.Length; i++)
                {
                    if (items[i].OperationId is { } opId && confirmations.TryGetValue(opId, out var info))
                    {
                        items[i] = items[i] with { RecoveryConfirmation = info };
                    }
                }
            }
        }

        return new AcquisitionListResult(items, list.TotalCount);
    }

    public async Task<IReadOnlyDictionary<Guid, AcquisitionRecord>> GetAcquisitionsByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operationIds);
        var validIds = operationIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (validIds.Length == 0)
        {
            return new Dictionary<Guid, AcquisitionRecord>();
        }

        return await _readQueries.GetByOperationIdsAsync(validIds, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AcquisitionSpectrumResult?> GetSpectrumAsync(
        Guid acquisitionId,
        CancellationToken cancellationToken = default)
    {
        var acq = await GetAcquisitionAsync(acquisitionId, cancellationToken).ConfigureAwait(false);
        if (acq is null)
        {
            return null;
        }

        if (acq.ArtifactId is not null)
        {
            var artifactSpectrum = await _scientificDataPort.ReadArtifactSpectrumAsync(acq.ArtifactId.Value, cancellationToken).ConfigureAwait(false);
            if (artifactSpectrum is not null)
            {
                return new AcquisitionSpectrumResult(
                    acq.AcquisitionId,
                    artifactSpectrum.ArtifactId,
                    artifactSpectrum.IsPartial,
                    artifactSpectrum.Points.Count,
                    artifactSpectrum.XUnit,
                    artifactSpectrum.YUnit,
                    artifactSpectrum.Points);
            }
        }

        if (acq.OperationId is not null)
        {
            var staged = await _scientificDataPort.ReadStagedSpectrumPointsAsync(acq.OperationId.Value, PrimaryStreamId, cancellationToken).ConfigureAwait(false);
            var unit = string.IsNullOrWhiteSpace(acq.ResultUnit)
                ? PassiveScanMethodRules.ResolveResultUnit(acq.MeasurementMode, acq.MethodSnapshot.SourceKind)
                : acq.ResultUnit;
            return new AcquisitionSpectrumResult(
                acq.AcquisitionId,
                ArtifactId: null,
                IsPartial: staged.Count < acq.ExpectedPointCount,
                PointCount: staged.Count,
                XUnit: "nm",
                YUnit: unit,
                Points: staged);
        }

        var fallbackUnit = string.IsNullOrWhiteSpace(acq.ResultUnit)
            ? PassiveScanMethodRules.ResolveResultUnit(acq.MeasurementMode, acq.MethodSnapshot.SourceKind)
            : acq.ResultUnit;
        return new AcquisitionSpectrumResult(acq.AcquisitionId, null, true, 0, "nm", fallbackUnit, []);
    }

    public async Task<ArtifactDownloadResult?> GetArtifactDownloadAsync(
        Guid acquisitionId,
        CancellationToken cancellationToken = default)
    {
        var acq = await GetAcquisitionAsync(acquisitionId, cancellationToken).ConfigureAwait(false);
        if (acq?.ArtifactId is null)
        {
            return null;
        }

        return await _scientificDataPort.ReadArtifactBytesAsync(acq.ArtifactId.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> AdvancePendingAcquisitionsOnceAsync(CancellationToken cancellationToken = default)
    {
        var pageLimit = Math.Clamp(_advancementOptions.PageLimit, 1, 200);
        var pending = await _readQueries.ListPendingAsync(pageLimit, cancellationToken).ConfigureAwait(false);

        // Per-item failure isolation: an exception on one acquisition never blocks others.
        foreach (var acq in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await AdvanceSingleAcquisitionAsync(acq, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Isolated error advancing acquisition {AcquisitionId} in state {State}.",
                    acq.AcquisitionId,
                    acq.State);
            }
        }

        var reconciliationInstrumentId = _instrumentPort.GetReconciliationInstrumentId(_persistenceOptions.DefaultInstrumentId);
        if (reconciliationInstrumentId is null)
        {
            return pending.Count;
        }

        var remainingCount = pending.Count == 0
            ? 0
            : await CountNonTerminalAcquisitionsAsync(cancellationToken).ConfigureAwait(false);
        var recon = await _instrumentPort.TryCompleteReconciliationAsync(
            reconciliationInstrumentId,
            remainingCount > 0,
            cancellationToken).ConfigureAwait(false);
        if (recon.Transitioned && recon.GateState is not null)
        {
            await _eventPublisher.PublishSystemStatusChangedAsync(
                reconciliationInstrumentId,
                recon.GateState,
                recon.GateReason,
                cancellationToken).ConfigureAwait(false);
        }

        return pending.Count;
    }

    private Task<int> CountNonTerminalAcquisitionsAsync(CancellationToken cancellationToken) =>
        _readQueries.CountNonTerminalAsync(cancellationToken);

    private async Task AdvanceSingleAcquisitionAsync(AcquisitionRecord acq, CancellationToken cancellationToken)
    {
        if (acq.OperationId is null)
        {
            return;
        }

        switch (acq.State)
        {
            case AcquisitionState.Armed:
                await AdvanceArmedAsync(acq, cancellationToken).ConfigureAwait(false);
                break;
            case AcquisitionState.Running:
                await AdvanceRunningAsync(acq, cancellationToken).ConfigureAwait(false);
                break;
            case AcquisitionState.Completing:
                await AdvanceCompletingAsync(acq, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task AdvanceArmedAsync(AcquisitionRecord acq, CancellationToken cancellationToken)
    {
        var operationId = acq.OperationId!.Value;
        var evidence = await _instrumentPort.GetOperationEvidenceAsync(operationId, cancellationToken).ConfigureAwait(false);
        if (evidence is null)
        {
            return;
        }

        if (evidence.State == PortOperationExecutionState.Armed)
        {
            // FT-13: Reconcile against DeviceHost by original OperationId BEFORE dispatching!
            // If Server crashed in Armed or Host ACK was lost, we MUST NOT replay the SDK command.
            var existingOnHost = await _instrumentPort.QueryOperationAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (!existingOnHost.Reachable)
            {
                // DeviceHost unreachable: keep Armed and wait for reconnect + reconciliation.
                return;
            }

            if (existingOnHost.Found)
            {
                await _instrumentPort.AdvanceOperationStateAsync(
                    new AdvanceInstrumentOperationCommand(
                        operationId,
                        PortOperationExecutionState.Running,
                        evidence.Version,
                        evidence.AuthorityEpoch,
                        existingOnHost.HostGeneration,
                        existingOnHost.ConnectionGeneration,
                        "Reconciled existing operation on DeviceHost without replaying SDK command (FT-13)."),
                    cancellationToken).ConfigureAwait(false);

                await _scientificDataPort.EnsureCommitOperationAsync(operationId, operationId, cancellationToken).ConfigureAwait(false);
                await TransitionAcquisitionStateAsync(acq, AcquisitionState.Running, cancellationToken).ConfigureAwait(false);
                return;
            }

            var dispatch = await _instrumentPort.DispatchScanAsync(
                new DispatchInstrumentScanCommand(
                    operationId,
                    evidence.DeviceCommandId,
                    acq.MethodSnapshot.ActionType,
                    acq.MethodSnapshot.ActionVersion,
                    acq.MethodSnapshot.SemanticDigest,
                    acq.MethodSnapshot.StartWavelengthNm,
                    acq.MethodSnapshot.EndWavelengthNm,
                    acq.MethodSnapshot.IntervalNm,
                    acq.MethodSnapshot.ScanSpeedCode,
                    evidence.ConnectionSessionId,
                    evidence.AccessSessionId,
                    evidence.AuthorityEpoch,
                    acq.MethodSnapshot.SlitPositionIndex,
                    acq.MethodSnapshot.SlitBandwidthNm,
                    acq.MethodSnapshot.UvLampEnabled,
                    acq.MethodSnapshot.VisibleLampEnabled,
                    acq.MethodSnapshot.EffectiveLampSwitchWavelengthNm,
                    acq.MethodSnapshot.MeasurementMode,
                    acq.SampleLabel),
                cancellationToken).ConfigureAwait(false);

            if (dispatch.Status == PortDispatchStatus.TransientCommunicationError)
            {
                // Timeout / disconnect NEVER proves the physical command failed; wait for reconciliation.
                return;
            }

            if (dispatch.Status == PortDispatchStatus.RejectedNotExecuted)
            {
                var failureDetail = dispatch.Detail ?? "DeviceHost rejected command before execution.";
                var advanced = await TryAdvanceOperationWithRefreshAsync(
                    operationId,
                    PortOperationExecutionState.Failed,
                    evidence.Version,
                    evidence.AuthorityEpoch,
                    dispatch.HostGeneration,
                    dispatch.ConnectionGeneration,
                    failureDetail,
                    requiresRecoveryConfirmation: false,
                    cancellationToken).ConfigureAwait(false);

                if (!advanced)
                {
                    return;
                }

                await SettleAcquisitionAsync(
                    acq,
                    AcquisitionState.Failed,
                    SpectrumCoverageState.None,
                    receivedPointCount: 0,
                    artifactId: null,
                    failureReason: failureDetail,
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            await _instrumentPort.AdvanceOperationStateAsync(
                new AdvanceInstrumentOperationCommand(
                    operationId,
                    PortOperationExecutionState.Running,
                    evidence.Version,
                    evidence.AuthorityEpoch,
                    dispatch.HostGeneration,
                    dispatch.ConnectionGeneration,
                    "Dispatched to DeviceHost"),
                cancellationToken).ConfigureAwait(false);
        }

        // Ensure ScientificData CommitOperation (1:1 deterministic commitOperationId = operationId).
        await _scientificDataPort.EnsureCommitOperationAsync(operationId, operationId, cancellationToken).ConfigureAwait(false);

        await TransitionAcquisitionStateAsync(acq, AcquisitionState.Running, cancellationToken).ConfigureAwait(false);
    }

    private async Task AdvanceRunningAsync(AcquisitionRecord acq, CancellationToken cancellationToken)
    {
        var operationId = acq.OperationId!.Value;

        var query = await _instrumentPort.QueryOperationAsync(operationId, cancellationToken).ConfigureAwait(false);
        if (!query.Reachable || !query.Found)
        {
            return;
        }

        if (query.DeviceEvidence is not null && !AreOpticalEvidenceEquivalent(acq.DeviceEvidence, query.DeviceEvidence))
        {
            acq = await UpdateAcquisitionDeviceEvidenceAsync(acq, query.DeviceEvidence, cancellationToken).ConfigureAwait(false);
        }

        // Drain available Spool chunks in batches (<= 64 chunks & <= 1 MiB) and hand off to ScientificData with Durable ACK.
        var receivedPoints = acq.ReceivedPointCount;
        var drainedAllUnacked = false;
        uint nextFromChunk = 0;

        while (true)
        {
            var batch = await _instrumentPort.FetchSpoolChunksAsync(
                operationId,
                PrimaryStreamId,
                nextFromChunk,
                maxChunks: 64,
                maxBytes: 1024 * 1024,
                measurementMode: acq.MeasurementMode,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!batch.Reachable)
            {
                return;
            }

            if (batch.Chunks.Count == 0)
            {
                drainedAllUnacked = batch.TotalUnackedRemaining == 0;
                break;
            }

            uint? ackRangeStart = null;
            uint ackRangeEnd = 0;

            foreach (var chunk in batch.Chunks)
            {
                var stageOutcome = await _scientificDataPort.StageChunkAsync(
                    new StageChunkCommand(
                        CommitOperationId: operationId,
                        OperationId: operationId,
                        StreamId: chunk.StreamId,
                        ChunkIndex: checked((int)chunk.ChunkIndex),
                        StartIndex: checked((int)chunk.StartPointIndex),
                        Points: chunk.Points),
                    cancellationToken).ConfigureAwait(false);

                if (!stageOutcome.DurableAckGranted)
                {
                    _logger.LogWarning(
                        "Chunk {ChunkIndex} for operation {OperationId} did not receive Durable ACK: {Message}",
                        chunk.ChunkIndex,
                        operationId,
                        stageOutcome.DiagnosticMessage);
                    break;
                }

                if (ackRangeStart is null)
                {
                    ackRangeStart = chunk.ChunkIndex;
                }

                ackRangeEnd = chunk.ChunkIndex;
                var candidateTotal = checked((int)(chunk.StartPointIndex + chunk.PointCount));
                if (candidateTotal > receivedPoints)
                {
                    receivedPoints = candidateTotal;
                }

                var previewYUnit = string.IsNullOrWhiteSpace(acq.ResultUnit)
                    ? PassiveScanMethodRules.ResolveResultUnit(acq.MeasurementMode, acq.MethodSnapshot.SourceKind)
                    : acq.ResultUnit;
                await _eventPublisher.PublishSpectrumChunkStagedAsync(
                    acq.AcquisitionId,
                    checked((int)chunk.StartPointIndex),
                    chunk.Points,
                    receivedPoints,
                    previewYUnit,
                    cancellationToken).ConfigureAwait(false);
            }

            if (ackRangeStart is not null)
            {
                var ackOutcome = await _instrumentPort.AckSpoolRangeAsync(
                    operationId,
                    PrimaryStreamId,
                    ackRangeStart.Value,
                    ackRangeEnd,
                    cancellationToken).ConfigureAwait(false);

                if (!ackOutcome.Accepted)
                {
                    break;
                }

                nextFromChunk = ackRangeEnd + 1;
            }
            else
            {
                break;
            }

            if (!batch.HasMore)
            {
                drainedAllUnacked = batch.TotalUnackedRemaining == 0 ||
                    (ackRangeEnd - ackRangeStart.Value + 1) >= batch.TotalUnackedRemaining;
                break;
            }
        }

        if (receivedPoints != acq.ReceivedPointCount)
        {
            var coverage = AcquisitionStateMachine.ComputeCoverage(receivedPoints, acq.ExpectedPointCount);
            acq = await UpdateAcquisitionProgressAsync(acq, receivedPoints, coverage, cancellationToken).ConfigureAwait(false);
        }

        // Re-check DeviceHost state if terminal and all chunks drained.
        if (AcquisitionStateMachine.IsTerminalOperation(query.ExecutionState) && (query.UnackedChunkCount == 0 || drainedAllUnacked))
        {
            var evidence = await _instrumentPort.GetOperationEvidenceAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (evidence is not null && !AcquisitionStateMachine.IsTerminalOperation(evidence.State))
            {
                var requiresRecoveryConfirm = query.ExecutionState == PortOperationExecutionState.Unknown ||
                    query.RequiresRecoveryConfirmation;

                var advanced = await TryAdvanceOperationWithRefreshAsync(
                    operationId,
                    query.ExecutionState,
                    evidence.Version,
                    evidence.AuthorityEpoch,
                    query.HostGeneration,
                    query.ConnectionGeneration,
                    query.Detail,
                    requiresRecoveryConfirm,
                    cancellationToken).ConfigureAwait(false);

                if (!advanced)
                {
                    return;
                }
            }

            await TransitionAcquisitionStateAsync(acq, AcquisitionState.Completing, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task AdvanceCompletingAsync(AcquisitionRecord acq, CancellationToken cancellationToken)
    {
        var operationId = acq.OperationId!.Value;
        var evidence = await _instrumentPort.GetOperationEvidenceAsync(operationId, cancellationToken).ConfigureAwait(false);
        var finalAcqState = AcquisitionStateMachine.MapOperationStateToAcquisitionState(evidence?.State ?? PortOperationExecutionState.Unknown);

        if (acq.MethodSnapshot.SlitPositionIndex.HasValue)
        {
            var latestHostQuery = await _instrumentPort.QueryOperationAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (latestHostQuery.Reachable &&
                latestHostQuery.Found &&
                latestHostQuery.DeviceEvidence is not null &&
                !AreOpticalEvidenceEquivalent(acq.DeviceEvidence, latestHostQuery.DeviceEvidence))
            {
                acq = await UpdateAcquisitionDeviceEvidenceAsync(acq, latestHostQuery.DeviceEvidence, cancellationToken).ConfigureAwait(false);
            }
        }

        var stagedPoints = await _scientificDataPort.ReadStagedSpectrumPointsAsync(operationId, PrimaryStreamId, cancellationToken).ConfigureAwait(false);
        var totalPoints = Math.Max(acq.ReceivedPointCount, stagedPoints.Count);

        if (totalPoints > 0)
        {
            var isPartial = finalAcqState != AcquisitionState.Completed || totalPoints < acq.ExpectedPointCount;
            var publish = await _scientificDataPort.SealAndPublishAsync(
                new PublishArtifactCommand(
                    CommitOperationId: operationId,
                    AcquisitionId: acq.AcquisitionId,
                    OperationId: operationId,
                    InstrumentId: acq.InstrumentId,
                    StreamId: PrimaryStreamId,
                    IsPartial: isPartial,
                    SampleLabel: acq.SampleLabel,
                    MethodSnapshot: acq.MethodSnapshot,
                    AcquiredAtUtc: acq.CreatedAtUtc),
                cancellationToken).ConfigureAwait(false);

            if (!publish.Committed || publish.ArtifactId is null)
            {
                if (publish.PublicationDeferred)
                {
                    return;
                }

                _logger.LogWarning(
                    "SealAndPublish did not commit for acquisition {AcquisitionId}: {Detail}",
                    acq.AcquisitionId,
                    publish.DiagnosticMessage);
                return;
            }

            var coverage = publish.IsPartial ? SpectrumCoverageState.Partial : SpectrumCoverageState.Full;
            var failureReason = finalAcqState == AcquisitionState.Completed ? null : evidence?.StatusDetail;

            await SettleAcquisitionAsync(
                acq,
                finalAcqState,
                coverage,
                publish.PointCount,
                publish.ArtifactId,
                failureReason,
                cancellationToken).ConfigureAwait(false);

            if (finalAcqState == AcquisitionState.Unknown)
            {
                // Release instrument_runtime.active_operation_id ONLY after partial .sp Artifact and terminal Unknown settle.
                await _instrumentPort.ReleaseActiveOperationSlotAsync(acq.InstrumentId, operationId, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            await _scientificDataPort.CloseFailedAsync(
                operationId,
                evidence?.StatusDetail ?? $"Acquisition settled in state '{finalAcqState}' with 0 points.",
                cancellationToken).ConfigureAwait(false);

            var settledTerminalState = finalAcqState == AcquisitionState.Completed ? AcquisitionState.Failed : finalAcqState;
            await SettleAcquisitionAsync(
                acq,
                settledTerminalState,
                SpectrumCoverageState.None,
                receivedPointCount: 0,
                artifactId: null,
                failureReason: evidence?.StatusDetail ?? "No spectrum points received.",
                cancellationToken).ConfigureAwait(false);

            if (settledTerminalState == AcquisitionState.Unknown)
            {
                await _instrumentPort.ReleaseActiveOperationSlotAsync(acq.InstrumentId, operationId, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<AcquisitionRecord> UpdateAcquisitionDeviceEvidenceAsync(
        AcquisitionRecord acq,
        OpticalVerificationEvidence deviceEvidence,
        CancellationToken cancellationToken)
    {
        if (AreOpticalEvidenceEquivalent(acq.DeviceEvidence, deviceEvidence))
        {
            return acq;
        }

        await using var tx = await _unitOfWork.BeginAsync(ct: cancellationToken).ConfigureAwait(false);
        try
        {
            var rowsAffected = await tx.Acquisitions
                .UpdateDeviceEvidenceAsync(acq.AcquisitionId, acq.Version, deviceEvidence, cancellationToken)
                .ConfigureAwait(false);

            var updated = await tx.Acquisitions.GetByIdAsync(acq.AcquisitionId, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            if (rowsAffected > 0 && updated is not null)
            {
                await _eventPublisher.PublishAcquisitionUpdatedAsync(updated, cancellationToken).ConfigureAwait(false);
            }

            return updated ?? acq;
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private static bool AreOpticalEvidenceEquivalent(
        OpticalVerificationEvidence? left,
        OpticalVerificationEvidence? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return string.Equals(left.Stage, right.Stage, StringComparison.Ordinal) &&
               string.Equals(left.BlockingReason, right.BlockingReason, StringComparison.Ordinal) &&
               left.SlitApplied == right.SlitApplied &&
               left.VerifiedSlitPositionIndex == right.VerifiedSlitPositionIndex &&
               Nullable.Equals(left.VerifiedSlitBandwidthNm, right.VerifiedSlitBandwidthNm) &&
               left.LampsApplied == right.LampsApplied &&
               left.VerifiedUvLampEnabled == right.VerifiedUvLampEnabled &&
               left.VerifiedVisibleLampEnabled == right.VerifiedVisibleLampEnabled &&
               left.LampSwitchApplied == right.LampSwitchApplied &&
               left.VerifiedLampSwitchWavelengthNm == right.VerifiedLampSwitchWavelengthNm &&
               left.SpeedApplied == right.SpeedApplied &&
               left.VerifiedScanSpeedCode == right.VerifiedScanSpeedCode &&
               left.ReadinessVerified == right.ReadinessVerified &&
               left.BaselineOrReferenceVerified == right.BaselineOrReferenceVerified &&
               (left.UnverifiedFields ?? []).SequenceEqual(right.UnverifiedFields ?? [], StringComparer.Ordinal);
    }

    private async Task<AcquisitionRecord> UpdateAcquisitionProgressAsync(
        AcquisitionRecord acq,
        int receivedPointCount,
        SpectrumCoverageState coverage,
        CancellationToken cancellationToken)
    {
        await using var tx = await _unitOfWork.BeginAsync(ct: cancellationToken).ConfigureAwait(false);
        try
        {
            await tx.Acquisitions
                .UpdateProgressAsync(acq.AcquisitionId, acq.Version, receivedPointCount, coverage, cancellationToken)
                .ConfigureAwait(false);

            var updated = await tx.Acquisitions.GetByIdAsync(acq.AcquisitionId, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return updated ?? acq;
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task TransitionAcquisitionStateAsync(
        AcquisitionRecord acq,
        AcquisitionState targetState,
        CancellationToken cancellationToken)
    {
        await using var tx = await _unitOfWork.BeginAsync(ct: cancellationToken).ConfigureAwait(false);
        try
        {
            await tx.Acquisitions
                .TransitionStateAsync(acq.AcquisitionId, acq.Version, targetState, cancellationToken)
                .ConfigureAwait(false);

            var updated = await tx.Acquisitions.GetByIdAsync(acq.AcquisitionId, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            if (updated is not null)
            {
                await _eventPublisher.PublishAcquisitionUpdatedAsync(updated, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task SettleAcquisitionAsync(
        AcquisitionRecord acq,
        AcquisitionState finalState,
        SpectrumCoverageState coverage,
        int receivedPointCount,
        Guid? artifactId,
        string? failureReason,
        CancellationToken cancellationToken)
    {
        await using var tx = await _unitOfWork.BeginAsync(ct: cancellationToken).ConfigureAwait(false);
        try
        {
            await tx.Acquisitions
                .SettleAsync(
                    acq.RequestId,
                    acq.AcquisitionId,
                    acq.Version,
                    finalState,
                    coverage,
                    receivedPointCount,
                    artifactId,
                    failureReason,
                    cancellationToken)
                .ConfigureAwait(false);

            var settled = await tx.Acquisitions.GetByIdAsync(acq.AcquisitionId, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            if (settled is not null)
            {
                await _eventPublisher.PublishAcquisitionUpdatedAsync(settled, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public Task<AcquisitionRecord?> GetAcquisitionByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return Task.FromResult<AcquisitionRecord?>(null);
        }

        return _readQueries.GetByIdempotencyKeyAsync(idempotencyKey.Trim(), cancellationToken);
    }

    private async Task<bool> TryAdvanceOperationWithRefreshAsync(
        Guid operationId,
        PortOperationExecutionState targetState,
        long expectedVersion,
        long expectedAuthorityEpoch,
        long? hostGeneration,
        long? connectionGeneration,
        string? statusDetail,
        bool requiresRecoveryConfirmation,
        CancellationToken cancellationToken)
    {
        var outcome = await _instrumentPort.AdvanceOperationStateAsync(
            new AdvanceInstrumentOperationCommand(
                operationId,
                targetState,
                expectedVersion,
                expectedAuthorityEpoch,
                hostGeneration,
                connectionGeneration,
                statusDetail,
                requiresRecoveryConfirmation),
            cancellationToken).ConfigureAwait(false);

        if (outcome.Updated)
        {
            return true;
        }

        // Refresh once in case an intervening gate/recovery flag update incremented operation version.
        var refreshed = await _instrumentPort.GetOperationEvidenceAsync(operationId, cancellationToken).ConfigureAwait(false);
        if (refreshed is null)
        {
            return false;
        }

        if (refreshed.State == targetState ||
            (AcquisitionStateMachine.IsTerminalOperation(targetState) && AcquisitionStateMachine.IsTerminalOperation(refreshed.State)))
        {
            return true;
        }

        var retryOutcome = await _instrumentPort.AdvanceOperationStateAsync(
            new AdvanceInstrumentOperationCommand(
                operationId,
                targetState,
                refreshed.Version,
                refreshed.AuthorityEpoch,
                hostGeneration,
                connectionGeneration,
                statusDetail,
                requiresRecoveryConfirmation),
            cancellationToken).ConfigureAwait(false);

        if (!retryOutcome.Updated)
        {
            _logger.LogWarning(
                "Deferred settling acquisition because operation {OperationId} failed to advance to {TargetState}: {Diagnostic}",
                operationId,
                targetState,
                retryOutcome.DiagnosticMessage);
        }

        return retryOutcome.Updated;
    }
}
