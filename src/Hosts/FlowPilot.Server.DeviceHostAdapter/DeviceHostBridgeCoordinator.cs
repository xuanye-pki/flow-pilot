using System.Collections.Concurrent;
using System.Globalization;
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
public sealed class DeviceHostBridgeCoordinator : Contracts.IDeviceHostGateway, Contracts.IDeviceHostInstrumentTarget
{
    private readonly Contracts.IDeviceHostRegistry _registry;
    private readonly Contracts.IDeviceHostGateObserver? _gateObserver;
    private readonly Contracts.IInstrumentRuntimeService? _runtimeService;
    private readonly string _defaultInstrumentId;
    private readonly Contracts.InstrumentsPersistenceOptions? _persistenceOptions;
    private Contracts.RegisteredInstrument? _expectedTarget;
    private string? _reportedInstrumentId;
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
    private HashSet<string> _boundCapabilities = new(StringComparer.Ordinal);
    private bool _hasConnectedBefore;
    private bool _requiresReconciliation;
    private bool _requiresOperatorConfirmation;
    private bool _canAcceptNewOrdinaryWork;
    private long _recoveryRevision;
    private int _pendingRecoveryRevocations;
    private string? _lastGateReason;
    private Contracts.InstrumentLinkState _instrumentLinkState = Contracts.InstrumentLinkState.Unspecified;
    private string _instrumentState = "Unknown";
    private uint? _instrumentErrorCode;
    private bool _hostCanExecuteNewScan;
    private IReadOnlyList<Contracts.HostBlockingReason> _hostBlockingReasons = [];
    private uint _pendingSpoolChunks;
    private string? _activeOperationId;
    private Contracts.DeviceInstrumentTelemetry? _telemetry;
    private DateTimeOffset? _lastTelemetryObservedAtUtc;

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
        _defaultInstrumentId = string.IsNullOrWhiteSpace(persistenceOptions?.DefaultInstrumentId)
            ? "inst-phoenix-1"
            : persistenceOptions.DefaultInstrumentId.Trim();
    }

    public TimeSpan ControlRequestTimeout { get; set; } = DeviceHostProtocolLimits.ControlRequestTimeout;
    public TimeSpan ChunkFetchTimeout { get; set; } = DeviceHostProtocolLimits.ChunkFetchTimeout;

    private bool ManagedSelection => _persistenceOptions?.UseManagedInstrumentSelection == true;

    private string? CurrentInstrumentId => ManagedSelection
        ? Volatile.Read(ref _expectedTarget)?.InstrumentId : _defaultInstrumentId;

    public Contracts.DeviceHostSessionSnapshot GetSessionSnapshot()
    {
        lock (_stateLock)
        {
            return BuildSessionSnapshotLocked();
        }
    }

    private Contracts.DeviceHostSessionSnapshot BuildSessionSnapshotLocked()
    {
        var hasBoundSpectrum = _activeSpectrum is not null && _activeSpectrum.AccessSessionId == _boundAccessSessionId;
        return new Contracts.DeviceHostSessionSnapshot(
            DeviceHostId: _boundDeviceHostId,
            HostSessionId: _boundHostSessionId,
            HostGeneration: _boundHostGeneration,
            ConnectionSessionId: _boundConnectionSessionId,
            ConnectionGeneration: _boundConnectionGeneration,
            AccessGeneration: _accessGeneration,
            AuthorityEpoch: _syncedAuthorityEpoch,
            ControlStreamConnected: _activeControl is not null,
            SpectrumStreamConnected: hasBoundSpectrum,
            ControlConnectionId: _activeControl?.ConnectionId,
            SpectrumConnectionId: _activeSpectrum?.ConnectionId,
            CanAcceptNewOrdinaryWork: _canAcceptNewOrdinaryWork && _activeControl is not null && hasBoundSpectrum &&
                (!ManagedSelection || MatchesManagedTargetLocked()),
            RequiresReconciliation: _requiresReconciliation,
            RequiresOperatorConfirmation: _requiresOperatorConfirmation,
            HardwareIdentity: _hardwareIdentity,
            LastGateReason: _lastGateReason,
            AccessSessionId: _boundAccessSessionId,
            InstrumentLinkState: _instrumentLinkState,
            InstrumentState: _instrumentState,
            InstrumentErrorCode: _instrumentErrorCode,
            CanExecuteNewScan: _hostCanExecuteNewScan && _activeControl is not null && hasBoundSpectrum &&
                (!ManagedSelection || MatchesManagedTargetLocked()),
            BlockingReasons: _hostBlockingReasons,
            PendingSpoolChunks: _pendingSpoolChunks,
            ActiveOperationId: _activeOperationId,
            RecoveryRevision: _recoveryRevision,
            RecoveryRevocationPending: _pendingRecoveryRevocations > 0,
            SelectedInstrumentId: _reportedInstrumentId,
            Telemetry: _telemetry);
    }

    public void MarkReconciliationRequired(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        lock (_stateLock)
        {
            _requiresReconciliation = true;
            _canAcceptNewOrdinaryWork = false;
            _recoveryRevision++;
            _lastGateReason = reason;
        }
    }

    public bool TryReopenAcceptanceAfterReconciliation(
        Contracts.DeviceHostSessionSnapshot reconciledSession,
        long authorityEpoch)
    {
        lock (_stateLock)
        {
            if (!HasCurrentRecoveryEvidenceLocked(reconciledSession) ||
                !_hostCanExecuteNewScan || _requiresOperatorConfirmation || authorityEpoch != _syncedAuthorityEpoch)
            {
                return false;
            }

            _requiresReconciliation = false;
            _canAcceptNewOrdinaryWork = true;
            _lastGateReason = null;
            return true;
        }
    }

    public bool TryMarkRecoveryReadyForConfirmation(Contracts.DeviceHostSessionSnapshot reconciledSession)
    {
        lock (_stateLock)
        {
            if (!HasCurrentRecoveryEvidenceLocked(reconciledSession) ||
                _hostBlockingReasons.Any(r => !r.AllowsRecoveryConfirmation))
            {
                return false;
            }

            _requiresReconciliation = false;
            return true;
        }
    }

    public bool SynchronizeRecoveryAcceptance(
        Contracts.DeviceHostSessionSnapshot reconciledSession,
        long authorityEpoch,
        Contracts.TechnicalConfirmationSummary? confirmation)
    {
        lock (_stateLock)
        {
            if (_activeControl is null || _activeSpectrum is null || authorityEpoch < _syncedAuthorityEpoch ||
                !HasCurrentRecoveryEvidenceLocked(reconciledSession) ||
                (_requiresOperatorConfirmation && confirmation is null) ||
                _hostBlockingReasons.Any(r => r.Code != Contracts.HostBlockingReasonCode.ConfirmationSyncPending &&
                    (confirmation is null || !r.AllowsRecoveryConfirmation)))
            {
                return false;
            }

            if (_hostCanExecuteNewScan && _syncedAuthorityEpoch == authorityEpoch &&
                !_requiresOperatorConfirmation && confirmation is null)
            {
                return true;
            }

            var notice = new GateUpdateNotice
            {
                CanAcceptNewOrdinaryWork = true,
                AuthorityEpoch = authorityEpoch,
                Reason = confirmation?.Reason ?? "Automatic recovery verification completed.",
                SpectrumBindCorrelationId = _activeSpectrum.BindCorrelationId,
                ConnectionSessionId = ManagedSelection ? _boundConnectionSessionId ?? string.Empty : string.Empty,
            };
            if (confirmation is not null)
            {
                notice.ConfirmationId = confirmation.ConfirmationId.ToString("D");
                notice.ConfirmedAtUtc = confirmation.ConfirmedAtUtc.ToString("O");
                notice.ConfirmedOperationIds.AddRange((confirmation.ConfirmedOperationIds ?? []).Select(id => id.ToString("D")));
            }

            if (_activeControl.EnqueueGateUpdate(notice))
            {
                _syncedAuthorityEpoch = authorityEpoch;
                _epochUpdateSequence++;
                _requiresOperatorConfirmation = false;
                _hostCanExecuteNewScan = false;
            }

            // The next status observation must reflect DeviceHost's independent eligibility check.
            return false;
        }
    }

    private bool HasCurrentRecoveryEvidenceLocked(Contracts.DeviceHostSessionSnapshot reconciledSession) =>
        GetSessionSnapshot().IsSameRecoverySession(reconciledSession) &&
        _instrumentLinkState == Contracts.InstrumentLinkState.Connected &&
        _instrumentState == "Idle" && _pendingSpoolChunks == 0 && _activeOperationId is null &&
        _hardwareIdentity is not null &&
        (ManagedSelection ? MatchesManagedTargetLocked() : _persistenceOptions is null ||
            (_hardwareIdentity.SerialNumber == _persistenceOptions.DefaultInstrumentSerialNumber &&
             _hardwareIdentity.Model == _persistenceOptions.DefaultInstrumentModel));

    private bool MatchesManagedTargetLocked() =>
        _expectedTarget is { } target && _reportedInstrumentId == target.InstrumentId &&
        _hardwareIdentity is { } identity && identity.SerialNumber == target.SerialNumber &&
        identity.Model == target.ProtocolModel;

    public async Task<(Contracts.DeviceHardwareIdentity? Identity, string? Detail)> TestConnectionAsync(
        string host, int port, CancellationToken ct)
    {
        const string unavailable = "Instrument connection test could not be confirmed over the DeviceHost control stream.";
        ControlStreamHandle control;
        SpectrumStreamHandle spectrum;
        lock (_stateLock)
        {
            if (!ManagedSelection || _activeControl is null || _activeSpectrum is null ||
                _expectedTarget is not null || _reportedInstrumentId is not null)
            {
                return (null, unavailable);
            }

            control = _activeControl;
            spectrum = _activeSpectrum;
        }

        var correlationId = Guid.NewGuid().ToString("N");
        try
        {
            var reply = await SendControlRequestAsync(control, correlationId, new ControlServerMessage
            {
                CorrelationId = correlationId,
                RebuildInstrument = new RebuildInstrumentSessionRequest
                {
                    ProbeEndpoint = new InstrumentProbeEndpoint { Host = host, Port = port },
                },
            }, isUrgentStop: false, ct, requestTimeout: TimeSpan.FromSeconds(25)).ConfigureAwait(false);
            lock (_stateLock)
            {
                if (!ReferenceEquals(_activeControl, control) || !ReferenceEquals(_activeSpectrum, spectrum))
                {
                    return (null, unavailable);
                }
            }

            var result = reply.RebuildInstrumentResponse;
            return result is { Succeeded: true, ProbedIdentity: { } identity }
                ? (new(identity.SerialNumber, identity.Model, identity.FirmwareVersion, identity.HardwareVersion), null)
                : (null, result is { HasDetail: true } ? result.Detail : unavailable);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or RpcException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (null, unavailable);
        }
    }

    public async Task<Contracts.RebuildInstrumentSessionResult> ChangeTargetAsync(
        Contracts.RegisteredInstrument? target, long authorityEpoch, bool recoverTarget, CancellationToken ct)
    {
        ControlStreamHandle control;
        await _epochSyncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                if (!ManagedSelection || _activeControl is null || _activeSpectrum is null)
                {
                    return TargetChangeUnavailable("DeviceHost control and spectrum streams must both be connected.");
                }

                control = _activeControl;
                _canAcceptNewOrdinaryWork = false;
                _requiresReconciliation = true;
                _recoveryRevision++;
                if (target is not null)
                {
                    Volatile.Write(ref _expectedTarget, target);
                    _syncedAuthorityEpoch = authorityEpoch;
                    _epochUpdateSequence++;
                }
            }
        }
        finally
        {
            _epochSyncLock.Release();
        }

        var correlationId = Guid.NewGuid().ToString("N");
        var request = new RebuildInstrumentSessionRequest();
        if (target is null)
        {
            request.ReleaseTarget = true;
        }
        else
        {
            request.RecoverTarget = recoverTarget;
            request.Target = new InstrumentConnectionTarget
            {
                InstrumentId = target.InstrumentId, Host = target.Host!, Port = target.Port!.Value,
                Model = target.ProtocolModel!, SerialNumber = target.SerialNumber!,
                IsSimulator = string.Equals(target.DeviceSource, "simulator", StringComparison.Ordinal),
            };
        }

        try
        {
            var reply = await SendControlRequestAsync(control, correlationId, new ControlServerMessage
            {
                CorrelationId = correlationId,
                RebuildInstrument = request,
            }, isUrgentStop: false, ct, requestTimeout: TimeSpan.FromSeconds(25)).ConfigureAwait(false);
            var result = reply.RebuildInstrumentResponse;
            lock (_stateLock)
            {
                if (!ReferenceEquals(_activeControl, control) || result?.StatusSnapshot is null)
                {
                    return TargetChangeUnavailable("DeviceHost session changed during instrument selection.");
                }

                ApplyHostStatusSnapshotLocked(result.StatusSnapshot);
                if (_reportedInstrumentId is null && (target is null || !recoverTarget))
                {
                    Volatile.Write(ref _expectedTarget, null);
                }
            }

            if (result.Succeeded || result.Accepted && recoverTarget)
            {
                _gateObserver?.OnHostStatusChanged(GetSessionSnapshot());
            }
            return new(result.Accepted, result.Succeeded, result.ConnectionSessionId, result.ConnectionGeneration,
                (Contracts.InstrumentLinkState)result.InstrumentLinkState, result.HasDetail ? result.Detail : null);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or RpcException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return TargetChangeUnavailable("Instrument selection could not be confirmed over the DeviceHost control stream.");
        }
    }

    private static Contracts.RebuildInstrumentSessionResult TargetChangeUnavailable(string detail) =>
        new(false, false, null, 0, Contracts.InstrumentLinkState.Unspecified, detail);

    public async Task<Contracts.DeviceHostLiveSessionState> QueryHostSessionStateAsync(
        CancellationToken cancellationToken = default)
    {
        ControlStreamHandle? control;
        long recoveryRevision;
        lock (_stateLock)
        {
            control = _activeControl;
            recoveryRevision = _recoveryRevision;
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
                    recoveryRevision != _recoveryRevision ||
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
                InstrumentState: instrumentStateStr,
                LocalRecoveryOperationIds: report.LocalRecoveryOperationIds
                    .Select(id => Guid.TryParse(id, out var operationId) ? operationId : Guid.Empty)
                    .Where(id => id != Guid.Empty)
                    .Distinct()
                    .ToArray());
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
                    var confirmed = await _runtimeService.GetConfirmationsByOperationIdsAsync(
                        candidateIds, cancellationToken).ConfigureAwait(false);
                    var latest = confirmed.Values.Where(value => value.InstrumentId == CurrentInstrumentId)
                        .MaxBy(value => value.ConfirmedAtUtc);
                    if (latest is not null)
                    {
                        var ids = confirmed.Where(entry => entry.Value.ConfirmationId == latest.ConfirmationId)
                            .Select(entry => entry.Key).ToArray();
                        backfill = new Contracts.ConfirmedOperationsBackfillResult(ids, latest.ConfirmationId, latest.ConfirmedAtUtc);
                    }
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
                var helloSessionChanged =
                    !string.Equals(_boundHostSessionId, hello.HostSessionId, StringComparison.Ordinal) ||
                    _boundHostGeneration != hello.HostGeneration ||
                    !string.Equals(_boundConnectionSessionId, hello.ConnectionSessionId, StringComparison.Ordinal) ||
                    _boundConnectionGeneration != hello.ConnectionGeneration;
                _activeControl = handle;
                _boundDeviceHostId = hello.DeviceHostId;
                _boundHostSessionId = hello.HostSessionId;
                _boundHostGeneration = hello.HostGeneration;
                _boundConnectionSessionId = hello.ConnectionSessionId;
                _boundConnectionGeneration = hello.ConnectionGeneration;
                if (helloSessionChanged)
                {
                    _telemetry = null;
                    _lastTelemetryObservedAtUtc = null;
                }
                _hardwareIdentity = hello.HardwareIdentity is not null
                    ? new Contracts.DeviceHardwareIdentity(
                        hello.HardwareIdentity.SerialNumber,
                        hello.HardwareIdentity.Model,
                        hello.HardwareIdentity.FirmwareVersion,
                        hello.HardwareIdentity.HardwareVersion)
                    : null;
                _boundCapabilities = new HashSet<string>(hello.Capabilities, StringComparer.Ordinal);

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
                    if (string.Equals(notice.EventType, "InstrumentTelemetryUpdated", StringComparison.Ordinal))
                    {
                        Contracts.DeviceHostSessionSnapshot? acceptedSnapshot = null;
                        lock (_stateLock)
                        {
                            if (TryApplyTelemetryUpdateLocked(notice.StatusSnapshot))
                            {
                                acceptedSnapshot = BuildSessionSnapshotLocked();
                            }
                        }

                        if (acceptedSnapshot is not null)
                        {
                            _gateObserver?.OnInstrumentTelemetryChanged(acceptedSnapshot);
                        }
                        continue;
                    }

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
                            _requiresReconciliation = true;
                            _recoveryRevision++;
                            _pendingRecoveryRevocations++;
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

                        await FinishRecoveryRevocationAsync(
                            Contracts.InstrumentGateStates.BlockedReconciling,
                            triggerReason!,
                            streamCts.Token,
                            handle).ConfigureAwait(false);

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
            var wasActive = false;
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeControl, handle))
                {
                    _activeControl = null;
                    _boundAccessSessionId = null;
                    _boundCapabilities.Clear();
                    _canAcceptNewOrdinaryWork = false;
                    _hostCanExecuteNewScan = false;
                    _requiresReconciliation = true;
                    _recoveryRevision++;
                    _pendingRecoveryRevocations++;
                    _lastGateReason = "ControlStream disconnected.";
                    _telemetry = null;
                    _lastTelemetryObservedAtUtc = null;
                    wasActive = true;
                }
            }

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

            if (wasActive)
            {
                FailAllPending(_pendingControlRequests, "ControlStream disconnected.");
                var (_, runtimeSynced) = await FinishRecoveryRevocationAsync(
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

        var handle = new SpectrumStreamHandle(connectionId, bind.AccessSessionId, firstMsg.CorrelationId, responseStream);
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
            SpectrumBindCorrelationId = handle.BindCorrelationId,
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
            var wasActive = false;
            ControlStreamHandle? activeControlForNotice = null;
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeSpectrum, handle))
                {
                    _activeSpectrum = null;
                    _canAcceptNewOrdinaryWork = false;
                    _hostCanExecuteNewScan = false;
                    _requiresReconciliation = true;
                    _recoveryRevision++;
                    _pendingRecoveryRevocations++;
                    _lastGateReason = "RawSpectrumStream disconnected.";
                    activeControlForNotice = _activeControl;
                    wasActive = true;
                }
            }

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

            if (wasActive)
            {
                FailAllPending(_pendingSpectrumRequests, "RawSpectrumStream disconnected.");
                var (_, runtimeSynced) = await FinishRecoveryRevocationAsync(
                    Contracts.InstrumentGateStates.BlockedCommunication,
                    "RawSpectrumStream disconnected.",
                    CancellationToken.None,
                    activeControlForNotice).ConfigureAwait(false);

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

        var passiveScan = new PassiveScanParameters
        {
            StartWavelengthNm = request.StartWavelengthNm,
            EndWavelengthNm = request.EndWavelengthNm,
            IntervalNm = request.IntervalNm,
            ScanSpeedCode = request.ScanSpeedCode,
        };
        if (!string.IsNullOrWhiteSpace(request.SampleLabel))
        {
            passiveScan.SampleLabel = request.SampleLabel;
        }

        if (request.OpticalSetup is { } opt)
        {
            var protoOpt = new OpticalSetupParameters
            {
                SlitPositionIndex = opt.SlitPositionIndex,
                SlitBandwidthNm = opt.SlitBandwidthNm,
                UvLampEnabled = opt.UvLampEnabled,
                VisibleLampEnabled = opt.VisibleLampEnabled,
                MeasurementMode = opt.MeasurementMode,
            };
            if (opt.LampSwitchWavelengthNm.HasValue)
            {
                protoOpt.LampSwitchWavelengthNm = opt.LampSwitchWavelengthNm.Value;
            }

            passiveScan.OpticalSetup = protoOpt;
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
                PassiveScan = passiveScan,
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

    public async Task<Contracts.DeviceCommandDispatchResult> DispatchAutoZeroAsync(
        Contracts.AutoZeroCommandRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ControlStreamHandle control;
        string hostSessionId;
        string connectionSessionId;
        string accessSessionId;
        long authorityEpoch;

        lock (_stateLock)
        {
            if (!string.Equals(request.ActionType, "AutoZero", StringComparison.Ordinal) ||
                !string.Equals(request.ActionVersion, "v1", StringComparison.Ordinal))
            {
                return new Contracts.DeviceCommandDispatchResult(
                    request.OperationId,
                    request.DeviceCommandId,
                    Contracts.DeviceCommandStatus.Rejected,
                    _boundHostGeneration,
                    _boundConnectionGeneration,
                    Contracts.DeviceOperationState.NotExecuted,
                    0,
                    $"Unsupported action '{request.ActionType}.{request.ActionVersion}'. Only 'AutoZero.v1' is supported.");
            }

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

            if (!_boundCapabilities.Contains("AutoZero.v1"))
            {
                return new Contracts.DeviceCommandDispatchResult(
                    request.OperationId,
                    request.DeviceCommandId,
                    Contracts.DeviceCommandStatus.Rejected,
                    _boundHostGeneration,
                    _boundConnectionGeneration,
                    Contracts.DeviceOperationState.NotExecuted,
                    0,
                    "Connected DeviceHost does not advertise required capability 'AutoZero.v1'.");
            }

            if (!string.IsNullOrWhiteSpace(_activeOperationId))
            {
                return new Contracts.DeviceCommandDispatchResult(
                    request.OperationId,
                    request.DeviceCommandId,
                    Contracts.DeviceCommandStatus.InstrumentBusy,
                    _boundHostGeneration,
                    _boundConnectionGeneration,
                    Contracts.DeviceOperationState.NotExecuted,
                    0,
                    $"Instrument is busy with active operation '{_activeOperationId}'.");
            }

            control = _activeControl;
            hostSessionId = _boundHostSessionId ?? string.Empty;
            connectionSessionId = string.IsNullOrWhiteSpace(request.ExpectedConnectionSessionId)
                ? _boundConnectionSessionId ?? string.Empty
                : request.ExpectedConnectionSessionId;
            accessSessionId = string.IsNullOrWhiteSpace(request.ExpectedAccessSessionId)
                ? _boundAccessSessionId ?? string.Empty
                : request.ExpectedAccessSessionId;
            authorityEpoch = request.AuthorityEpoch is > 0
                ? request.AuthorityEpoch.Value
                : _syncedAuthorityEpoch;
        }

        var protoMode = request.Mode switch
        {
            Contracts.DeviceAutoZeroMode.Sample => AutoZeroMode.Sample,
            Contracts.DeviceAutoZeroMode.Percent100 => AutoZeroMode.Percent100,
            Contracts.DeviceAutoZeroMode.Percent0 => AutoZeroMode.Percent0,
            _ => throw new ArgumentOutOfRangeException(nameof(request), $"Unsupported AutoZero mode '{request.Mode}'."),
        };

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
                ExpectedConnectionSessionId = connectionSessionId,
                ExpectedConnectionGeneration = 0,
                ExpectedAccessGeneration = 0,
                ExpectedAccessSessionId = accessSessionId,
                AuthorityEpoch = authorityEpoch,
                AutoZero = new AutoZeroParameters { Mode = protoMode },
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
        Contracts.DeviceOpticalVerificationEvidence? opticalEvidence = null;
        if (resp.OpticalEvidence is { } ev)
        {
            DateTimeOffset? observedAt = ev.HasObservedAtUtc &&
                DateTimeOffset.TryParse(ev.ObservedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedTs)
                ? parsedTs
                : null;
            opticalEvidence = new Contracts.DeviceOpticalVerificationEvidence(
                Stage: ev.Stage,
                BlockingReason: ev.HasBlockingReason ? ev.BlockingReason : null,
                SlitApplied: ev.SlitApplied,
                VerifiedSlitPositionIndex: ev.HasVerifiedSlitPositionIndex ? ev.VerifiedSlitPositionIndex : null,
                VerifiedSlitBandwidthNm: ev.HasVerifiedSlitBandwidthNm ? ev.VerifiedSlitBandwidthNm : null,
                LampsApplied: ev.LampsApplied,
                VerifiedUvLampEnabled: ev.HasVerifiedUvLampEnabled ? ev.VerifiedUvLampEnabled : null,
                VerifiedVisibleLampEnabled: ev.HasVerifiedVisibleLampEnabled ? ev.VerifiedVisibleLampEnabled : null,
                LampSwitchApplied: ev.LampSwitchApplied,
                VerifiedLampSwitchWavelengthNm: ev.HasVerifiedLampSwitchWavelengthNm ? ev.VerifiedLampSwitchWavelengthNm : null,
                SpeedApplied: ev.SpeedApplied,
                VerifiedScanSpeedCode: ev.HasVerifiedScanSpeedCode ? ev.VerifiedScanSpeedCode : null,
                ReadinessVerified: ev.ReadinessVerified,
                BaselineOrReferenceVerified: ev.BaselineOrReferenceVerified,
                UnverifiedFields: [.. ev.UnverifiedFields],
                ObservedAtUtc: observedAt);
        }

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
            resp.RequiresRecoveryConfirmation,
            opticalEvidence);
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
            if (_activeSpectrum is null || _activeSpectrum.AccessSessionId != _boundAccessSessionId)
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
            if (_activeSpectrum is null || _activeSpectrum.AccessSessionId != _boundAccessSessionId)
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
        if (ManagedSelection && snap.ConnectionGeneration < _boundConnectionGeneration)
        {
            return;
        }
        if ((!string.IsNullOrWhiteSpace(snap.ConnectionSessionId) &&
             _boundConnectionSessionId != snap.ConnectionSessionId) ||
            (_instrumentLinkState == Contracts.InstrumentLinkState.Connected &&
             snap.InstrumentLinkState != InstrumentLinkState.Connected) ||
            (_canAcceptNewOrdinaryWork && snap.BlockingReasons.Any(reason => reason.Code is
                HostBlockingReasonCode.UnconfirmedUnknownOperation or HostBlockingReasonCode.RecoveryConfirmationRequired)))
        {
            _recoveryRevision++;
            _canAcceptNewOrdinaryWork = false;
            _requiresReconciliation = true;
            _lastGateReason = "Instrument session changed; automatic recovery verification required.";
        }

        var previousConnectionSessionId = _boundConnectionSessionId;
        var previousConnectionGeneration = _boundConnectionGeneration;
        var previousReportedInstrumentId = _reportedInstrumentId;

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
        else if (ManagedSelection)
        {
            _hardwareIdentity = null;
        }
        _reportedInstrumentId = snap.HasSelectedInstrumentId ? snap.SelectedInstrumentId : null;

        var sessionChanged =
            !string.Equals(previousConnectionSessionId, _boundConnectionSessionId, StringComparison.Ordinal) ||
            previousConnectionGeneration != _boundConnectionGeneration ||
            !string.Equals(previousReportedInstrumentId, _reportedInstrumentId, StringComparison.Ordinal);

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
        if (sessionChanged)
        {
            _telemetry = null;
            _lastTelemetryObservedAtUtc = null;
        }

        if (snap.InstrumentLinkState != InstrumentLinkState.Connected || snap.Telemetry is null)
        {
            _telemetry = null;
        }
        else
        {
            ApplyOrderedTelemetryLocked(MapTelemetry(snap.Telemetry));
        }
    }

    private bool TryApplyTelemetryUpdateLocked(HostStatusSnapshot? snap)
    {
        if (snap is null || _activeControl is null)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_boundHostSessionId) ||
            !string.Equals(snap.HostSessionId, _boundHostSessionId, StringComparison.Ordinal) ||
            snap.HostGeneration != _boundHostGeneration)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_boundConnectionSessionId) ||
            !string.Equals(snap.ConnectionSessionId, _boundConnectionSessionId, StringComparison.Ordinal) ||
            snap.ConnectionGeneration != _boundConnectionGeneration)
        {
            return false;
        }

        var expectedInstrumentId = ManagedSelection
            ? CurrentInstrumentId
            : _reportedInstrumentId ?? _defaultInstrumentId;
        if (ManagedSelection)
        {
            if (!snap.HasSelectedInstrumentId ||
                string.IsNullOrWhiteSpace(snap.SelectedInstrumentId) ||
                string.IsNullOrWhiteSpace(_reportedInstrumentId) ||
                !string.Equals(snap.SelectedInstrumentId, _reportedInstrumentId, StringComparison.Ordinal) ||
                !string.Equals(snap.SelectedInstrumentId, expectedInstrumentId, StringComparison.Ordinal))
            {
                return false;
            }
        }
        else if (snap.HasSelectedInstrumentId &&
                 !string.Equals(snap.SelectedInstrumentId, expectedInstrumentId, StringComparison.Ordinal))
        {
            return false;
        }

        if (snap.Telemetry is null)
        {
            _telemetry = null;
            return true;
        }

        if (_instrumentLinkState != Contracts.InstrumentLinkState.Connected)
        {
            return false;
        }

        return ApplyOrderedTelemetryLocked(MapTelemetry(snap.Telemetry));
    }

    private bool ApplyOrderedTelemetryLocked(Contracts.DeviceInstrumentTelemetry incoming)
    {
        if (incoming.ObservedAtUtc is not { } nextTs)
        {
            return false;
        }

        if (_lastTelemetryObservedAtUtc is { } currentTs && nextTs < currentTs)
        {
            return false;
        }

        _lastTelemetryObservedAtUtc = nextTs;
        _telemetry = incoming;
        return true;
    }

    private static Contracts.DeviceInstrumentTelemetry MapTelemetry(InstrumentTelemetrySnapshot snap)
    {
        DateTimeOffset? observedAt = snap.HasObservedAtUtc &&
            DateTimeOffset.TryParse(snap.ObservedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed
                : null;
        return new Contracts.DeviceInstrumentTelemetry(
            WavelengthNm: snap.HasWavelengthNm ? snap.WavelengthNm : null,
            SampleAdc: snap.HasSampleAdc ? snap.SampleAdc : null,
            ReferenceAdc: snap.HasReferenceAdc ? snap.ReferenceAdc : null,
            SlitWidthNm: snap.HasSlitWidthNm ? snap.SlitWidthNm : null,
            UvLampOn: snap.HasUvLampOn ? snap.UvLampOn : null,
            VisibleLampOn: snap.HasVisibleLampOn ? snap.VisibleLampOn : null,
            CellChangerPosition: snap.HasCellChangerPosition ? snap.CellChangerPosition : null,
            CellChangerModel: snap.HasCellChangerModel ? snap.CellChangerModel : null,
            MeasurementMode: snap.HasMeasurementMode ? snap.MeasurementMode : null,
            ObservedAtUtc: observedAt);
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
        CancellationToken cancellationToken,
        TimeSpan? requestTimeout = null)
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
            timeoutCts.CancelAfter(requestTimeout ?? ControlRequestTimeout);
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

            var runtime = CurrentInstrumentId is { } instrumentId
                ? await _runtimeService.GetRuntimeAsync(instrumentId, cancellationToken).ConfigureAwait(false)
                : null;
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
            if (CurrentInstrumentId is not { } instrumentId)
            {
                lock (_stateLock)
                {
                    return (_syncedAuthorityEpoch, false);
                }
            }

            var updated = await _runtimeService.UpdateGateStateAsync(
                instrumentId,
                gateState,
                reason,
                requiresOperatorConfirmation: gateState == Contracts.InstrumentGateStates.BlockedReconciling,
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

    private async Task<(long AuthorityEpoch, bool RuntimeSynced)> FinishRecoveryRevocationAsync(
        string gateState,
        string reason,
        CancellationToken cancellationToken,
        ControlStreamHandle? controlToNotify = null)
    {
        try
        {
            var result = await RevokePermitInRuntimeAsync(gateState, reason, cancellationToken).ConfigureAwait(false);
            controlToNotify?.EnqueueGateUpdate(new GateUpdateNotice
            {
                CanAcceptNewOrdinaryWork = false,
                AuthorityEpoch = result.AuthorityEpoch,
                Reason = reason,
            });
            return result;
        }
        finally
        {
            lock (_stateLock)
            {
                _pendingRecoveryRevocations--;
            }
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

                if (_pendingGateUpdate is null ||
                    !string.IsNullOrEmpty(notice.ConnectionSessionId) &&
                    notice.ConnectionSessionId != _pendingGateUpdate.ConnectionSessionId ||
                    notice.AuthorityEpoch >= _pendingGateUpdate.AuthorityEpoch)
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

                if (notice.HasConfirmationId && _pendingConfirmationId != notice.ConfirmationId)
                {
                    // Superseded confirmations can be reread from durable records on the next pass.
                    _pendingConfirmedOpIds.Clear();
                    _pendingConfirmationId = notice.ConfirmationId;
                    _pendingConfirmedAtUtc = null;
                }

                foreach (var opId in notice.ConfirmedOperationIds)
                {
                    if (!string.IsNullOrWhiteSpace(opId))
                    {
                        _pendingConfirmedOpIds.Add(opId);
                    }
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

        public SpectrumStreamHandle(string connectionId, string accessSessionId, string bindCorrelationId,
            IServerStreamWriter<SpectrumServerMessage> writer)
        {
            ConnectionId = connectionId;
            AccessSessionId = accessSessionId;
            BindCorrelationId = bindCorrelationId;
            _writer = writer;
            _queue = Channel.CreateBounded<SpectrumServerMessage>(new BoundedChannelOptions(DeviceHostProtocolLimits.PerStreamQueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
        }

        public string ConnectionId { get; }
        public string AccessSessionId { get; }
        public string BindCorrelationId { get; }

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
