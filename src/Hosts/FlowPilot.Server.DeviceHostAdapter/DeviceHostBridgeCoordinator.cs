using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Protocol.V1;
using Grpc.Core;
using Contracts = FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Server.DeviceHostAdapter;

/// <summary>
/// Server-side coordinator for the dual bidirectional gRPC streams (ControlStream & RawSpectrumStream).
/// Enforces single pre-registered Host authentication, mTLS cert-to-HostId binding, duplicate active
/// control rejection, session/generation binding across streams, bounded queues with strict Stop priority,
/// and immediate acceptance gate closure on either stream disconnect (ADR-0002 / ADR-0005).
/// </summary>
public sealed class DeviceHostBridgeCoordinator : Contracts.IDeviceHostGateway
{
    private readonly Contracts.IDeviceHostRegistry _registry;
    private readonly Contracts.IDeviceHostGateObserver? _gateObserver;
    private readonly Contracts.IInstrumentRuntimeService? _runtimeService;
    private readonly string _instrumentId;
    private readonly Contracts.InstrumentsPersistenceOptions? _persistenceOptions;
    private readonly Lock _stateLock = new();
    private readonly SemaphoreSlim _epochSyncLock = new(1, 1);

    private ControlStreamHandle? _activeControl;
    private SpectrumStreamHandle? _activeSpectrum;

    private string? _boundDeviceHostId;
    private string? _boundHostSessionId;
    private long _boundHostGeneration;
    private string? _boundConnectionSessionId;
    private long _boundConnectionGeneration;
    private long _accessGeneration;
    private string? _boundAccessSessionId;
    private long _syncedAuthorityEpoch = 1;
    private long _epochUpdateSequence;
    private Contracts.DeviceHardwareIdentity? _hardwareIdentity;
    private bool _hasConnectedBefore;
    private bool _requiresReconciliation;
    private bool _requiresOperatorConfirmation;
    private bool _canAcceptNewOrdinaryWork;
    private string? _lastGateReason;
    private Contracts.InstrumentLinkState _instrumentLinkState = Contracts.InstrumentLinkState.Unspecified;
    private string _instrumentState = "Unknown";
    private uint? _instrumentErrorCode;
    private bool _hostCanExecuteNewScan;
    private IReadOnlyList<Contracts.HostBlockingReason> _hostBlockingReasons = [];
    private uint _pendingSpoolChunks;
    private string? _activeOperationId;

    private int _inFlightRequests;

    private readonly ConcurrentDictionary<string, TaskCompletionSource<ControlHostMessage>> _pendingControlRequests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<SpectrumHostMessage>> _pendingSpectrumRequests = new(StringComparer.Ordinal);

    public DeviceHostBridgeCoordinator(
        Contracts.IDeviceHostRegistry registry,
        Contracts.IDeviceHostGateObserver? gateObserver = null,
        Contracts.IInstrumentRuntimeService? runtimeService = null,
        Contracts.InstrumentsPersistenceOptions? persistenceOptions = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _gateObserver = gateObserver;
        _runtimeService = runtimeService;
        _persistenceOptions = persistenceOptions;
        _instrumentId = string.IsNullOrWhiteSpace(persistenceOptions?.DefaultInstrumentId)
            ? "inst-phoenix-1"
            : persistenceOptions.DefaultInstrumentId.Trim();
    }

    public TimeSpan ControlRequestTimeout { get; set; } = DeviceHostProtocolLimits.ControlRequestTimeout;
    public TimeSpan ChunkFetchTimeout { get; set; } = DeviceHostProtocolLimits.ChunkFetchTimeout;

    public Contracts.DeviceHostSessionSnapshot GetSessionSnapshot()
    {
        lock (_stateLock)
        {
            return new Contracts.DeviceHostSessionSnapshot(
                DeviceHostId: _boundDeviceHostId,
                HostSessionId: _boundHostSessionId,
                HostGeneration: _boundHostGeneration,
                ConnectionSessionId: _boundConnectionSessionId,
                ConnectionGeneration: _boundConnectionGeneration,
                AccessGeneration: _accessGeneration,
                AuthorityEpoch: _syncedAuthorityEpoch,
                ControlStreamConnected: _activeControl is not null,
                SpectrumStreamConnected: _activeSpectrum is not null,
                ControlConnectionId: _activeControl?.ConnectionId,
                SpectrumConnectionId: _activeSpectrum?.ConnectionId,
                CanAcceptNewOrdinaryWork: _canAcceptNewOrdinaryWork && _activeControl is not null && _activeSpectrum is not null,
                RequiresReconciliation: _requiresReconciliation,
                RequiresOperatorConfirmation: _requiresOperatorConfirmation,
                HardwareIdentity: _hardwareIdentity,
                LastGateReason: _lastGateReason,
                AccessSessionId: _boundAccessSessionId,
                InstrumentLinkState: _instrumentLinkState,
                InstrumentState: _instrumentState,
                InstrumentErrorCode: _instrumentErrorCode,
                CanExecuteNewScan: _hostCanExecuteNewScan && _activeControl is not null && _activeSpectrum is not null,
                BlockingReasons: _hostBlockingReasons,
                PendingSpoolChunks: _pendingSpoolChunks,
                ActiveOperationId: _activeOperationId);
        }
    }

    public void MarkReconciliationRequired(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        lock (_stateLock)
        {
            _requiresReconciliation = true;
            _canAcceptNewOrdinaryWork = false;
            _lastGateReason = reason;
        }
    }

    public void MarkReconciliationCompleted()
    {
        lock (_stateLock)
        {
            _requiresReconciliation = false;
        }
    }

    public bool TryReopenAcceptanceAfterReconciliation(
        Contracts.DeviceHostSessionSnapshot reconciledSession,
        long authorityEpoch)
    {
        lock (_stateLock)
        {
            // The evidence must still belong to the connected sessions; only the Server gate mirror may be pending.
            if (_activeControl is null || _activeSpectrum is null || _requiresOperatorConfirmation ||
                _boundAccessSessionId != reconciledSession.AccessSessionId ||
                _boundConnectionSessionId != reconciledSession.ConnectionSessionId ||
                _boundHostSessionId != reconciledSession.HostSessionId ||
                _syncedAuthorityEpoch != reconciledSession.AuthorityEpoch ||
                _instrumentLinkState != Contracts.InstrumentLinkState.Connected ||
                _instrumentState != "Idle" || _pendingSpoolChunks != 0 || _activeOperationId is not null ||
                _hardwareIdentity is null ||
                (_persistenceOptions is not null &&
                    (_hardwareIdentity.SerialNumber != _persistenceOptions.DefaultInstrumentSerialNumber ||
                     _hardwareIdentity.Model != _persistenceOptions.DefaultInstrumentModel)) ||
                _hostBlockingReasons.Any(r => r.Code != Contracts.HostBlockingReasonCode.ConfirmationSyncPending))
            {
                return false;
            }

            if (!_activeControl.EnqueueGateUpdate(new GateUpdateNotice
                {
                    CanAcceptNewOrdinaryWork = true,
                    AuthorityEpoch = authorityEpoch,
                    Reason = "Automatic recovery verification completed; no operator action is pending.",
                }))
            {
                return false;
            }

            _requiresReconciliation = false;
            _canAcceptNewOrdinaryWork = true;
            _lastGateReason = null;
            _syncedAuthorityEpoch = authorityEpoch;
            _epochUpdateSequence++;
            return true;
        }
    }

    public async Task<Contracts.DeviceHostLiveSessionState> QueryHostSessionStateAsync(
        CancellationToken cancellationToken = default)
    {
        ControlStreamHandle? control;
        lock (_stateLock)
        {
            control = _activeControl;
        }

        if (control is null)
        {
            return new Contracts.DeviceHostLiveSessionState(
                Reachable: false,
                InstrumentConnected: false,
                PendingSpoolChunks: 0,
                ActiveOperationId: null,
                Detail: "ControlStream is not connected.");
        }

        try
        {
            var correlationId = Guid.NewGuid().ToString("N");
            var message = new ControlServerMessage
            {
                CorrelationId = correlationId,
                GetSessionState = new GetSessionStateRequest(),
            };

            var reply = await SendControlRequestAsync(control, correlationId, message, isUrgentStop: false, cancellationToken).ConfigureAwait(false);
            var report = reply.SessionReport;
            Contracts.DeviceHostSessionSnapshot? updatedSnap = null;
            lock (_stateLock)
            {
                if (!ReferenceEquals(_activeControl, control) ||
                    report.HostSessionId != _boundHostSessionId ||
                    report.AccessSessionId != _boundAccessSessionId)
                {
                    return new Contracts.DeviceHostLiveSessionState(false, false, 0, null,
                        "DeviceHost session changed during recovery verification.");
                }

                if (report.StatusSnapshot is not null)
                {
                    ApplyHostStatusSnapshotLocked(report.StatusSnapshot);
                    updatedSnap = GetSessionSnapshot();
                }
            }

            var instrumentStateStr = updatedSnap?.InstrumentState ?? FormatInstrumentState(report.InstrumentState);

            return new Contracts.DeviceHostLiveSessionState(
                Reachable: true,
                InstrumentConnected: report.InstrumentConnected,
                PendingSpoolChunks: report.PendingSpoolChunks,
                ActiveOperationId: report.HasActiveOperationId && !string.IsNullOrWhiteSpace(report.ActiveOperationId)
                    ? report.ActiveOperationId
                    : null,
                InstrumentLinkState: updatedSnap?.InstrumentLinkState ?? Contracts.InstrumentLinkState.Unspecified,
                CanExecuteNewScan: updatedSnap?.CanExecuteNewScan ?? false,
                BlockingReasons: updatedSnap?.BlockingReasons,
                InstrumentState: instrumentStateStr);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new Contracts.DeviceHostLiveSessionState(
                Reachable: false,
                InstrumentConnected: false,
                PendingSpoolChunks: 0,
                ActiveOperationId: null,
                Detail: ex.Message);
        }
    }

    public bool ConfirmRecoveryAndReopenAcceptance(
        string operatorName,
        string reason,
        long? authorityEpoch = null,
        IReadOnlyList<Guid>? confirmedOperationIds = null,
        Guid? confirmationId = null,
        DateTimeOffset? confirmedAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operatorName);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        ControlStreamHandle? controlToNotify = null;
        long epoch;

        lock (_stateLock)
        {
            if (_activeControl is null || _activeSpectrum is null || _requiresReconciliation)
            {
                return false;
            }

            _requiresOperatorConfirmation = false;
            _canAcceptNewOrdinaryWork = true;
            _lastGateReason = null;
            if (authorityEpoch.HasValue)
            {
                _syncedAuthorityEpoch = Math.Max(_syncedAuthorityEpoch, authorityEpoch.Value);
                _epochUpdateSequence++;
            }
            else if (_runtimeService is null)
            {
                _syncedAuthorityEpoch++;
                _epochUpdateSequence++;
            }

            epoch = _syncedAuthorityEpoch;
            controlToNotify = _activeControl;
        }

        var gateUpdate = new GateUpdateNotice
        {
            CanAcceptNewOrdinaryWork = true,
            AuthorityEpoch = epoch,
            Reason = $"Confirmed by {operatorName}: {reason}",
        };
        if (confirmedOperationIds is { Count: > 0 })
        {
            foreach (var opId in confirmedOperationIds)
            {
                if (opId != Guid.Empty)
                {
                    gateUpdate.ConfirmedOperationIds.Add(opId.ToString("D"));
                }
            }
        }

        if (confirmationId.HasValue && confirmationId.Value != Guid.Empty)
        {
            gateUpdate.ConfirmationId = confirmationId.Value.ToString("D");
        }

        if (confirmedAtUtc.HasValue)
        {
            gateUpdate.ConfirmedAtUtc = confirmedAtUtc.Value.ToString("O");
        }

        return controlToNotify.EnqueueGateUpdate(gateUpdate);
    }

    public async Task<Contracts.RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        ControlStreamHandle? control;
        string? activeOp;
        string? currentConnSessionId;
        long currentConnGen;
        Contracts.InstrumentLinkState currentLinkState;
        lock (_stateLock)
        {
            control = _activeControl;
            activeOp = _activeOperationId;
            currentConnSessionId = _boundConnectionSessionId;
            currentConnGen = _boundConnectionGeneration;
            currentLinkState = _instrumentLinkState;
        }

        if (control is null)
        {
            return new Contracts.RebuildInstrumentSessionResult(
                Accepted: false,
                Succeeded: false,
                ConnectionSessionId: currentConnSessionId,
                ConnectionGeneration: currentConnGen,
                InstrumentLinkState: currentLinkState,
                Detail: "ControlStream is not connected.");
        }

        if (!string.IsNullOrWhiteSpace(activeOp))
        {
            return new Contracts.RebuildInstrumentSessionResult(
                Accepted: false,
                Succeeded: false,
                ConnectionSessionId: currentConnSessionId,
                ConnectionGeneration: currentConnGen,
                InstrumentLinkState: currentLinkState,
                Detail: $"Cannot rebuild instrument session while operation '{activeOp}' is active.");
        }

        var correlationId = Guid.NewGuid().ToString("N");
        var message = new ControlServerMessage
        {
            CorrelationId = correlationId,
            RebuildInstrument = new RebuildInstrumentSessionRequest
            {
                Reason = reason?.Trim() ?? string.Empty,
            },
        };

        var reply = await SendControlRequestAsync(control, correlationId, message, isUrgentStop: false, cancellationToken)
            .ConfigureAwait(false);
        var resp = reply.RebuildInstrumentResponse;

        lock (_stateLock)
        {
            if (resp.StatusSnapshot is not null)
            {
                ApplyHostStatusSnapshotLocked(resp.StatusSnapshot);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(resp.ConnectionSessionId))
                {
                    _boundConnectionSessionId = resp.ConnectionSessionId;
                }

                if (resp.ConnectionGeneration > 0)
                {
                    _boundConnectionGeneration = resp.ConnectionGeneration;
                }

                _instrumentLinkState = (Contracts.InstrumentLinkState)resp.InstrumentLinkState;
            }
        }

        _gateObserver?.OnHostStatusChanged(GetSessionSnapshot());

        return new Contracts.RebuildInstrumentSessionResult(
            Accepted: resp.Accepted,
            Succeeded: resp.Succeeded,
            ConnectionSessionId: string.IsNullOrWhiteSpace(resp.ConnectionSessionId) ? null : resp.ConnectionSessionId,
            ConnectionGeneration: resp.ConnectionGeneration,
            InstrumentLinkState: (Contracts.InstrumentLinkState)resp.InstrumentLinkState,
            Detail: resp.HasDetail ? resp.Detail : null);
    }

    public async Task HandleControlStreamAsync(
        IAsyncStreamReader<ControlHostMessage> requestStream,
        IServerStreamWriter<ControlServerMessage> responseStream,
        string connectionId,
        bool isTls,
        X509Certificate2? clientCertificate,
        CancellationToken cancellationToken)
    {
        // First message MUST be ControlHello.
        if (!await requestStream.MoveNext(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var firstMsg = requestStream.Current;
        if (firstMsg.PayloadCase != ControlHostMessage.PayloadOneofCase.Hello)
        {
            await responseStream.WriteAsync(new ControlServerMessage
            {
                CorrelationId = firstMsg.CorrelationId,
                Welcome = new ControlWelcome
                {
                    Accepted = false,
                    RejectCode = RejectCode.ProtocolIncompatible,
                    RejectReason = "First message on ControlStream must be ControlHello.",
                    ServerProtocolVersion = DeviceHostProtocolVersion.Current,
                },
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        var hello = firstMsg.Hello;
        var authError = AuthenticateHost(hello.DeviceHostId, isTls, clientCertificate, out var rejectCode);
        if (authError is not null)
        {
            await responseStream.WriteAsync(new ControlServerMessage
            {
                CorrelationId = firstMsg.CorrelationId,
                Welcome = new ControlWelcome
                {
                    Accepted = false,
                    RejectCode = rejectCode,
                    RejectReason = authError,
                    ServerProtocolVersion = DeviceHostProtocolVersion.Current,
                },
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!string.Equals(hello.ProtocolVersion, DeviceHostProtocolVersion.Current, StringComparison.Ordinal))
        {
            await responseStream.WriteAsync(new ControlServerMessage
            {
                CorrelationId = firstMsg.CorrelationId,
                Welcome = new ControlWelcome
                {
                    Accepted = false,
                    RejectCode = RejectCode.ProtocolIncompatible,
                    RejectReason = $"Unsupported protocol version '{hello.ProtocolVersion}'.",
                    ServerProtocolVersion = DeviceHostProtocolVersion.Current,
                },
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        var handle = new ControlStreamHandle(connectionId, responseStream);
        long assignedAccessGen = 0;
        var assignedAccessSessionId = string.Empty;
        long currentEpoch = 0;
        long epochSeqAfterRead = 0;
        bool canAcceptNow = false;
        RejectCode? dupRejectCode = null;
        string? dupRejectReason = null;

        lock (_stateLock)
        {
            if (_activeControl is not null)
            {
                dupRejectCode = string.Equals(_boundDeviceHostId, hello.DeviceHostId, StringComparison.Ordinal)
                    ? RejectCode.DuplicateActiveControl
                    : RejectCode.ExtraHostNotAllowed;
                dupRejectReason = dupRejectCode == RejectCode.DuplicateActiveControl
                    ? $"Duplicate active ControlStream for DeviceHostId '{hello.DeviceHostId}' rejected."
                    : $"Extra DeviceHostId '{hello.DeviceHostId}' rejected; single-host limit active.";
            }
        }

        Contracts.ConfirmedOperationsBackfillResult? backfill = null;
        if (dupRejectCode is null)
        {
            currentEpoch = await ReadAuthoritativeEpochAsync(cancellationToken).ConfigureAwait(false);
            lock (_stateLock)
            {
                epochSeqAfterRead = _epochUpdateSequence;
            }
            if (_runtimeService is not null)
            {
                var candidateIds = hello.LocalUnknownOperationIds
                    .Concat(hello.PendingOperationIds)
                    .Select(id => Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty)
                    .Where(id => id != Guid.Empty)
                    .Distinct()
                    .ToArray();

                if (candidateIds.Length > 0)
                {
                    backfill = await _runtimeService.GetConfirmedOperationIntersectionAsync(
                        candidateIds,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        lock (_stateLock)
        {
            // Reject duplicate active control connection WITHOUT kicking the existing valid one!
            if (_activeControl is not null)
            {
                dupRejectCode = string.Equals(_boundDeviceHostId, hello.DeviceHostId, StringComparison.Ordinal)
                    ? RejectCode.DuplicateActiveControl
                    : RejectCode.ExtraHostNotAllowed;
                dupRejectReason = dupRejectCode == RejectCode.DuplicateActiveControl
                    ? $"Duplicate active ControlStream for DeviceHostId '{hello.DeviceHostId}' rejected."
                    : $"Extra DeviceHostId '{hello.DeviceHostId}' rejected; single-host limit active.";
            }
            else
            {
                _accessGeneration++;
                assignedAccessGen = _accessGeneration;
                assignedAccessSessionId = Guid.NewGuid().ToString("D");
                _boundAccessSessionId = assignedAccessSessionId;
                if (_epochUpdateSequence == epochSeqAfterRead && _syncedAuthorityEpoch < currentEpoch)
                {
                    _syncedAuthorityEpoch = currentEpoch;
                    _epochUpdateSequence++;
                }
                else
                {
                    currentEpoch = _syncedAuthorityEpoch;
                }
                _activeControl = handle;
                _boundDeviceHostId = hello.DeviceHostId;
                _boundHostSessionId = hello.HostSessionId;
                _boundHostGeneration = hello.HostGeneration;
                _boundConnectionSessionId = hello.ConnectionSessionId;
                _boundConnectionGeneration = hello.ConnectionGeneration;
                _hardwareIdentity = hello.HardwareIdentity is not null
                    ? new Contracts.DeviceHardwareIdentity(
                        hello.HardwareIdentity.SerialNumber,
                        hello.HardwareIdentity.Model,
                        hello.HardwareIdentity.FirmwareVersion,
                        hello.HardwareIdentity.HardwareVersion)
                    : null;

                if (hello.StatusSnapshot is not null)
                {
                    ApplyHostStatusSnapshotLocked(hello.StatusSnapshot);
                }

                // Production connections always reconcile; transport recovery alone is not an operator action.
                if (_runtimeService is not null || _hasConnectedBefore || hello.HasUnreconciledState)
                {
                    _requiresReconciliation = true;
                    _canAcceptNewOrdinaryWork = false;
                    _lastGateReason = hello.HasUnreconciledState
                        ? "DeviceHost reported unreconciled state."
                        : "DeviceHost connected; automatic recovery verification required.";
                }

                _hasConnectedBefore = true;
                // Control stream alone never opens ordinary work; RawSpectrumStream must also bind.
                canAcceptNow = false;
            }
        }

        if (dupRejectCode is not null)
        {
            await SendControlRejectAsync(
                responseStream,
                firstMsg.CorrelationId,
                dupRejectCode.Value,
                dupRejectReason!,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var welcome = new ControlWelcome
        {
            Accepted = true,
            RejectCode = RejectCode.Unspecified,
            BoundDeviceHostId = hello.DeviceHostId,
            BoundHostSessionId = hello.HostSessionId,
            BoundAccessGeneration = assignedAccessGen,
            BoundAccessSessionId = assignedAccessSessionId,
            AuthorityEpoch = currentEpoch,
            ServerProtocolVersion = DeviceHostProtocolVersion.Current,
            CanAcceptNewOrdinaryWork = canAcceptNow,
        };
        if (backfill is { ConfirmedOperationIds.Count: > 0 })
        {
            foreach (var opId in backfill.ConfirmedOperationIds)
            {
                welcome.ConfirmedOperationIds.Add(opId.ToString("D"));
            }

            if (backfill.LastConfirmationId.HasValue)
            {
                welcome.LastConfirmationId = backfill.LastConfirmationId.Value.ToString("D");
            }

            if (backfill.LastConfirmedAtUtc.HasValue)
            {
                welcome.LastConfirmedAtUtc = backfill.LastConfirmedAtUtc.Value.ToString("O");
            }
        }

        await responseStream.WriteAsync(new ControlServerMessage
        {
            CorrelationId = firstMsg.CorrelationId,
            Welcome = welcome,
        }, cancellationToken).ConfigureAwait(false);

        using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var writerTask = handle.RunWriterLoopAsync(streamCts.Token);

        try
        {
            while (await requestStream.MoveNext(streamCts.Token).ConfigureAwait(false))
            {
                var msg = requestStream.Current;
                if (msg.PayloadCase == ControlHostMessage.PayloadOneofCase.EventNotice)
                {
                    var notice = msg.EventNotice;
                    var isRecoveryTriggerEvent = notice.EventType is "LocalCliStopExecuted" or "LocalControlledStop" or "InstrumentDisconnected";
                    var hasSnapshot = notice.StatusSnapshot is not null;
                    string? triggerReason = null;

                    lock (_stateLock)
                    {
                        if (notice.StatusSnapshot is { } statusSnap)
                        {
                            ApplyHostStatusSnapshotLocked(statusSnap);
                        }

                        if (isRecoveryTriggerEvent)
                        {
                            triggerReason = notice.HasDetail
                                ? notice.Detail
                                : notice.EventType switch
                                {
                                    "LocalCliStopExecuted" => "Local CLI stop executed on DeviceHost; operator recovery confirmation required.",
                                    "InstrumentDisconnected" => "Instrument TCP disconnected during active operation; reconciliation and operator confirmation required.",
                                    _ => $"{notice.EventType} reported by DeviceHost; operator recovery confirmation required.",
                                };
                            _canAcceptNewOrdinaryWork = false;
                            _requiresOperatorConfirmation = true;
                            _lastGateReason = triggerReason;
                        }
                    }

                    if (isRecoveryTriggerEvent)
                    {
                        if (notice.HasOperationId &&
                            Guid.TryParse(notice.OperationId, out var affectedOpId) &&
                            _runtimeService is not null)
                        {
                            try
                            {
                                await _runtimeService.MarkOperationRequiresRecoveryConfirmationAsync(
                                    affectedOpId,
                                    triggerReason,
                                    streamCts.Token).ConfigureAwait(false);
                            }
                            catch
                            {
                                // Best-effort from stream event handler.
                            }
                        }

                        var (revokedEpoch, _) = await RevokePermitInRuntimeAsync(
                            Contracts.InstrumentGateStates.BlockedReconciling,
                            triggerReason!,
                            streamCts.Token).ConfigureAwait(false);

                        handle.EnqueueGateUpdate(new GateUpdateNotice
                        {
                            CanAcceptNewOrdinaryWork = false,
                            AuthorityEpoch = revokedEpoch,
                            Reason = triggerReason!,
                        });

                        _gateObserver?.OnCommunicationReconnected(hello.DeviceHostId, hasUnreconciledState: true);
                    }

                    if (hasSnapshot || string.Equals(notice.EventType, "HostStatusSnapshotChanged", StringComparison.Ordinal))
                    {
                        _gateObserver?.OnHostStatusChanged(GetSessionSnapshot());
                    }

                    continue;
                }

                if (!string.IsNullOrEmpty(msg.CorrelationId) &&
                    _pendingControlRequests.TryRemove(msg.CorrelationId, out var tcs))
                {
                    tcs.TrySetResult(msg);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stream closed.
        }
        catch (IOException)
        {
            // Transport disconnected.
        }
        finally
        {
            await streamCts.CancelAsync().ConfigureAwait(false);
            handle.CompleteWriters();
            try
            {
                await writerTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore writer shutdown errors.
            }

            var wasActive = false;
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeControl, handle))
                {
                    _activeControl = null;
                    _boundAccessSessionId = null;
                    _canAcceptNewOrdinaryWork = false;
                    _hostCanExecuteNewScan = false;
                    _requiresReconciliation = true;
                    _lastGateReason = "ControlStream disconnected.";
                    wasActive = true;
                }
            }

            if (wasActive)
            {
                FailAllPending(_pendingControlRequests, "ControlStream disconnected.");
                var (_, runtimeSynced) = await RevokePermitInRuntimeAsync(
                    Contracts.InstrumentGateStates.BlockedCommunication,
                    "ControlStream disconnected.",
                    CancellationToken.None).ConfigureAwait(false);
                _gateObserver?.OnCommunicationDisconnected("ControlStream disconnected.", runtimeSynced);
            }
        }
    }

    public async Task HandleRawSpectrumStreamAsync(
        IAsyncStreamReader<SpectrumHostMessage> requestStream,
        IServerStreamWriter<SpectrumServerMessage> responseStream,
        string connectionId,
        bool isTls,
        X509Certificate2? clientCertificate,
        CancellationToken cancellationToken)
    {
        if (!await requestStream.MoveNext(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var firstMsg = requestStream.Current;
        if (firstMsg.PayloadCase != SpectrumHostMessage.PayloadOneofCase.Bind)
        {
            await responseStream.WriteAsync(new SpectrumServerMessage
            {
                CorrelationId = firstMsg.CorrelationId,
                BindResponse = new SpectrumBindResponse
                {
                    Accepted = false,
                    RejectCode = RejectCode.ProtocolIncompatible,
                    RejectReason = "First message on RawSpectrumStream must be SpectrumBindRequest.",
                },
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        var bind = firstMsg.Bind;
        var authError = AuthenticateHost(bind.DeviceHostId, isTls, clientCertificate, out var rejectCode);
        if (authError is not null)
        {
            await responseStream.WriteAsync(new SpectrumServerMessage
            {
                CorrelationId = firstMsg.CorrelationId,
                BindResponse = new SpectrumBindResponse
                {
                    Accepted = false,
                    RejectCode = rejectCode,
                    RejectReason = authError,
                },
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        var handle = new SpectrumStreamHandle(connectionId, responseStream);
        RejectCode bindRejectCode = RejectCode.Unspecified;
        string? bindRejectReason = null;
        bool shouldNotifyReconnected = false;
        bool hasUnreconciled = false;
        ControlStreamHandle? controlToOpen = null;
        long openEpoch = 0;

        lock (_stateLock)
        {
            if (_activeControl is null)
            {
                bindRejectCode = RejectCode.ControlNotBound;
                bindRejectReason = "RawSpectrumStream cannot bind before an active ControlStream is established.";
            }
            else if (!string.Equals(_boundDeviceHostId, bind.DeviceHostId, StringComparison.Ordinal) ||
                     !string.Equals(_boundHostSessionId, bind.HostSessionId, StringComparison.Ordinal) ||
                     string.IsNullOrWhiteSpace(_boundAccessSessionId) ||
                     !string.Equals(_boundAccessSessionId, bind.AccessSessionId, StringComparison.Ordinal))
            {
                bindRejectCode = RejectCode.SessionMismatch;
                bindRejectReason = "RawSpectrumStream DeviceHostId, HostSessionId, or AccessSessionId does not match active ControlStream.";
            }
            else if (_boundHostGeneration != bind.HostGeneration ||
                     _accessGeneration != bind.AccessGeneration)
            {
                bindRejectCode = RejectCode.GenerationMismatch;
                bindRejectReason = "RawSpectrumStream HostGeneration or AccessGeneration does not match active ControlStream.";
            }
            else
            {
                _activeSpectrum = handle;
                // Initial clean connect (no unreconciled state and no prior disconnect) may open acceptance.
                if (!_requiresReconciliation && !_requiresOperatorConfirmation)
                {
                    _canAcceptNewOrdinaryWork = true;
                    _lastGateReason = null;
                    controlToOpen = _activeControl;
                    openEpoch = _syncedAuthorityEpoch;
                }

                shouldNotifyReconnected = true;
                hasUnreconciled = _requiresReconciliation || _requiresOperatorConfirmation;
            }
        }

        if (bindRejectReason is not null)
        {
            await responseStream.WriteAsync(new SpectrumServerMessage
            {
                CorrelationId = firstMsg.CorrelationId,
                BindResponse = new SpectrumBindResponse
                {
                    Accepted = false,
                    RejectCode = bindRejectCode,
                    RejectReason = bindRejectReason,
                },
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        await responseStream.WriteAsync(new SpectrumServerMessage
        {
            CorrelationId = firstMsg.CorrelationId,
            BindResponse = new SpectrumBindResponse
            {
                Accepted = true,
                RejectCode = RejectCode.Unspecified,
            },
        }, cancellationToken).ConfigureAwait(false);

        controlToOpen?.EnqueueGateUpdate(new GateUpdateNotice
        {
            CanAcceptNewOrdinaryWork = true,
            AuthorityEpoch = openEpoch,
            Reason = "Initial clean dual-stream binding accepted.",
        });

        if (shouldNotifyReconnected)
        {
            _gateObserver?.OnCommunicationReconnected(bind.DeviceHostId, hasUnreconciled);
        }

        using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var writerTask = handle.RunWriterLoopAsync(streamCts.Token);

        try
        {
            while (await requestStream.MoveNext(streamCts.Token).ConfigureAwait(false))
            {
                var msg = requestStream.Current;
                if (!string.IsNullOrEmpty(msg.CorrelationId) &&
                    _pendingSpectrumRequests.TryRemove(msg.CorrelationId, out var tcs))
                {
                    tcs.TrySetResult(msg);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stream closed.
        }
        catch (IOException)
        {
            // Transport disconnected.
        }
        finally
        {
            await streamCts.CancelAsync().ConfigureAwait(false);
            handle.CompleteWriter();
            try
            {
                await writerTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore writer shutdown errors.
            }

            var wasActive = false;
            ControlStreamHandle? activeControlForNotice = null;
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeSpectrum, handle))
                {
                    _activeSpectrum = null;
                    _canAcceptNewOrdinaryWork = false;
                    _requiresReconciliation = true;
                    _lastGateReason = "RawSpectrumStream disconnected.";
                    activeControlForNotice = _activeControl;
                    wasActive = true;
                }
            }

            if (wasActive)
            {
                FailAllPending(_pendingSpectrumRequests, "RawSpectrumStream disconnected.");
                var (revokedEpoch, runtimeSynced) = await RevokePermitInRuntimeAsync(
                    Contracts.InstrumentGateStates.BlockedCommunication,
                    "RawSpectrumStream disconnected.",
                    CancellationToken.None).ConfigureAwait(false);

                activeControlForNotice?.EnqueueGateUpdate(new GateUpdateNotice
                {
                    CanAcceptNewOrdinaryWork = false,
                    AuthorityEpoch = revokedEpoch,
                    Reason = "RawSpectrumStream disconnected.",
                });

                _gateObserver?.OnCommunicationDisconnected("RawSpectrumStream disconnected.", runtimeSynced);
            }
        }
    }

    public async Task<Contracts.DeviceCommandDispatchResult> DispatchPassiveScanAsync(
        Contracts.PassiveScanCommandRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ControlStreamHandle control;
        string hostSessionId;

        lock (_stateLock)
        {
            if (_activeControl is null || _activeSpectrum is null || !_canAcceptNewOrdinaryWork)
            {
                return new Contracts.DeviceCommandDispatchResult(
                    request.OperationId,
                    request.DeviceCommandId,
                    Contracts.DeviceCommandStatus.Rejected,
                    _boundHostGeneration,
                    _boundConnectionGeneration,
                    Contracts.DeviceOperationState.NotExecuted,
                    0,
                    _lastGateReason ?? "New ordinary acceptance is currently closed.");
            }

            control = _activeControl;
            hostSessionId = _boundHostSessionId ?? string.Empty;
        }

        var correlationId = Guid.NewGuid().ToString("N");
        var message = new ControlServerMessage
        {
            CorrelationId = correlationId,
            DispatchCommand = new DispatchCommandRequest
            {
                OperationId = request.OperationId,
                DeviceCommandId = request.DeviceCommandId,
                ActionType = request.ActionType,
                ActionVersion = request.ActionVersion,
                SemanticDigest = request.SemanticDigest,
                ExpectedHostSessionId = hostSessionId,
                ExpectedConnectionSessionId = request.ExpectedConnectionSessionId ?? string.Empty,
                ExpectedConnectionGeneration = 0,
                ExpectedAccessGeneration = 0,
                ExpectedAccessSessionId = request.ExpectedAccessSessionId ?? string.Empty,
                AuthorityEpoch = request.AuthorityEpoch ?? 0,
                PassiveScan = new PassiveScanParameters
                {
                    StartWavelengthNm = request.StartWavelengthNm,
                    EndWavelengthNm = request.EndWavelengthNm,
                    IntervalNm = request.IntervalNm,
                    ScanSpeedCode = request.ScanSpeedCode,
                },
            },
        };

        var reply = await SendControlRequestAsync(control, correlationId, message, isUrgentStop: false, cancellationToken).ConfigureAwait(false);
        var resp = reply.CommandResponse;
        return new Contracts.DeviceCommandDispatchResult(
            resp.OperationId,
            resp.DeviceCommandId,
            (Contracts.DeviceCommandStatus)resp.Status,
            resp.HostGeneration,
            resp.ConnectionGeneration,
            (Contracts.DeviceOperationState)resp.ExecutionState,
            resp.ObservedPoints,
            resp.HasDetail ? resp.Detail : null);
    }

    public async Task<Contracts.DeviceStopResult> DispatchStopAsync(
        Contracts.DeviceStopRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ControlStreamHandle control;
        string? hostSessionId;
        long hostGen;
        lock (_stateLock)
        {
            if (_activeControl is null)
            {
                throw new InvalidOperationException("ControlStream is not connected.");
            }

            control = _activeControl;
            hostSessionId = _boundHostSessionId;
            hostGen = _boundHostGeneration;
        }

        var correlationId = Guid.NewGuid().ToString("N");
        var message = new ControlServerMessage
        {
            CorrelationId = correlationId,
            DispatchStop = new DispatchStopRequest
            {
                StopOperationId = request.StopOperationId,
                TargetOperationId = request.TargetOperationId,
                TargetHostSessionId = hostSessionId ?? string.Empty,
                TargetHostGeneration = hostGen,
                Reason = request.Reason,
                PriorityUrgent = request.PriorityUrgent,
            },
        };

        var reply = await SendControlRequestAsync(control, correlationId, message, isUrgentStop: true, cancellationToken).ConfigureAwait(false);
        var resp = reply.StopResponse;
        return new Contracts.DeviceStopResult(
            resp.StopOperationId,
            resp.TargetOperationId,
            (Contracts.DeviceStopStatus)resp.Status,
            resp.EvidenceGap,
            resp.ObservedPoints,
            resp.HasDetail ? resp.Detail : null);
    }

    public async Task<Contracts.DeviceOperationQueryResult> QueryOperationAsync(
        string operationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        ControlStreamHandle control;
        lock (_stateLock)
        {
            if (_activeControl is null)
            {
                throw new InvalidOperationException("ControlStream is not connected.");
            }

            control = _activeControl;
        }

        var correlationId = Guid.NewGuid().ToString("N");
        var message = new ControlServerMessage
        {
            CorrelationId = correlationId,
            QueryOperation = new QueryOperationRequest { OperationId = operationId },
        };

        var reply = await SendControlRequestAsync(control, correlationId, message, isUrgentStop: false, cancellationToken).ConfigureAwait(false);
        var resp = reply.QueryResponse;
        return new Contracts.DeviceOperationQueryResult(
            resp.OperationId,
            resp.Found,
            resp.HasDeviceCommandId ? resp.DeviceCommandId : null,
            resp.HasSemanticDigest ? resp.SemanticDigest : null,
            resp.HostGeneration,
            resp.ConnectionGeneration,
            (Contracts.DeviceOperationState)resp.ExecutionState,
            resp.ObservedPoints,
            resp.UnackedChunkCount,
            resp.EvidenceGap,
            resp.HasDetail ? resp.Detail : null,
            resp.RequiresRecoveryConfirmation);
    }

    public async Task<Contracts.DeviceSpoolBatchResult> FetchSpoolChunksAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        uint maxChunks = DeviceHostProtocolLimits.MaxBatchChunks,
        uint maxBytes = DeviceHostProtocolLimits.MaxBatchBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);

        SpectrumStreamHandle spectrum;
        lock (_stateLock)
        {
            if (_activeSpectrum is null)
            {
                throw new InvalidOperationException("RawSpectrumStream is not connected.");
            }

            spectrum = _activeSpectrum;
        }

        var clampedChunks = Math.Clamp(maxChunks == 0 ? (uint)DeviceHostProtocolLimits.MaxBatchChunks : maxChunks, 1u, (uint)DeviceHostProtocolLimits.MaxBatchChunks);
        var clampedBytes = Math.Clamp(maxBytes == 0 ? (uint)DeviceHostProtocolLimits.MaxBatchBytes : maxBytes, 1u, (uint)DeviceHostProtocolLimits.MaxBatchBytes);

        var correlationId = Guid.NewGuid().ToString("N");
        var message = new SpectrumServerMessage
        {
            CorrelationId = correlationId,
            FetchChunks = new FetchSpoolChunksRequest
            {
                OperationId = operationId,
                StreamId = streamId,
                FromChunkIndex = fromChunkIndex,
                MaxChunks = clampedChunks,
                MaxBytes = clampedBytes,
            },
        };

        var reply = await SendSpectrumRequestAsync(spectrum, correlationId, message, cancellationToken).ConfigureAwait(false);
        var resp = reply.ChunksResponse;
        var items = resp.Chunks.Select(c => new Contracts.DeviceSpoolChunk(
            c.OperationId,
            c.StreamId,
            c.ChunkIndex,
            c.StartPointIndex,
            c.PointCount,
            c.Payload.ToByteArray(),
            c.ChunkDigest,
            c.IsFinalChunk)).ToArray();

        return new Contracts.DeviceSpoolBatchResult(
            resp.OperationId,
            resp.StreamId,
            items,
            resp.HasMore,
            resp.TotalUnackedRemaining);
    }

    public async Task<Contracts.DeviceSpoolAckResult> AckSpoolRangeAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        uint toChunkIndexInclusive,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);

        SpectrumStreamHandle spectrum;
        lock (_stateLock)
        {
            if (_activeSpectrum is null)
            {
                throw new InvalidOperationException("RawSpectrumStream is not connected.");
            }

            spectrum = _activeSpectrum;
        }

        var correlationId = Guid.NewGuid().ToString("N");
        var message = new SpectrumServerMessage
        {
            CorrelationId = correlationId,
            AckRange = new AckSpoolRangeRequest
            {
                OperationId = operationId,
                StreamId = streamId,
                FromChunkIndex = fromChunkIndex,
                ToChunkIndexInclusive = toChunkIndexInclusive,
            },
        };

        var reply = await SendSpectrumRequestAsync(spectrum, correlationId, message, cancellationToken).ConfigureAwait(false);
        var resp = reply.AckResponse;
        return new Contracts.DeviceSpoolAckResult(
            resp.OperationId,
            resp.StreamId,
            resp.Accepted,
            resp.DeletedCount,
            resp.HasDetail ? resp.Detail : null);
    }

    /// <summary>
    /// Enqueues a non-correlated HeartbeatPing on the normal control queue (used for keepalive and congestion tests).
    /// </summary>
    public ValueTask EnqueueNormalControlPingAsync(string nonce, CancellationToken cancellationToken = default)
    {
        ControlStreamHandle? control;
        lock (_stateLock)
        {
            control = _activeControl;
        }

        if (control is null)
        {
            throw new InvalidOperationException("ControlStream is not connected.");
        }

        return control.WriteNormalAsync(new ControlServerMessage
        {
            CorrelationId = string.Empty,
            HeartbeatPing = new HeartbeatPing
            {
                Nonce = nonce,
                UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            },
        }, cancellationToken);
    }

    private void ApplyHostStatusSnapshotLocked(HostStatusSnapshot snap)
    {
        if (!string.IsNullOrWhiteSpace(snap.ConnectionSessionId))
        {
            _boundConnectionSessionId = snap.ConnectionSessionId;
        }

        if (snap.ConnectionGeneration > 0)
        {
            _boundConnectionGeneration = snap.ConnectionGeneration;
        }

        if (snap.HardwareIdentity is not null)
        {
            _hardwareIdentity = new Contracts.DeviceHardwareIdentity(
                snap.HardwareIdentity.SerialNumber,
                snap.HardwareIdentity.Model,
                snap.HardwareIdentity.FirmwareVersion,
                snap.HardwareIdentity.HardwareVersion);
        }

        _instrumentLinkState = (Contracts.InstrumentLinkState)snap.InstrumentLinkState;
        _instrumentState = FormatInstrumentState(snap.InstrumentState);
        _instrumentErrorCode = snap.HasInstrumentErrorCode ? snap.InstrumentErrorCode : null;
        _hostCanExecuteNewScan = snap.CanExecuteNewScan;
        _hostBlockingReasons = snap.BlockingReasons
            .Select(r => new Contracts.HostBlockingReason(
                (Contracts.HostBlockingReasonCode)r.Code,
                r.Summary,
                r.NextStep))
            .ToArray();
        _pendingSpoolChunks = snap.PendingSpoolChunks;
        _activeOperationId = snap.HasActiveOperationId && !string.IsNullOrWhiteSpace(snap.ActiveOperationId)
            ? snap.ActiveOperationId
            : null;
    }

    private static string FormatInstrumentState(InstrumentStateCode state) => state switch
    {
        InstrumentStateCode.Idle => "Idle",
        InstrumentStateCode.Busy => "Busy",
        InstrumentStateCode.Init => "Init",
        InstrumentStateCode.Error => "Error",
        InstrumentStateCode.Disconnected => "Disconnected",
        _ => "Unknown",
    };

    private string? AuthenticateHost(
        string deviceHostId,
        bool isTls,
        X509Certificate2? clientCertificate,
        out RejectCode rejectCode)
    {
        var registered = _registry.GetAuthorizedHost();
        if (registered is null || !registered.Enabled)
        {
            rejectCode = RejectCode.UnknownHost;
            return "No pre-registered DeviceHost is enabled on Server.";
        }

        if (string.IsNullOrWhiteSpace(deviceHostId) ||
            !string.Equals(registered.DeviceHostId, deviceHostId, StringComparison.Ordinal))
        {
            rejectCode = _boundDeviceHostId is not null
                ? RejectCode.ExtraHostNotAllowed
                : RejectCode.UnknownHost;
            return $"DeviceHostId '{deviceHostId}' is not the pre-registered authorized host.";
        }

        if (isTls)
        {
            if (clientCertificate is null)
            {
                rejectCode = RejectCode.UnauthenticatedCert;
                return "TCP mTLS connection requires a verified client certificate.";
            }

            if (!string.IsNullOrWhiteSpace(registered.AllowedClientCertThumbprint) &&
                !string.Equals(clientCertificate.Thumbprint, registered.AllowedClientCertThumbprint, StringComparison.OrdinalIgnoreCase))
            {
                rejectCode = RejectCode.CertIdentityMismatch;
                return $"Client certificate thumbprint does not match registered DeviceHostId '{registered.DeviceHostId}'.";
            }

            if (!string.IsNullOrWhiteSpace(registered.AllowedClientCertSubject) &&
                !string.Equals(clientCertificate.Subject, registered.AllowedClientCertSubject, StringComparison.OrdinalIgnoreCase))
            {
                rejectCode = RejectCode.CertIdentityMismatch;
                return $"Client certificate subject '{clientCertificate.Subject}' does not match registered DeviceHostId '{registered.DeviceHostId}'.";
            }
        }

        rejectCode = RejectCode.Unspecified;
        return null;
    }

    private async Task<ControlHostMessage> SendControlRequestAsync(
        ControlStreamHandle handle,
        string correlationId,
        ControlServerMessage message,
        bool isUrgentStop,
        CancellationToken cancellationToken)
    {
        if (!isUrgentStop)
        {
            var current = Interlocked.Increment(ref _inFlightRequests);
            if (current > DeviceHostProtocolLimits.MaxInFlightRequests)
            {
                Interlocked.Decrement(ref _inFlightRequests);
                throw new InvalidOperationException(
                    $"Max in-flight correlated requests ({DeviceHostProtocolLimits.MaxInFlightRequests}) exceeded.");
            }
        }
        else
        {
            Interlocked.Increment(ref _inFlightRequests);
        }

        var tcs = new TaskCompletionSource<ControlHostMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingControlRequests[correlationId] = tcs;

        try
        {
            if (isUrgentStop)
            {
                await handle.WriteUrgentStopAsync(message, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await handle.WriteNormalAsync(message, cancellationToken).ConfigureAwait(false);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ControlRequestTimeout);
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        finally
        {
            _pendingControlRequests.TryRemove(correlationId, out _);
            Interlocked.Decrement(ref _inFlightRequests);
        }
    }

    private async Task<SpectrumHostMessage> SendSpectrumRequestAsync(
        SpectrumStreamHandle handle,
        string correlationId,
        SpectrumServerMessage message,
        CancellationToken cancellationToken)
    {
        var current = Interlocked.Increment(ref _inFlightRequests);
        if (current > DeviceHostProtocolLimits.MaxInFlightRequests)
        {
            Interlocked.Decrement(ref _inFlightRequests);
            throw new InvalidOperationException(
                $"Max in-flight correlated requests ({DeviceHostProtocolLimits.MaxInFlightRequests}) exceeded.");
        }

        var tcs = new TaskCompletionSource<SpectrumHostMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingSpectrumRequests[correlationId] = tcs;

        try
        {
            await handle.WriteAsync(message, cancellationToken).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ChunkFetchTimeout);
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        finally
        {
            _pendingSpectrumRequests.TryRemove(correlationId, out _);
            Interlocked.Decrement(ref _inFlightRequests);
        }
    }

    private static Task SendControlRejectAsync(
        IServerStreamWriter<ControlServerMessage> writer,
        string correlationId,
        RejectCode code,
        string reason,
        CancellationToken cancellationToken) =>
        writer.WriteAsync(new ControlServerMessage
        {
            CorrelationId = correlationId,
            Welcome = new ControlWelcome
            {
                Accepted = false,
                RejectCode = code,
                RejectReason = reason,
                ServerProtocolVersion = DeviceHostProtocolVersion.Current,
            },
        }, cancellationToken);

    private async Task<long> ReadAuthoritativeEpochAsync(CancellationToken cancellationToken)
    {
        if (_runtimeService is null)
        {
            lock (_stateLock)
            {
                return _syncedAuthorityEpoch;
            }
        }

        await _epochSyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long seqBefore;
            lock (_stateLock)
            {
                seqBefore = _epochUpdateSequence;
            }

            var runtime = await _runtimeService.GetRuntimeAsync(_instrumentId, cancellationToken).ConfigureAwait(false);
            var epoch = runtime?.AuthorityEpoch ?? 1;
            lock (_stateLock)
            {
                if (_epochUpdateSequence == seqBefore)
                {
                    _syncedAuthorityEpoch = Math.Max(_syncedAuthorityEpoch, epoch);
                    _epochUpdateSequence++;
                }
                else
                {
                    _syncedAuthorityEpoch = Math.Max(_syncedAuthorityEpoch, epoch);
                }

                return _syncedAuthorityEpoch;
            }
        }
        finally
        {
            _epochSyncLock.Release();
        }
    }

    private async Task<(long AuthorityEpoch, bool RuntimeSynced)> RevokePermitInRuntimeAsync(
        string gateState,
        string reason,
        CancellationToken cancellationToken)
    {
        if (_runtimeService is null)
        {
            lock (_stateLock)
            {
                return (_syncedAuthorityEpoch, false);
            }
        }

        await _epochSyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var updated = await _runtimeService.UpdateGateStateAsync(
                _instrumentId,
                gateState,
                reason,
                requiresOperatorConfirmation: GetSessionSnapshot().RequiresOperatorConfirmation,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            lock (_stateLock)
            {
                _syncedAuthorityEpoch = Math.Max(_syncedAuthorityEpoch, updated.AuthorityEpoch);
                _epochUpdateSequence++;
                return (_syncedAuthorityEpoch, true);
            }
        }
        catch
        {
            lock (_stateLock)
            {
                return (_syncedAuthorityEpoch, false);
            }
        }
        finally
        {
            _epochSyncLock.Release();
        }
    }

    private static void FailAllPending<T>(ConcurrentDictionary<string, TaskCompletionSource<T>> pending, string reason)
    {
        foreach (var kvp in pending)
        {
            if (pending.TryRemove(kvp.Key, out var tcs))
            {
                tcs.TrySetException(new IOException(reason));
            }
        }
    }

    private sealed class ControlStreamHandle
    {
        private readonly IServerStreamWriter<ControlServerMessage> _writer;
        private readonly Channel<ControlServerMessage> _urgentStopQueue;
        private readonly Channel<ControlServerMessage> _normalQueue;
        private readonly Channel<byte> _wakeSignal;
        private readonly Lock _gateLock = new();
        private readonly HashSet<string> _pendingConfirmedOpIds = new(StringComparer.Ordinal);
        private GateUpdateNotice? _pendingGateUpdate;
        private string? _pendingConfirmationId;
        private string? _pendingConfirmedAtUtc;
        private bool _completed;

        public ControlStreamHandle(string connectionId, IServerStreamWriter<ControlServerMessage> writer)
        {
            ConnectionId = connectionId;
            _writer = writer;
            _urgentStopQueue = Channel.CreateBounded<ControlServerMessage>(new BoundedChannelOptions(64)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
            _normalQueue = Channel.CreateBounded<ControlServerMessage>(new BoundedChannelOptions(DeviceHostProtocolLimits.PerStreamQueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
            _wakeSignal = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false,
            });
        }

        public string ConnectionId { get; }

        public async ValueTask WriteUrgentStopAsync(ControlServerMessage message, CancellationToken ct)
        {
            await _urgentStopQueue.Writer.WriteAsync(message, ct).ConfigureAwait(false);
            _wakeSignal.Writer.TryWrite(1);
        }

        public async ValueTask WriteNormalAsync(ControlServerMessage message, CancellationToken ct)
        {
            await _normalQueue.Writer.WriteAsync(message, ct).ConfigureAwait(false);
            _wakeSignal.Writer.TryWrite(1);
        }

        public bool EnqueueGateUpdate(GateUpdateNotice notice)
        {
            ArgumentNullException.ThrowIfNull(notice);

            lock (_gateLock)
            {
                if (_completed)
                {
                    return false;
                }

                if (_pendingGateUpdate is null || notice.AuthorityEpoch >= _pendingGateUpdate.AuthorityEpoch)
                {
                    _pendingGateUpdate = notice.Clone();
                    _pendingGateUpdate.ConfirmedOperationIds.Clear();
                }
                else if (!notice.CanAcceptNewOrdinaryWork)
                {
                    // Preserve higher epoch while tightening fail-closed gate closure.
                    _pendingGateUpdate.CanAcceptNewOrdinaryWork = false;
                    if (notice.HasReason)
                    {
                        _pendingGateUpdate.Reason = notice.Reason;
                    }
                }

                foreach (var opId in notice.ConfirmedOperationIds)
                {
                    if (!string.IsNullOrWhiteSpace(opId))
                    {
                        _pendingConfirmedOpIds.Add(opId);
                    }
                }

                if (notice.HasConfirmationId && !string.IsNullOrWhiteSpace(notice.ConfirmationId))
                {
                    _pendingConfirmationId = notice.ConfirmationId;
                }

                if (notice.HasConfirmedAtUtc && !string.IsNullOrWhiteSpace(notice.ConfirmedAtUtc))
                {
                    _pendingConfirmedAtUtc = notice.ConfirmedAtUtc;
                }
            }

            _wakeSignal.Writer.TryWrite(1);
            return true;
        }

        private ControlServerMessage? TryTakePendingGateUpdate()
        {
            GateUpdateNotice? notice;
            lock (_gateLock)
            {
                if (_pendingGateUpdate is null)
                {
                    return null;
                }

                notice = _pendingGateUpdate;
                _pendingGateUpdate = null;

                foreach (var opId in _pendingConfirmedOpIds)
                {
                    notice.ConfirmedOperationIds.Add(opId);
                }

                _pendingConfirmedOpIds.Clear();

                if (!string.IsNullOrWhiteSpace(_pendingConfirmationId) && !notice.HasConfirmationId)
                {
                    notice.ConfirmationId = _pendingConfirmationId;
                }

                if (!string.IsNullOrWhiteSpace(_pendingConfirmedAtUtc) && !notice.HasConfirmedAtUtc)
                {
                    notice.ConfirmedAtUtc = _pendingConfirmedAtUtc;
                }

                _pendingConfirmationId = null;
                _pendingConfirmedAtUtc = null;
            }

            return new ControlServerMessage
            {
                CorrelationId = Guid.NewGuid().ToString("N"),
                GateUpdate = notice,
            };
        }

        public void CompleteWriters()
        {
            lock (_gateLock)
            {
                _completed = true;
            }

            _urgentStopQueue.Writer.TryComplete();
            _normalQueue.Writer.TryComplete();
            _wakeSignal.Writer.TryComplete();
        }

        public async Task RunWriterLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                while (_wakeSignal.Reader.TryRead(out _))
                {
                }

                // Always drain ALL urgent Stop messages before ANY GateUpdate or normal message.
                if (_urgentStopQueue.Reader.TryRead(out var urgent))
                {
                    await _writer.WriteAsync(urgent, ct).ConfigureAwait(false);
                    continue;
                }

                // Coalesced control-plane GateUpdate preempts normal messages and is never dropped when normal queue is full.
                if (TryTakePendingGateUpdate() is { } gateMsg)
                {
                    await _writer.WriteAsync(gateMsg, ct).ConfigureAwait(false);
                    continue;
                }

                if (_normalQueue.Reader.TryRead(out var normal))
                {
                    await _writer.WriteAsync(normal, ct).ConfigureAwait(false);
                    continue;
                }

                if (!await _wakeSignal.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (_urgentStopQueue.Reader.TryRead(out var finalUrgent))
                    {
                        await _writer.WriteAsync(finalUrgent, ct).ConfigureAwait(false);
                    }

                    if (TryTakePendingGateUpdate() is { } finalGate)
                    {
                        await _writer.WriteAsync(finalGate, ct).ConfigureAwait(false);
                    }

                    while (_normalQueue.Reader.TryRead(out var finalNormal))
                    {
                        await _writer.WriteAsync(finalNormal, ct).ConfigureAwait(false);
                    }

                    break;
                }
            }
        }
    }

    private sealed class SpectrumStreamHandle
    {
        private readonly IServerStreamWriter<SpectrumServerMessage> _writer;
        private readonly Channel<SpectrumServerMessage> _queue;

        public SpectrumStreamHandle(string connectionId, IServerStreamWriter<SpectrumServerMessage> writer)
        {
            ConnectionId = connectionId;
            _writer = writer;
            _queue = Channel.CreateBounded<SpectrumServerMessage>(new BoundedChannelOptions(DeviceHostProtocolLimits.PerStreamQueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
        }

        public string ConnectionId { get; }

        public ValueTask WriteAsync(SpectrumServerMessage message, CancellationToken ct)
            => _queue.Writer.WriteAsync(message, ct);

        public void CompleteWriter() => _queue.Writer.TryComplete();

        public async Task RunWriterLoopAsync(CancellationToken ct)
        {
            await foreach (var msg in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await _writer.WriteAsync(msg, ct).ConfigureAwait(false);
            }
        }
    }
}
