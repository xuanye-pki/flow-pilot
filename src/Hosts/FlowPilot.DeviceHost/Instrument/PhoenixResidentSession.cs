using System.Buffers.Binary;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.DeviceHost.Instrument;

public enum StartupStage
{
    LockVerified = 1,
    DirectoryPermissionsVerified = 2,
    SqliteOpenedAndRecovered = 3,
    InstrumentConnectedAndLoggedIn = 4,
    HardwareIdentityVerified = 5,
    Reconciled = 6,
}

public sealed record PhoenixHardwareIdentity(
    string SerialNumber,
    string Model,
    string FirmwareVersion,
    string HardwareVersion);

public sealed class PhoenixConnectionOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; }
    public int AuthKey { get; set; } = 1;
    public string ControllerUserName { get; set; } = "flowpilot-devicehost";
    public string? ExpectedSerialNumber { get; set; }
    public string? ExpectedModel { get; set; }
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(20);
}

public sealed record IdleStateObservation(
    bool Succeeded,
    PhoenixSystemState SystemState,
    uint ErrorCode,
    string? ErrorDetail);

public sealed record PassiveScanDispatchCommand(
    string OperationId,
    string DeviceCommandId,
    string ActionType,
    string ActionVersion,
    string SemanticDigest,
    long ExpectedHostGeneration,
    double StartWavelengthNm,
    double EndWavelengthNm,
    double IntervalNm,
    PhoenixScanSpeed ScanSpeed);

public sealed record PassiveScanDispatchOutcome(
    PreInvokeJournalOutcome JournalOutcome,
    CommandJournalRecord? Record,
    bool InstrumentBusy,
    bool InstrumentDisconnected,
    string? Detail,
    Task? CompletionTask = null);

public enum StopExecutionStatus
{
    Stopped = 1,
    AlreadyCompleted = 2,
    TargetNotFound = 3,
    TimedOutIsolated = 4,
    StopLogDegradedStopped = 5,
    Failed = 6,
}

public sealed record StopExecutionResult(
    string StopOperationId,
    string TargetOperationId,
    StopExecutionStatus Status,
    bool EvidenceGap,
    uint ObservedPoints,
    string? Detail);

/// <summary>
/// Manages the resident single Exclusive Controller TCP connection to Phoenix Mainboard,
/// enforcing strict startup order, pre-invoke journaling, serial channel sharing,
/// non-disruptive idle GetSysState observation, and prioritized Stop preemption with
/// controlled fault isolation on Stop timeout (ADR-0002 / ADR-0004).
/// </summary>
public sealed class PhoenixResidentSession : IAsyncDisposable
{
    private readonly PhoenixConnectionOptions _options;
    private readonly PhoenixTcpTransport _transport = new();
    private readonly SemaphoreSlim _serialChannel = new(1, 1);
    private readonly List<StartupStage> _completedStages = [];
    private readonly object _activeOpSync = new();

    private string? _activeOperationId;
    private volatile bool _stopRequested;
    private volatile bool _canAcceptNewOrdinaryWork;
    private PhoenixSystemState _lastObservedState = PhoenixSystemState.Idle;
    private uint _lastObservedErrorCode;

    private PhoenixResidentSession(DeviceHostStore store, PhoenixConnectionOptions options)
    {
        Store = store;
        _options = options;
    }

    public DeviceHostStore Store { get; }
    public PhoenixHardwareIdentity? HardwareIdentity { get; private set; }
    public bool IsConnected => _transport.IsConnected;
    public bool CanAcceptNewOrdinaryWork => _canAcceptNewOrdinaryWork && IsConnected;
    public IReadOnlyList<StartupStage> CompletedStartupStages => _completedStages;
    public PhoenixSystemState LastObservedSystemState => _lastObservedState;
    public uint LastObservedErrorCode => _lastObservedErrorCode;

    public string? ActiveOperationId
    {
        get { lock (_activeOpSync) return _activeOperationId; }
    }

    public event Action<string, string, uint, string?>? HostEventEmitted;

    /// <summary>
    /// Executes the strict DeviceHost startup sequence (ADR-0002 / ADR-0003):
    /// 1. Verify held machine-wide single-instance lock
    /// 2. Verify local storage directory permissions
    /// 3. Open exclusive SQLite & recover Journal/Spool
    /// 4. Connect single TCP & Login as Exclusive Controller
    /// 5. Verify hardware identity via GetSysInfo
    /// 6. Reconcile prior responsibilities before opening new ordinary acceptance
    /// </summary>
    public static async Task<PhoenixResidentSession> StartStrictAsync(
        ISingleInstanceLock heldLock,
        string sqliteDatabasePath,
        PhoenixConnectionOptions options,
        Func<string, bool>? faultOnJournalWrite = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(heldLock);
        ArgumentNullException.ThrowIfNull(options);

        // Stage 1: Verify single-instance lock is held and valid.
        var lockIntegrity = heldLock.VerifyIntegrity();
        if (!lockIntegrity.IsValid)
        {
            throw new InvalidOperationException(
                $"Cannot start PhoenixResidentSession: single-instance lock invalid ({lockIntegrity.Reason}).");
        }

        // Stage 2: Verify local directory permissions before touching SQLite.
        LocalDirectoryPermissionGuard.EnsureSecureDirectory(sqliteDatabasePath);

        // Stage 3: Open exclusive SQLite & recover Journal/Spool.
        var store = await DeviceHostStore.OpenAndRecoverAsync(
            sqliteDatabasePath,
            faultOnJournalWrite,
            cancellationToken).ConfigureAwait(false);

        var session = new PhoenixResidentSession(store, options);
        session._completedStages.Add(StartupStage.LockVerified);
        session._completedStages.Add(StartupStage.DirectoryPermissionsVerified);
        session._completedStages.Add(StartupStage.SqliteOpenedAndRecovered);

        try
        {
            // Stage 4: Establish single TCP connection & Login as Exclusive Controller.
            await session.ConnectAndLoginExclusiveAsync(cancellationToken).ConfigureAwait(false);
            session._completedStages.Add(StartupStage.InstrumentConnectedAndLoggedIn);

            // Stage 5: Verify hardware identity via GetSysInfo.
            await session.VerifyHardwareIdentityAsync(cancellationToken).ConfigureAwait(false);
            session._completedStages.Add(StartupStage.HardwareIdentityVerified);

            // Stage 6: Reconcile prior responsibilities.
            // Open new ordinary acceptance ONLY if no unreconciled state remains.
            session._canAcceptNewOrdinaryWork = !store.HasUnreconciledState;
            session._completedStages.Add(StartupStage.Reconciled);

            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public void SetCanAcceptNewOrdinaryWork(bool allowed)
    {
        _canAcceptNewOrdinaryWork = allowed;
    }

    /// <summary>
    /// Idle GetSysState observation over the same serial channel.
    /// Observation failure does NOT trigger blind disconnect or retry (ADR-0002).
    /// </summary>
    public async Task<IdleStateObservation> ObserveIdleSystemStateAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected)
        {
            return new IdleStateObservation(false, PhoenixSystemState.Error, 0, "Instrument is not connected.");
        }

        await _serialChannel.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsConnected)
            {
                return new IdleStateObservation(false, PhoenixSystemState.Error, 0, "Instrument is not connected.");
            }

            var exchange = await _transport.SendSingleResponseAsync(
                PhoenixCommandIds.GetSysState,
                arguments: null,
                timeout: _options.CommandTimeout,
                cancellationToken).ConfigureAwait(false);

            if (!exchange.Succeeded || exchange.FinalResponse is null || exchange.FinalResponse.Data.Length < 5)
            {
                // Deliberately do NOT close or reconnect on an observation timeout/error!
                return new IdleStateObservation(
                    false,
                    _lastObservedState,
                    _lastObservedErrorCode,
                    exchange.ErrorDetail ?? "GetSysState observation failed.");
            }

            var state = (PhoenixSystemState)exchange.FinalResponse.Data[0];
            var errorCode = BinaryPrimitives.ReadUInt32LittleEndian(exchange.FinalResponse.Data.AsSpan(1, 4));
            _lastObservedState = state;
            _lastObservedErrorCode = errorCode;
            return new IdleStateObservation(true, state, errorCode, null);
        }
        finally
        {
            _serialChannel.Release();
        }
    }

    public async Task<PassiveScanDispatchOutcome> DispatchPassiveScanAsync(
        PassiveScanDispatchCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!IsConnected)
        {
            return new PassiveScanDispatchOutcome(
                PreInvokeJournalOutcome.JournalWriteFailed,
                null,
                InstrumentBusy: false,
                InstrumentDisconnected: true,
                Detail: "Instrument is disconnected.");
        }

        // Pre-invoke Command Journal MUST succeed BEFORE touching instrument socket!
        var journalResult = await Store.TryJournalPreInvokeAsync(
            command.OperationId,
            command.DeviceCommandId,
            command.ActionType,
            command.ActionVersion,
            command.SemanticDigest,
            command.ExpectedHostGeneration,
            cancellationToken).ConfigureAwait(false);

        if (journalResult.Outcome != PreInvokeJournalOutcome.Journaled)
        {
            return new PassiveScanDispatchOutcome(
                journalResult.Outcome,
                journalResult.Record,
                InstrumentBusy: false,
                InstrumentDisconnected: false,
                Detail: journalResult.ErrorDetail);
        }

        lock (_activeOpSync)
        {
            if (_activeOperationId is not null)
            {
                // Another scan is currently running on this exclusive controller.
                // Transition this journaled command to NotExecuted because we never wrote to socket.
                _ = Store.TransitionOperationStateAsync(
                    command.OperationId,
                    JournalExecutionState.NotExecuted,
                    detail: "Instrument busy with another active operation.",
                    cancellationToken: CancellationToken.None);

                return new PassiveScanDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: true,
                    InstrumentDisconnected: false,
                    Detail: $"Instrument busy with active operation '{_activeOperationId}'.");
            }

            _activeOperationId = command.OperationId;
            _stopRequested = false;
        }

        // Launch scan execution asynchronously so the control stream stays responsive for Stop/Query!
        var completionTask = Task.Run(() => RunPassiveScanLoopAsync(command), CancellationToken.None);
        return new PassiveScanDispatchOutcome(
            PreInvokeJournalOutcome.Journaled,
            journalResult.Record,
            InstrumentBusy: false,
            InstrumentDisconnected: false,
            Detail: "Accepted",
            CompletionTask: completionTask);
    }

    public async Task<StopExecutionResult> DispatchStopAsync(
        string stopOperationId,
        string targetOperationId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stopOperationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetOperationId);

        var opRecord = await Store.GetOperationAsync(targetOperationId, cancellationToken).ConfigureAwait(false);
        if (opRecord is null)
        {
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                StopExecutionStatus.TargetNotFound,
                EvidenceGap: false,
                ObservedPoints: 0,
                Detail: $"Operation '{targetOperationId}' not found in DeviceHost journal.");
        }

        if (opRecord.State == JournalExecutionState.Completed)
        {
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                StopExecutionStatus.AlreadyCompleted,
                EvidenceGap: opRecord.EvidenceGap,
                ObservedPoints: opRecord.ObservedPoints,
                Detail: "Operation already completed naturally.");
        }

        // Signal high-priority preemption to any active passive scan loop.
        _stopRequested = true;

        await _serialChannel.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Re-check whether natural completion won the race before acquiring serial channel.
            opRecord = await Store.GetOperationAsync(targetOperationId, cancellationToken).ConfigureAwait(false);
            if (opRecord is { State: JournalExecutionState.Completed })
            {
                return new StopExecutionResult(
                    stopOperationId,
                    targetOperationId,
                    StopExecutionStatus.AlreadyCompleted,
                    EvidenceGap: opRecord.EvidenceGap,
                    ObservedPoints: opRecord.ObservedPoints,
                    Detail: "Operation completed naturally before Stop reached instrument.");
            }

            if (!IsConnected)
            {
                return new StopExecutionResult(
                    stopOperationId,
                    targetOperationId,
                    StopExecutionStatus.Failed,
                    EvidenceGap: true,
                    ObservedPoints: opRecord?.ObservedPoints ?? 0,
                    Detail: "Instrument connection already closed.");
            }

            // Send CancelStop(0x06, 0x02) targeting ScanPassive (0x02, 0x12).
            byte[] cancelArgs = [PhoenixCommandIds.ScanPassive.Command, PhoenixCommandIds.ScanPassive.SubCommand];
            var cancelExchange = await _transport.SendMultiResponseAsync(
                PhoenixCommandIds.CancelStop,
                cancelArgs,
                _options.StopTimeout,
                cancellationToken).ConfigureAwait(false);

            if (cancelExchange.TimedOut)
            {
                // Controlled fault isolation: Stop timed out -> actively close TCP socket!
                _transport.Close();
                _canAcceptNewOrdinaryWork = false;
                await Store.TransitionOperationStateAsync(
                    targetOperationId,
                    JournalExecutionState.Unknown,
                    evidenceGap: true,
                    detail: $"Stop '{stopOperationId}' timed out; TCP closed for controlled fault isolation.",
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                return new StopExecutionResult(
                    stopOperationId,
                    targetOperationId,
                    StopExecutionStatus.TimedOutIsolated,
                    EvidenceGap: true,
                    ObservedPoints: opRecord?.ObservedPoints ?? 0,
                    Detail: "CancelStop timed out; instrument TCP closed for controlled fault isolation.");
            }

            if (cancelExchange.Disconnected)
            {
                _canAcceptNewOrdinaryWork = false;
                await Store.TransitionOperationStateAsync(
                    targetOperationId,
                    JournalExecutionState.Unknown,
                    evidenceGap: true,
                    detail: $"Instrument disconnected during Stop '{stopOperationId}'.",
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                return new StopExecutionResult(
                    stopOperationId,
                    targetOperationId,
                    StopExecutionStatus.Failed,
                    EvidenceGap: true,
                    ObservedPoints: opRecord?.ObservedPoints ?? 0,
                    Detail: "Instrument disconnected during Stop.");
            }

            // Verify GetSysState == Idle (best-effort bounded check).
            var stateExchange = await _transport.SendSingleResponseAsync(
                PhoenixCommandIds.GetSysState,
                arguments: null,
                timeout: _options.StopTimeout,
                cancellationToken).ConfigureAwait(false);

            if (stateExchange.Succeeded && stateExchange.FinalResponse is { Data.Length: >= 5 })
            {
                _lastObservedState = (PhoenixSystemState)stateExchange.FinalResponse.Data[0];
                _lastObservedErrorCode = BinaryPrimitives.ReadUInt32LittleEndian(stateExchange.FinalResponse.Data.AsSpan(1, 4));
            }

            await Store.TransitionOperationStateAsync(
                targetOperationId,
                JournalExecutionState.Interrupted,
                detail: $"Stopped by '{stopOperationId}' ({reason}).",
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var updated = await Store.GetOperationAsync(targetOperationId, cancellationToken).ConfigureAwait(false);
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                StopExecutionStatus.Stopped,
                EvidenceGap: false,
                ObservedPoints: updated?.ObservedPoints ?? 0,
                Detail: "Stopped cleanly.");
        }
        finally
        {
            _serialChannel.Release();
        }
    }

    public async Task GracefulLogoutAndCloseAsync(CancellationToken cancellationToken = default)
    {
        _canAcceptNewOrdinaryWork = false;
        await _serialChannel.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsConnected)
            {
                var logoutArgs = PhoenixPayloadCodec.EncodeLoginRequest(
                    PhoenixLoginType.Logout,
                    _options.AuthKey,
                    _options.ControllerUserName);
                await _transport.SendSingleResponseAsync(
                    PhoenixCommandIds.UserLogin,
                    logoutArgs,
                    _options.CommandTimeout,
                    cancellationToken).ConfigureAwait(false);
                _transport.Close();
            }
        }
        finally
        {
            _serialChannel.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await GracefulLogoutAndCloseAsync().ConfigureAwait(false);
        }
        catch
        {
            _transport.Close();
        }

        await _transport.DisposeAsync().ConfigureAwait(false);
        await Store.DisposeAsync().ConfigureAwait(false);
        _serialChannel.Dispose();
    }

    private async Task ConnectAndLoginExclusiveAsync(CancellationToken cancellationToken)
    {
        await _transport.ConnectAsync(_options.Host, _options.Port, _options.ConnectTimeout, cancellationToken).ConfigureAwait(false);

        var loginArgs = PhoenixPayloadCodec.EncodeLoginRequest(
            PhoenixLoginType.Login,
            _options.AuthKey,
            _options.ControllerUserName);

        var loginExchange = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.UserLogin,
            loginArgs,
            _options.CommandTimeout,
            cancellationToken).ConfigureAwait(false);

        if (!loginExchange.Succeeded ||
            loginExchange.FinalResponse is not { ResponseType: PhoenixResponseType.Success })
        {
            var reason = loginExchange.FinalResponse?.ResponseType.ToString() ?? loginExchange.ErrorDetail ?? "Unknown";
            throw new InvalidOperationException($"Exclusive Controller login failed: {reason}");
        }

        await Store.IncrementConnectionGenerationAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task VerifyHardwareIdentityAsync(CancellationToken cancellationToken)
    {
        var infoExchange = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetSysInfo,
            arguments: null,
            _options.CommandTimeout,
            cancellationToken).ConfigureAwait(false);

        if (!infoExchange.Succeeded ||
            infoExchange.FinalResponse is not { ResponseType: PhoenixResponseType.Success })
        {
            throw new InvalidOperationException(
                $"GetSysInfo hardware identity query failed: {infoExchange.ErrorDetail ?? infoExchange.FinalResponse?.ResponseType.ToString()}");
        }

        var (sn, model, fw, hw) = PhoenixPayloadCodec.DecodeSystemInfo(infoExchange.FinalResponse.Data);
        if (string.IsNullOrWhiteSpace(sn) || string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("GetSysInfo returned empty hardware identity.");
        }

        if (!string.IsNullOrWhiteSpace(_options.ExpectedSerialNumber) &&
            !string.Equals(sn, _options.ExpectedSerialNumber, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Hardware serial number mismatch: expected '{_options.ExpectedSerialNumber}', actual '{sn}'.");
        }

        if (!string.IsNullOrWhiteSpace(_options.ExpectedModel) &&
            !string.Equals(model, _options.ExpectedModel, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Hardware model mismatch: expected '{_options.ExpectedModel}', actual '{model}'.");
        }

        HardwareIdentity = new PhoenixHardwareIdentity(sn, model, fw, hw);
    }

    private async Task RunPassiveScanLoopAsync(PassiveScanDispatchCommand command)
    {
        uint nextPointIndex = 0;
        uint nextChunkIndex = 0;
        var emptyReads = 0;

        try
        {
            // Step 1: SetScanSpeed + ScanPassive under serial channel.
            await _serialChannel.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!IsConnected)
                {
                    await Store.TransitionOperationStateAsync(
                        command.OperationId, JournalExecutionState.NotExecuted, detail: "Disconnected before send.").ConfigureAwait(false);
                    return;
                }

                await Store.TransitionOperationStateAsync(
                    command.OperationId, JournalExecutionState.InFlight).ConfigureAwait(false);

                var speedExchange = await _transport.SendSingleResponseAsync(
                    PhoenixCommandIds.SetScanSpeed,
                    [(byte)command.ScanSpeed],
                    _options.CommandTimeout).ConfigureAwait(false);

                if (!speedExchange.Succeeded || speedExchange.FinalResponse?.ResponseType != PhoenixResponseType.Success)
                {
                    await Store.TransitionOperationStateAsync(
                        command.OperationId,
                        speedExchange.TimedOut || speedExchange.Disconnected ? JournalExecutionState.Unknown : JournalExecutionState.Failed,
                        detail: $"SetScanSpeed failed: {speedExchange.ErrorDetail ?? speedExchange.FinalResponse?.ResponseType.ToString()}").ConfigureAwait(false);
                    return;
                }

                var scanArgs = PhoenixPayloadCodec.EncodeScanRangeRequest(
                    (float)command.StartWavelengthNm,
                    (float)command.EndWavelengthNm,
                    (float)command.IntervalNm);

                var startExchange = await _transport.SendSingleResponseAsync(
                    PhoenixCommandIds.ScanPassive,
                    scanArgs,
                    _options.CommandTimeout).ConfigureAwait(false);

                if (!startExchange.Succeeded || startExchange.FinalResponse?.ResponseType != PhoenixResponseType.Success)
                {
                    await Store.TransitionOperationStateAsync(
                        command.OperationId,
                        startExchange.TimedOut || startExchange.Disconnected ? JournalExecutionState.Unknown : JournalExecutionState.Failed,
                        detail: $"ScanPassive failed: {startExchange.ErrorDetail ?? startExchange.FinalResponse?.ResponseType.ToString()}").ConfigureAwait(false);
                    return;
                }
            }
            finally
            {
                _serialChannel.Release();
            }

            // Step 2: Poll ScanPassiveRead with high-priority Stop preemption between every frame.
            while (true)
            {
                if (_stopRequested)
                {
                    // Yield so DispatchStopAsync can execute CancelStop cleanly.
                    return;
                }

                PhoenixWireExchange readExchange;
                await _serialChannel.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_stopRequested)
                    {
                        return;
                    }

                    if (!IsConnected)
                    {
                        await Store.TransitionOperationStateAsync(
                            command.OperationId,
                            JournalExecutionState.Interrupted,
                            observedPoints: nextPointIndex,
                            detail: "Instrument disconnected during passive scan; partial spectrum preserved.").ConfigureAwait(false);
                        return;
                    }

                    readExchange = await _transport.SendSingleResponseAsync(
                        PhoenixCommandIds.ScanPassiveRead,
                        PhoenixPayloadCodec.EncodePassiveReadRequest(nextPointIndex),
                        _options.CommandTimeout).ConfigureAwait(false);
                }
                finally
                {
                    _serialChannel.Release();
                }

                if (readExchange.Disconnected || readExchange.TimedOut || readExchange.FinalResponse is null)
                {
                    await Store.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Unknown,
                        observedPoints: nextPointIndex,
                        evidenceGap: true,
                        detail: $"Passive scan read failed: {readExchange.ErrorDetail}").ConfigureAwait(false);
                    return;
                }

                var resp = readExchange.FinalResponse;
                if (resp.ResponseType == PhoenixResponseType.CommandNotExecuted)
                {
                    // Under Lambda35Peak_0_4_5_18, CancelStop clears passive buffer and returns CommandNotExecuted.
                    await Store.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Interrupted,
                        observedPoints: nextPointIndex,
                        detail: "Passive scan cancelled (CommandNotExecuted).").ConfigureAwait(false);
                    return;
                }

                if (resp.ResponseType != PhoenixResponseType.MoreData &&
                    resp.ResponseType != PhoenixResponseType.Success)
                {
                    await Store.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Failed,
                        observedPoints: nextPointIndex,
                        detail: $"ScanPassiveRead returned {resp.ResponseType}.").ConfigureAwait(false);
                    return;
                }

                var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(resp.Data);
                var isFinal = resp.ResponseType == PhoenixResponseType.Success;

                if (decoded.Points.Count > 0)
                {
                    emptyReads = 0;
                    var rawBytes = PhoenixPayloadCodec.EncodeWavelengthPoints(decoded.Points);
                    var digest = ChunkDigestCalculator.ComputeSha256Hex(rawBytes);

                    await Store.AppendSpoolChunkAsync(
                        command.OperationId,
                        streamId: "primary",
                        chunkIndex: nextChunkIndex,
                        startPointIndex: decoded.StartIndex,
                        pointCount: (uint)decoded.Points.Count,
                        payload: rawBytes,
                        chunkDigest: digest,
                        isFinalChunk: isFinal).ConfigureAwait(false);

                    nextChunkIndex++;
                    nextPointIndex = decoded.StartIndex + (uint)decoded.Points.Count;

                    if (isFinal)
                    {
                        ReleaseActiveOperation(command.OperationId);
                    }

                    await Store.TransitionOperationStateAsync(
                        command.OperationId,
                        isFinal ? JournalExecutionState.Completed : JournalExecutionState.InFlight,
                        observedPoints: nextPointIndex).ConfigureAwait(false);

                    HostEventEmitted?.Invoke(
                        isFinal ? "ScanCompleted" : "ScanProgress",
                        command.OperationId,
                        nextPointIndex,
                        null);
                }
                else if (isFinal)
                {
                    ReleaseActiveOperation(command.OperationId);
                    await Store.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Completed,
                        observedPoints: nextPointIndex).ConfigureAwait(false);
                    HostEventEmitted?.Invoke("ScanCompleted", command.OperationId, nextPointIndex, null);
                }
                else
                {
                    // ADR-0004: Guard against infinite empty MoreData polling when instrument is Idle.
                    emptyReads++;
                    if (emptyReads >= 50)
                    {
                        var obs = await ObserveIdleSystemStateAsync().ConfigureAwait(false);
                        if (obs.Succeeded && obs.SystemState == PhoenixSystemState.Idle)
                        {
                            await Store.TransitionOperationStateAsync(
                                command.OperationId,
                                JournalExecutionState.Interrupted,
                                observedPoints: nextPointIndex,
                                detail: "Instrument reported Idle while returning empty MoreData.").ConfigureAwait(false);
                            return;
                        }

                        emptyReads = 0;
                    }
                }

                if (isFinal)
                {
                    return;
                }

                await Task.Delay(_options.PollInterval).ConfigureAwait(false);
            }
        }
        finally
        {
            ReleaseActiveOperation(command.OperationId);
        }
    }

    private void ReleaseActiveOperation(string operationId)
    {
        lock (_activeOpSync)
        {
            if (string.Equals(_activeOperationId, operationId, StringComparison.Ordinal))
            {
                _activeOperationId = null;
            }
        }
    }
}
