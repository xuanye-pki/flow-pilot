using System.Buffers.Binary;
using System.Text.Json;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Protocol.V1;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using Microsoft.Data.Sqlite;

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
    public bool AwaitSelectedInstrument { get; set; }
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; }
    public int AuthKey { get; set; } = 1;
    public string ControllerUserName { get; set; } = "flowpilot-devicehost";
    public string? ExpectedSerialNumber { get; set; }
    public string? ExpectedModel { get; set; }

    /// <summary>
    /// Direct/test mode only: when no managed target is selected, controls whether DeviceHost sends the
    /// simulator-only sample selection command (0xFE/0x01) before each passive scan. When a target is selected
    /// by Server, <see cref="InstrumentConnectionTarget.IsSimulator"/> governs this behavior instead.
    /// </summary>
    public bool SendSimulatorScanSampleName { get; set; }

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(20);
    public TimeSpan IdleObservationInterval { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>
    /// Optional independent interval for periodic idle optical telemetry push.
    /// When null, idle telemetry refreshes on <see cref="IdleObservationInterval"/>.
    /// </summary>
    public TimeSpan? TelemetryObservationInterval { get; set; }
    public TimeSpan GracefulShutdownBudget { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan FastReconnectWindow { get; set; } = TimeSpan.FromSeconds(5);
    public IReadOnlyList<TimeSpan> FastReconnectBackoffs { get; set; } =
    [
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(1),
    ];
    public TimeSpan OfflineRetryInterval { get; set; } = TimeSpan.FromSeconds(10);
    public LocalStorageCapacityOptions Capacity { get; set; } = new();
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
}

public sealed record IdleStateObservation(
    bool Succeeded,
    PhoenixSystemState SystemState,
    uint ErrorCode,
    string? ErrorDetail);

public sealed record PhoenixInstrumentTelemetrySnapshot(
    double? WavelengthNm,
    int? SampleAdc,
    int? ReferenceAdc,
    double? SlitWidthNm,
    bool? UvLampOn,
    bool? VisibleLampOn,
    int? CellChangerPosition,
    string? CellChangerModel,
    string? MeasurementMode,
    DateTimeOffset ObservedAtUtc);

public sealed record ActivePermitBinding(
    string AccessSessionId,
    long AuthorityEpoch);

public sealed record FrozenScanPermit(
    string HostSessionId,
    string ConnectionSessionId,
    string AccessSessionId,
    long AuthorityEpoch);

public sealed record OpticalSetupOptions(
    int SlitPositionIndex,
    double SlitBandwidthNm,
    bool UvLampEnabled,
    bool VisibleLampEnabled,
    int? LampSwitchWavelengthNm,
    string MeasurementMode);

public sealed record OpticalVerificationEvidenceSnapshot(
    string Stage,
    string? BlockingReason,
    bool SlitApplied,
    int? VerifiedSlitPositionIndex,
    double? VerifiedSlitBandwidthNm,
    bool LampsApplied,
    bool? VerifiedUvLampEnabled,
    bool? VerifiedVisibleLampEnabled,
    bool LampSwitchApplied,
    int? VerifiedLampSwitchWavelengthNm,
    bool SpeedApplied,
    uint? VerifiedScanSpeedCode,
    bool ReadinessVerified,
    bool BaselineOrReferenceVerified,
    IReadOnlyList<string> UnverifiedFields,
    DateTimeOffset? ObservedAtUtc);

public sealed record PassiveScanDispatchCommand(
    string OperationId,
    string DeviceCommandId,
    string ActionType,
    string ActionVersion,
    string SemanticDigest,
    long? ExpectedHostGeneration,
    double StartWavelengthNm,
    double EndWavelengthNm,
    double IntervalNm,
    PhoenixScanSpeed ScanSpeed,
    string? ExpectedConnectionSessionId = null,
    FrozenScanPermit? FrozenPermit = null,
    OpticalSetupOptions? OpticalSetup = null,
    string? SampleLabel = null);

public sealed record AutoZeroDispatchCommand(
    string OperationId,
    string DeviceCommandId,
    string ActionType,
    string ActionVersion,
    string SemanticDigest,
    PhoenixAutoZeroMode Mode,
    string? ExpectedConnectionSessionId = null,
    FrozenScanPermit? FrozenPermit = null);

public sealed record AutoZeroDispatchOutcome(
    PreInvokeJournalOutcome JournalOutcome,
    CommandJournalRecord? Record,
    bool InstrumentBusy,
    bool InstrumentDisconnected,
    string? Detail,
    bool GateRejected = false,
    bool StalePermit = false);

public sealed record PassiveScanDispatchOutcome(
    PreInvokeJournalOutcome JournalOutcome,
    CommandJournalRecord? Record,
    bool InstrumentBusy,
    bool InstrumentDisconnected,
    string? Detail,
    Task? CompletionTask = null,
    bool InsufficientDiskSpace = false,
    bool GateRejected = false,
    bool StalePermit = false);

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

public sealed record RebuildInstrumentSessionOutcome(
    bool Accepted,
    bool Succeeded,
    string ConnectionSessionId,
    long ConnectionGeneration,
    InstrumentLinkState InstrumentLinkState,
    string? Detail);

/// <summary>
/// Manages the resident single Exclusive Controller TCP connection to Phoenix Mainboard,
/// enforcing strict startup order, pre-invoke journaling, serial channel sharing,
/// non-disruptive idle GetSysState observation, and prioritized Stop preemption with
/// controlled fault isolation on Stop timeout (ADR-0002 / ADR-0004).
/// </summary>
public sealed class PhoenixResidentSession : IAsyncDisposable
{
    private static readonly JsonSerializerOptions EvidenceJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RuntimeGateState? _runtimeGateState;
    private readonly PhoenixConnectionOptions _options;
    private readonly PhoenixTcpTransport _transport = new();
    private readonly SemaphoreSlim _serialChannel = new(1, 1);
    private readonly CancellationTokenSource _idleObservationCts = new();
    private readonly List<StartupStage> _completedStages = [];
    private readonly object _activeOpSync = new();
    private readonly Lock _permitInvokeSync = new();
    private readonly ILocalStorageSpaceMonitor _spaceMonitor;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _reconnectSync = new();

    private string? _activeOperationId;
    private Task? _activeScanTask;
    private Task? _idleObservationTask;
    private Task? _telemetryObservationTask;
    private long _lastScanTelemetryPushTicks;
    private CancellationTokenSource? _reconnectCts;
    private Task? _reconnectTask;
    private volatile bool _rebuildingSession;
    private ActivePermitBinding _activePermitBinding = new(string.Empty, 0);
    private volatile bool _stopRequested;
    private volatile bool _canAcceptNewOrdinaryWork;
    private volatile bool _hasCurrentTransportPermit = true;
    private volatile bool _shuttingDown;
    private volatile bool _pollingTimeoutHold;
    private volatile bool _idleTimeoutHold;
    private volatile bool _hardwareIdentityMismatch;
    private InstrumentConnectionTarget? _selectedTarget;
    private int _disconnectedLinkState = (int)InstrumentLinkState.ReconnectingFast;
    private PhoenixSystemState _lastObservedState = PhoenixSystemState.Idle;
    private uint _lastObservedErrorCode;
    private PhoenixInstrumentTelemetrySnapshot? _lastTelemetry;
    private List<int>? _cachedEntranceSlitTable;
    private PhoenixAccessoryType? _cachedAccessoryType;
    private List<int>? _cachedCellChangerPositions;
    private string? _lastMeasurementMode;

    private PhoenixResidentSession(
        DeviceHostStore store,
        ICommandJournal journal,
        ISpoolStore spool,
        ILocalStorageSpaceMonitor spaceMonitor,
        PhoenixConnectionOptions options,
        RuntimeGateState? runtimeGateState,
        TimeProvider timeProvider)
    {
        Store = store;
        Journal = journal;
        Spool = spool;
        _spaceMonitor = spaceMonitor;
        _options = options;
        _runtimeGateState = runtimeGateState;
        _timeProvider = timeProvider;
    }

    public DeviceHostStore Store { get; }
    public ICommandJournal Journal { get; }
    public ISpoolStore Spool { get; }
    public PhoenixHardwareIdentity? HardwareIdentity { get; private set; }
    internal string? SelectedInstrumentId => Volatile.Read(ref _selectedTarget)?.InstrumentId;
    public bool IsConnected => _transport.IsConnected;
    public bool RequiresLocalOperatorConfirmation => _runtimeGateState?.RequiresOperatorConfirmation ?? false;
    public InstrumentLinkState CurrentInstrumentLinkState
    {
        get
        {
            if (_options.AwaitSelectedInstrument && SelectedInstrumentId is null)
            {
                return InstrumentLinkState.NotSelected;
            }

            if (_hardwareIdentityMismatch)
            {
                return InstrumentLinkState.HardwareIdentityMismatch;
            }

            if (!IsConnected)
            {
                return (InstrumentLinkState)Volatile.Read(ref _disconnectedLinkState);
            }

            if (_pollingTimeoutHold || _idleTimeoutHold)
            {
                return InstrumentLinkState.PollingTimeoutHold;
            }

            return InstrumentLinkState.Connected;
        }
    }

    // Server acceptance gate input only; whether a new scan may run is decided solely by HostExecutionEligibility.
    private bool ServerGateOpen =>
        _canAcceptNewOrdinaryWork && _hasCurrentTransportPermit &&
        (_runtimeGateState?.CanAcceptNewWork ?? true);
    public IReadOnlyList<StartupStage> CompletedStartupStages => _completedStages;
    public PhoenixSystemState LastObservedSystemState => _lastObservedState;
    public uint LastObservedErrorCode => _lastObservedErrorCode;
    public PhoenixInstrumentTelemetrySnapshot? LastTelemetry => Volatile.Read(ref _lastTelemetry);

    public string? ActiveOperationId
    {
        get { lock (_activeOpSync) return _activeOperationId; }
    }

    public ActivePermitBinding CurrentPermitBinding => Volatile.Read(ref _activePermitBinding);

    public void UpdateActivePermitBinding(string? accessSessionId, long authorityEpoch)
    {
        lock (_permitInvokeSync)
        {
            Volatile.Write(
                ref _activePermitBinding,
                new ActivePermitBinding(accessSessionId ?? string.Empty, authorityEpoch > 0 ? authorityEpoch : 0));
        }
    }

    private void SetAcceptanceGate(bool allowed)
    {
        lock (_permitInvokeSync)
        {
            _canAcceptNewOrdinaryWork = allowed;
        }
    }

    internal void SetCurrentTransportPermit(bool allowed)
    {
        lock (_permitInvokeSync)
        {
            _hasCurrentTransportPermit = allowed;
        }

        NotifyStatusSnapshotChanged();
    }

    private bool TryValidateScanPermit(
        PassiveScanDispatchCommand command,
        bool requireOpenAcceptanceGate,
        out string staleDetail) =>
        TryValidateCommandPermit(
            command.ExpectedConnectionSessionId,
            command.FrozenPermit,
            requireOpenAcceptanceGate,
            out staleDetail);

    private bool TryValidateCommandPermit(
        string? expectedConnectionSessionId,
        FrozenScanPermit? frozenPermit,
        bool requireOpenAcceptanceGate,
        out string staleDetail)
    {
        lock (_permitInvokeSync)
        {
            return TryValidatePermitLocked(
                expectedConnectionSessionId,
                frozenPermit,
                requireOpenAcceptanceGate,
                out staleDetail);
        }
    }

    // Arbitrates revocation, disconnect, rebuild, and shutdown atomically against entering the physical wire write window (ADR-0002 / #27).
    private bool TryEnterPhysicalInvokeWindow(
        PassiveScanDispatchCommand command,
        out bool disconnected,
        out string rejectionDetail) =>
        TryEnterPhysicalInvokeWindow(
            command.ExpectedConnectionSessionId,
            command.FrozenPermit,
            out disconnected,
            out rejectionDetail);

    private bool TryEnterPhysicalInvokeWindow(
        string? expectedConnectionSessionId,
        FrozenScanPermit? frozenPermit,
        out bool disconnected,
        out string rejectionDetail)
    {
        lock (_permitInvokeSync)
        {
            if (!IsConnected)
            {
                disconnected = true;
                rejectionDetail = "Disconnected before send.";
                return false;
            }

            disconnected = false;
            if (_shuttingDown)
            {
                rejectionDetail = "DeviceHost entered shutdown before instrument invoke.";
                return false;
            }

            if (_rebuildingSession)
            {
                rejectionDetail = "Instrument session rebuild in progress before instrument invoke.";
                return false;
            }

            return TryValidatePermitLocked(
                expectedConnectionSessionId,
                frozenPermit,
                requireOpenAcceptanceGate: frozenPermit is not null,
                out rejectionDetail);
        }
    }

    private bool TryValidatePermitLocked(
        string? expectedConnectionSessionId,
        FrozenScanPermit? frozenPermit,
        bool requireOpenAcceptanceGate,
        out string staleDetail)
    {
        if (frozenPermit is { } permit)
        {
            if (!string.Equals(permit.HostSessionId, Store.HostSessionId, StringComparison.Ordinal))
            {
                staleDetail = $"Stale HostSessionId '{permit.HostSessionId}'; active session is '{Store.HostSessionId}'.";
                return false;
            }

            if (!string.Equals(permit.ConnectionSessionId, Store.ConnectionSessionId, StringComparison.Ordinal))
            {
                staleDetail = $"Stale ConnectionSessionId '{permit.ConnectionSessionId}'; active session is '{Store.ConnectionSessionId}'.";
                return false;
            }

            var binding = _activePermitBinding;
            if (string.IsNullOrWhiteSpace(binding.AccessSessionId) ||
                !string.Equals(permit.AccessSessionId, binding.AccessSessionId, StringComparison.Ordinal))
            {
                staleDetail = $"Stale AccessSessionId '{permit.AccessSessionId}'; active binding is '{binding.AccessSessionId}'.";
                return false;
            }

            if (binding.AuthorityEpoch <= 0 || permit.AuthorityEpoch != binding.AuthorityEpoch)
            {
                staleDetail = $"Stale AuthorityEpoch {permit.AuthorityEpoch}; active epoch is {binding.AuthorityEpoch}.";
                return false;
            }

            if (requireOpenAcceptanceGate && (!_canAcceptNewOrdinaryWork || !_hasCurrentTransportPermit))
            {
                staleDetail = "Server acceptance gate closed before instrument invoke.";
                return false;
            }

            staleDetail = string.Empty;
            return true;
        }

        if (expectedConnectionSessionId is not null &&
            !string.Equals(expectedConnectionSessionId, Store.ConnectionSessionId, StringComparison.Ordinal))
        {
            staleDetail = $"Stale ConnectionSessionId '{expectedConnectionSessionId}'; active session is '{Store.ConnectionSessionId}'.";
            return false;
        }

        staleDetail = string.Empty;
        return true;
    }

    public event Action<string, string, uint, string?>? HostEventEmitted;
    public event Action? StatusSnapshotChanged;
    public event Action? TelemetryChanged;

    private void NotifyStatusSnapshotChanged() => StatusSnapshotChanged?.Invoke();
    private void NotifyTelemetryChanged() => TelemetryChanged?.Invoke();

    private void ClearTelemetryCache(bool notify = true)
    {
        _cachedEntranceSlitTable = null;
        _cachedAccessoryType = null;
        _cachedCellChangerPositions = null;
        _lastMeasurementMode = null;
        var previous = Interlocked.Exchange(ref _lastTelemetry, null);
        if (notify && previous is not null)
        {
            NotifyTelemetryChanged();
        }
    }

    private bool CanObserveIdleTelemetry() =>
        !_shuttingDown &&
        !_rebuildingSession &&
        ActiveOperationId is null &&
        IsConnected &&
        !_idleTimeoutHold &&
        !_pollingTimeoutHold &&
        _lastObservedState == PhoenixSystemState.Idle;

    private void PublishOpticalSetupTelemetry(
        double? slitWidthNm,
        bool? uvLampOn,
        bool? visibleLampOn,
        int? sampleAdc,
        int? referenceAdc,
        string? measurementMode)
    {
        var prev = Volatile.Read(ref _lastTelemetry);
        var updated = new PhoenixInstrumentTelemetrySnapshot(
            WavelengthNm: prev?.WavelengthNm,
            SampleAdc: sampleAdc ?? prev?.SampleAdc,
            ReferenceAdc: referenceAdc ?? prev?.ReferenceAdc,
            SlitWidthNm: slitWidthNm ?? prev?.SlitWidthNm,
            UvLampOn: uvLampOn ?? prev?.UvLampOn,
            VisibleLampOn: visibleLampOn ?? prev?.VisibleLampOn,
            CellChangerPosition: prev?.CellChangerPosition,
            CellChangerModel: prev?.CellChangerModel,
            MeasurementMode: measurementMode ?? prev?.MeasurementMode ?? _lastMeasurementMode,
            ObservedAtUtc: _timeProvider.GetUtcNow());
        Volatile.Write(ref _lastTelemetry, updated);
        Volatile.Write(ref _lastScanTelemetryPushTicks, _timeProvider.GetTimestamp());
        NotifyTelemetryChanged();
    }

    private void PublishScanPointTelemetry(WavelengthPoint point, bool force)
    {
        var nowTicks = _timeProvider.GetTimestamp();
        if (!force)
        {
            var lastTicks = Volatile.Read(ref _lastScanTelemetryPushTicks);
            if (lastTicks > 0 && _timeProvider.GetElapsedTime(lastTicks, nowTicks) < TimeSpan.FromMilliseconds(200))
            {
                return;
            }
        }

        var prev = Volatile.Read(ref _lastTelemetry);
        var wl = float.IsFinite(point.WavelengthNm) ? Math.Round(point.WavelengthNm, 4) : (double?)null;
        var updated = new PhoenixInstrumentTelemetrySnapshot(
            WavelengthNm: wl,
            SampleAdc: point.SampleAdc,
            ReferenceAdc: point.ReferenceAdc,
            SlitWidthNm: prev?.SlitWidthNm,
            UvLampOn: prev?.UvLampOn,
            VisibleLampOn: prev?.VisibleLampOn,
            CellChangerPosition: prev?.CellChangerPosition,
            CellChangerModel: prev?.CellChangerModel,
            MeasurementMode: prev?.MeasurementMode ?? _lastMeasurementMode,
            ObservedAtUtc: _timeProvider.GetUtcNow());
        Volatile.Write(ref _lastTelemetry, updated);
        Volatile.Write(ref _lastScanTelemetryPushTicks, nowTicks);
        NotifyTelemetryChanged();
    }
    private static double? MapSlitBandwidthNm(int positionIndex) => positionIndex switch
    {
        0 => 0.5,
        1 => 1.0,
        2 => 2.0,
        3 => 4.0,
        _ => null,
    };

    public Task<HostExecutionEligibilityResult> EvaluateExecutionEligibilityAsync(
        CancellationToken cancellationToken = default)
        => EvaluateExecutionEligibilityAsync(expectedPointCount: 1, cancellationToken);

    public async Task<HostExecutionEligibilityResult> EvaluateExecutionEligibilityAsync(
        int expectedPointCount,
        CancellationToken cancellationToken = default)
    {
        var (eligibility, _) = await EvaluateStatusAndSpoolAsync(expectedPointCount, cancellationToken).ConfigureAwait(false);
        return eligibility;
    }

    internal async Task<(HostExecutionEligibilityResult Eligibility, uint PendingSpoolChunks)> EvaluateStatusAndSpoolAsync(
        int expectedPointCount = 1,
        CancellationToken cancellationToken = default)
    {
        var pendingSpoolChunks = await Spool.CountTotalUnackedSpoolChunksAsync(cancellationToken).ConfigureAwait(false);
        var capacityCheck = await LocalStorageCapacityEvaluator.EvaluatePreScanAsync(
            Spool,
            _spaceMonitor,
            _options.Capacity,
            Math.Max(1, expectedPointCount),
            cancellationToken).ConfigureAwait(false);

        var serverGateConfirmed = ServerGateOpen;
        var hasBlockingSpoolBacklog = pendingSpoolChunks > 0 &&
            (Journal.HasUnreconciledState || Journal.PendingSpoolOperationIds.Count > 0 || !serverGateConfirmed);
        var requiresRecoveryConfirmation = Journal.RequiresRecoveryConfirmationFlag || RequiresLocalOperatorConfirmation;
        var hasPendingCommands = await Journal.HasPendingInFlightCommandsAsync(cancellationToken).ConfigureAwait(false);

        var result = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: _shuttingDown,
            InstrumentConnected: IsConnected,
            LinkState: CurrentInstrumentLinkState,
            InstrumentState: _lastObservedState,
            ActiveOperationId: ActiveOperationId,
            HasUnsettledJournalCommands: hasPendingCommands,
            PendingSpoolChunks: pendingSpoolChunks,
            HasBlockingSpoolBacklog: hasBlockingSpoolBacklog,
            UnconfirmedUnknownOperationIds: Journal.RecoveredUnknownOperationIds,
            RequiresRecoveryConfirmation: requiresRecoveryConfirmation,
            ServerGateConfirmed: serverGateConfirmed,
            StorageCapacity: capacityCheck));

        return (result, pendingSpoolChunks);
    }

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
        Func<ICommandJournal, ICommandJournal>? journalDecorator = null,
        Func<ISpoolStore, ISpoolStore>? spoolDecorator = null,
        ILocalStorageSpaceMonitor? spaceMonitor = null,
        RuntimeGateState? runtimeGateState = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(heldLock);
        ArgumentException.ThrowIfNullOrWhiteSpace(sqliteDatabasePath);
        ArgumentNullException.ThrowIfNull(options);
        if (options.IdleObservationInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Idle observation interval must be positive.");
        }

        if (options.Capacity.InFlightSpaceCheckInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "In-flight space check interval cannot be negative.");
        }

        if (options.FastReconnectWindow < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Fast reconnect window cannot be negative.");
        }

        if (options.OfflineRetryInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Offline retry interval must be positive.");
        }

        // Stage 1: Verify single-instance lock matches expected DeviceHost lock identity.
        var expectedLockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(sqliteDatabasePath);
        if (!string.Equals(heldLock.LockName, expectedLockName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Cannot start PhoenixResidentSession: held lock '{heldLock.LockName}' does not match expected DeviceHost lock '{expectedLockName}'.");
        }

        // Stage 2: Verify local directory permissions before touching SQLite.
        LocalDirectoryPermissionGuard.EnsureSecureDirectory(sqliteDatabasePath);

        // Stage 3: Open exclusive SQLite & recover Journal/Spool.
        var store = await DeviceHostStore.OpenAndRecoverAsync(
            sqliteDatabasePath,
            cancellationToken).ConfigureAwait(false);

        // Seam B: production defaults to NoOp pass-through decorators.
        ICommandJournal journal = journalDecorator is not null
            ? journalDecorator(store)
            : new NoOpCommandJournalDecorator(store);
        ISpoolStore spool = spoolDecorator is not null
            ? spoolDecorator(store)
            : new NoOpSpoolStoreDecorator(store);
        var monitor = spaceMonitor ?? DriveInfoLocalStorageSpaceMonitor.Instance;
        var resolvedTimeProvider = timeProvider ?? options.TimeProvider ?? TimeProvider.System;

        var session = new PhoenixResidentSession(
            store, journal, spool, monitor, options, runtimeGateState, resolvedTimeProvider);
        session._completedStages.Add(StartupStage.LockVerified);
        session._completedStages.Add(StartupStage.DirectoryPermissionsVerified);
        session._completedStages.Add(StartupStage.SqliteOpenedAndRecovered);

        try
        {
            // Open Server-gate acceptance mirror ONLY if no unreconciled state remains.
            session._canAcceptNewOrdinaryWork = !store.HasUnreconciledState;

            if (options.AwaitSelectedInstrument)
            {
                session.SetAcceptanceGate(false);
                session._idleObservationTask = session.RunIdleObservationLoopAsync(session._idleObservationCts.Token);
                if (options.TelemetryObservationInterval is { } awaitInterval && awaitInterval > TimeSpan.Zero)
                {
                    session._telemetryObservationTask = session.RunTelemetryObservationLoopAsync(awaitInterval, session._idleObservationCts.Token);
                }
                return session;
            }

            // Stage 4-6: Attempt initial TCP connect, Exclusive Controller login, GetSysInfo identity & Idle check.
            // Hold _serialChannel during initial handshake and start idle observation only after initial attempt settles
            // so GetSysState polling cannot race with login / GetSysInfo on PhoenixTcpTransport (ADR-0005).
            var shouldStartReconnect = false;
            await session._serialChannel.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                try
                {
                    await session.ConnectLoginAndVerifyAsync(cancellationToken).ConfigureAwait(false);
                    session.RecordConnectedStartupStages();
                }
                catch (HardwareIdentityMismatchException)
                {
                    // Hard-block with HARDWARE_IDENTITY_MISMATCH and do NOT start auto-retry;
                    // return session so DeviceHost can report the mismatch to Server / local CLI.
                    session._transport.Close();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    session._transport.Close();
                    shouldStartReconnect = true;
                }
            }
            finally
            {
                session._serialChannel.Release();
            }

            if (shouldStartReconnect)
            {
                session.StartInProcessReconnectLoop();
            }

            session._idleObservationTask = session.RunIdleObservationLoopAsync(session._idleObservationCts.Token);
            if (options.TelemetryObservationInterval is { } telemetryInterval && telemetryInterval > TimeSpan.Zero)
            {
                session._telemetryObservationTask = session.RunTelemetryObservationLoopAsync(telemetryInterval, session._idleObservationCts.Token);
            }
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task RunIdleObservationLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_options.IdleObservationInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!_shuttingDown && ActiveOperationId is null && IsConnected)
                {
                    var observation = await ObserveIdleSystemStateAsync(cancellationToken).ConfigureAwait(false);
                    if (_options.TelemetryObservationInterval is null &&
                        observation.Succeeded &&
                        observation.SystemState == PhoenixSystemState.Idle &&
                        CanObserveIdleTelemetry())
                    {
                        await ObserveIdleTelemetryAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal session shutdown cancels any pending observation before closing the transport.
        }
    }

    private async Task RunTelemetryObservationLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (CanObserveIdleTelemetry())
                {
                    await ObserveIdleTelemetryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal session shutdown cancels periodic telemetry polling.
        }
    }

    public void SetCanAcceptNewOrdinaryWork(bool allowed)
    {
        SetAcceptanceGate(allowed);
        NotifyStatusSnapshotChanged();
    }

    public Task ApplyServerGateUpdateAsync(
        bool allowed,
        string? reason = null,
        CancellationToken cancellationToken = default)
        => ApplyServerGateUpdateAsync(allowed, reason, confirmedOperationIds: null, confirmationId: null, confirmedAtUtc: null, cancellationToken);

    public async Task ApplyServerGateUpdateAsync(
        bool allowed,
        string? reason,
        IReadOnlyList<string>? confirmedOperationIds,
        string? confirmationId = null,
        DateTimeOffset? confirmedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (confirmedOperationIds is { Count: > 0 })
        {
            await Journal.RecordConfirmedRecoveryOperationsAsync(
                confirmedOperationIds,
                string.IsNullOrWhiteSpace(confirmationId) ? "server-confirmation" : confirmationId,
                confirmedAtUtc ?? _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
        }

        if (!allowed || (string.IsNullOrWhiteSpace(confirmationId) &&
            (Journal.RequiresRecoveryConfirmationFlag || RequiresLocalOperatorConfirmation)))
        {
            SetAcceptanceGate(false);
            NotifyStatusSnapshotChanged();
            return;
        }

        await Journal.ClearRecoveryConfirmationAsync(cancellationToken).ConfigureAwait(false);
        if (Journal.HasUnreconciledState)
        {
            SetAcceptanceGate(false);
            NotifyStatusSnapshotChanged();
            return;
        }

        if (_runtimeGateState is { RequiresOperatorConfirmation: true })
        {
            _runtimeGateState.ApplyOperatorConfirmation(
                "ServerAuthority",
                string.IsNullOrWhiteSpace(reason) ? "Server confirmed recovery and reopened gate." : reason);
        }

        SetAcceptanceGate(true);
        NotifyStatusSnapshotChanged();
    }

    public async Task ApplyServerConfirmationBackfillAsync(
        IReadOnlyList<string> confirmedOperationIds,
        string? confirmationId = null,
        DateTimeOffset? confirmedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmedOperationIds);
        if (confirmedOperationIds.Count == 0)
        {
            return;
        }

        await Journal.RecordConfirmedRecoveryOperationsAsync(
            confirmedOperationIds,
            string.IsNullOrWhiteSpace(confirmationId) ? "server-backfill" : confirmationId,
            confirmedAtUtc ?? _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        NotifyStatusSnapshotChanged();
    }

    public void NotifyLocalCliStopExecuted(string targetOperationId, uint observedPoints, string detail)
    {
        SetAcceptanceGate(false);
        HostEventEmitted?.Invoke("LocalCliStopExecuted", targetOperationId, observedPoints, detail);
        NotifyStatusSnapshotChanged();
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

        var confirmedDisconnect = false;
        IdleStateObservation? result = null;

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

            if (exchange.Disconnected || !IsConnected)
            {
                confirmedDisconnect = true;
                result = new IdleStateObservation(
                    false,
                    _lastObservedState,
                    _lastObservedErrorCode,
                    exchange.ErrorDetail ?? "Instrument TCP disconnected during GetSysState observation.");
            }
            else if (!exchange.Succeeded || exchange.FinalResponse is null || exchange.FinalResponse.Data.Length < 5)
            {
                // Deliberately do NOT close or reconnect on an observation timeout/error when TCP remains open!
                if (exchange.TimedOut && IsConnected)
                {
                    _idleTimeoutHold = true;
                }

                NotifyStatusSnapshotChanged();
                result = new IdleStateObservation(
                    false,
                    _lastObservedState,
                    _lastObservedErrorCode,
                    exchange.ErrorDetail ?? "GetSysState observation failed.");
            }
            else
            {
                var state = (PhoenixSystemState)exchange.FinalResponse.Data[0];
                var errorCode = BinaryPrimitives.ReadUInt32LittleEndian(exchange.FinalResponse.Data.AsSpan(1, 4));
                var changed = _idleTimeoutHold || _lastObservedState != state || _lastObservedErrorCode != errorCode;
                _idleTimeoutHold = false;
                _lastObservedState = state;
                _lastObservedErrorCode = errorCode;
                if (changed)
                {
                    NotifyStatusSnapshotChanged();
                }

                result = new IdleStateObservation(true, state, errorCode, null);
            }
        }
        finally
        {
            _serialChannel.Release();
        }

        if (confirmedDisconnect)
        {
            await HandleDetectedDisconnectAsync(wasIdleObservation: true, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Reads idle optical telemetry (wavelength, ADC pair, slit width, lamp states, linear cell changer position)
    /// over the shared serial channel. Non-disconnect errors leave individual fields null and never trigger
    /// blind reconnects or PollingTimeoutHold.
    /// </summary>
    public async Task<PhoenixInstrumentTelemetrySnapshot?> ObserveIdleTelemetryAsync(
        CancellationToken cancellationToken = default)
    {
        if (!CanObserveIdleTelemetry())
        {
            return LastTelemetry;
        }

        var confirmedDisconnect = false;
        PhoenixInstrumentTelemetrySnapshot? updated = null;

        await _serialChannel.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!CanObserveIdleTelemetry())
            {
                return LastTelemetry;
            }

            double? wavelengthNm = null;
            var wlExchange = await _transport.SendSingleResponseAsync(
                PhoenixCommandIds.GetGratingWavelength,
                [(byte)PhoenixGratingMotorType.Grating],
                _options.CommandTimeout,
                cancellationToken).ConfigureAwait(false);
            if (wlExchange.Disconnected || !IsConnected)
            {
                confirmedDisconnect = true;
            }
            else if (wlExchange.Succeeded && wlExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 4 })
            {
                var wl = BinaryPrimitives.ReadSingleLittleEndian(wlExchange.FinalResponse.Data);
                if (float.IsFinite(wl))
                {
                    wavelengthNm = Math.Round(wl, 4);
                }
            }

            int? sampleAdc = null;
            int? referenceAdc = null;
            if (!confirmedDisconnect)
            {
                var pointExchange = await _transport.SendSingleResponseAsync(
                    PhoenixCommandIds.ReadPoint,
                    arguments: null,
                    _options.CommandTimeout,
                    cancellationToken).ConfigureAwait(false);
                if (pointExchange.Disconnected || !IsConnected)
                {
                    confirmedDisconnect = true;
                }
                else if (pointExchange.Succeeded && pointExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 8 })
                {
                    (sampleAdc, referenceAdc) = PhoenixPayloadCodec.DecodePointPair(pointExchange.FinalResponse.Data);
                }
            }

            double? slitWidthNm = null;
            if (!confirmedDisconnect)
            {
                if (_cachedEntranceSlitTable is null)
                {
                    var tableExchange = await _transport.SendSingleResponseAsync(
                        PhoenixCommandIds.ReadPositionIndex,
                        [(byte)PhoenixMotorType.EntranceSlit],
                        _options.CommandTimeout,
                        cancellationToken).ConfigureAwait(false);
                    if (tableExchange.Disconnected || !IsConnected)
                    {
                        confirmedDisconnect = true;
                    }
                    else if (tableExchange.Succeeded && tableExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 4 })
                    {
                        _cachedEntranceSlitTable = PhoenixPayloadCodec.DecodeInt32List(tableExchange.FinalResponse.Data);
                    }
                }

                if (!confirmedDisconnect && _cachedEntranceSlitTable is { Count: > 0 } slitTable)
                {
                    var stepExchange = await _transport.SendSingleResponseAsync(
                        PhoenixCommandIds.GetMotorCurrentSteps,
                        [(byte)PhoenixMotorType.EntranceSlit],
                        _options.CommandTimeout,
                        cancellationToken).ConfigureAwait(false);
                    if (stepExchange.Disconnected || !IsConnected)
                    {
                        confirmedDisconnect = true;
                    }
                    else if (stepExchange.Succeeded && stepExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 4 })
                    {
                        var step = BinaryPrimitives.ReadInt32LittleEndian(stepExchange.FinalResponse.Data);
                        var idx = slitTable.IndexOf(step);
                        if (idx >= 0)
                        {
                            slitWidthNm = MapSlitBandwidthNm(idx);
                        }
                    }
                }
            }

            bool? uvLampOn = null;
            bool? visibleLampOn = null;
            if (!confirmedDisconnect)
            {
                var lampExchange = await _transport.SendSingleResponseAsync(
                    PhoenixCommandIds.GetLampState,
                    arguments: null,
                    _options.CommandTimeout,
                    cancellationToken).ConfigureAwait(false);
                if (lampExchange.Disconnected || !IsConnected)
                {
                    confirmedDisconnect = true;
                }
                else if (lampExchange.Succeeded && lampExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 1 })
                {
                    var mask = lampExchange.FinalResponse.Data[0];
                    uvLampOn = (mask & 0x01) != 0;
                    visibleLampOn = (mask & 0x02) != 0;
                }
            }

            int? cellChangerPosition = null;
            string? cellChangerModel = null;
            if (!confirmedDisconnect)
            {
                if (_cachedAccessoryType is null)
                {
                    var accExchange = await _transport.SendSingleResponseAsync(
                        PhoenixCommandIds.GetAccessoryType,
                        arguments: null,
                        _options.CommandTimeout,
                        cancellationToken).ConfigureAwait(false);
                    if (accExchange.Disconnected || !IsConnected)
                    {
                        confirmedDisconnect = true;
                    }
                    else if (accExchange.Succeeded && accExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 2 })
                    {
                        _cachedAccessoryType = (PhoenixAccessoryType)BinaryPrimitives.ReadInt16LittleEndian(accExchange.FinalResponse.Data);
                    }
                }

                if (!confirmedDisconnect && _cachedAccessoryType is PhoenixAccessoryType.CellChanger6Plus1 or PhoenixAccessoryType.CellChanger8Plus1)
                {
                    cellChangerModel = _cachedAccessoryType == PhoenixAccessoryType.CellChanger8Plus1 ? "8+1" : "6+1";
                    if (_cachedCellChangerPositions is null)
                    {
                        var posExchange = await _transport.SendSingleResponseAsync(
                            PhoenixCommandIds.LinearAccessoryGetPositions,
                            arguments: null,
                            _options.CommandTimeout,
                            cancellationToken).ConfigureAwait(false);
                        if (posExchange.Disconnected || !IsConnected)
                        {
                            confirmedDisconnect = true;
                        }
                        else if (posExchange.Succeeded && posExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 4 })
                        {
                            _cachedCellChangerPositions = PhoenixPayloadCodec.DecodeInt32List(posExchange.FinalResponse.Data);
                        }
                    }

                    if (!confirmedDisconnect && _cachedCellChangerPositions is { Count: > 0 } positions)
                    {
                        var stepExchange = await _transport.SendSingleResponseAsync(
                            PhoenixCommandIds.LinearAccessoryGetCurrentStep,
                            arguments: null,
                            _options.CommandTimeout,
                            cancellationToken).ConfigureAwait(false);
                        if (stepExchange.Disconnected || !IsConnected)
                        {
                            confirmedDisconnect = true;
                        }
                        else if (stepExchange.Succeeded && stepExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 4 })
                        {
                            var currentStep = BinaryPrimitives.ReadInt32LittleEndian(stepExchange.FinalResponse.Data);
                            var idx = positions.IndexOf(currentStep);
                            if (idx >= 0)
                            {
                                cellChangerPosition = idx + 1;
                            }
                        }
                    }
                }
            }

            if (!confirmedDisconnect)
            {
                updated = new PhoenixInstrumentTelemetrySnapshot(
                    WavelengthNm: wavelengthNm,
                    SampleAdc: sampleAdc,
                    ReferenceAdc: referenceAdc,
                    SlitWidthNm: slitWidthNm,
                    UvLampOn: uvLampOn,
                    VisibleLampOn: visibleLampOn,
                    CellChangerPosition: cellChangerPosition,
                    CellChangerModel: cellChangerModel,
                    MeasurementMode: _lastMeasurementMode,
                    ObservedAtUtc: _timeProvider.GetUtcNow());
                Interlocked.Exchange(ref _lastTelemetry, updated);
            }
        }
        finally
        {
            _serialChannel.Release();
        }

        if (confirmedDisconnect)
        {
            ClearTelemetryCache(notify: true);
            await HandleDetectedDisconnectAsync(wasIdleObservation: true, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (updated is not null)
        {
            NotifyTelemetryChanged();
        }

        return updated;
    }

    public async Task<PassiveScanDispatchOutcome> DispatchPassiveScanAsync(
        PassiveScanDispatchCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (_shuttingDown)
        {
            return new PassiveScanDispatchOutcome(
                PreInvokeJournalOutcome.JournalWriteFailed,
                null,
                InstrumentBusy: false,
                InstrumentDisconnected: false,
                Detail: "DeviceHost is shutting down and no longer accepts new work.");
        }

        if (!IsConnected)
        {
            return new PassiveScanDispatchOutcome(
                PreInvokeJournalOutcome.JournalWriteFailed,
                null,
                InstrumentBusy: false,
                InstrumentDisconnected: true,
                Detail: "Instrument is disconnected.");
        }

        // Gate/capacity/eligibility checks apply to every new DeviceCommandId; ONLY an exact DeviceCommandId
        // idempotent replay bypasses new-work acceptance gates (reusing an old OperationId must never bypass).
        var existingCmd = await Journal.GetCommandAsync(command.DeviceCommandId, cancellationToken).ConfigureAwait(false);
        if (existingCmd is null)
        {
            lock (_activeOpSync)
            {
                if (_rebuildingSession)
                {
                    return new PassiveScanDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: false,
                        InstrumentDisconnected: false,
                        Detail: "Instrument session rebuild is in progress.",
                        GateRejected: true);
                }
            }
            if (!TryValidateScanPermit(command, requireOpenAcceptanceGate: false, out var preEvalStaleDetail))
            {
                return new PassiveScanDispatchOutcome(
                    PreInvokeJournalOutcome.JournalWriteFailed,
                    null,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: preEvalStaleDetail,
                    StalePermit: true);
            }

            var expectedPoints = EstimateExpectedPointCount(command.StartWavelengthNm, command.EndWavelengthNm, command.IntervalNm);
            var (eligibility, _) = await EvaluateStatusAndSpoolAsync(expectedPoints, cancellationToken).ConfigureAwait(false);
            if (!eligibility.CanExecuteNewScan)
            {
                var hasShutdown = eligibility.BlockingReasons.Any(r => r.Code == HostBlockingReasonCode.ShuttingDown);
                if (hasShutdown)
                {
                    return new PassiveScanDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: false,
                        InstrumentDisconnected: false,
                        Detail: eligibility.BlockingReasons[0].Summary);
                }

                var hasDisconnected = eligibility.BlockingReasons.Any(r => r.Code is
                    HostBlockingReasonCode.InstrumentOffline or
                    HostBlockingReasonCode.InstrumentReconnecting or
                    HostBlockingReasonCode.HardwareIdentityMismatch);
                if (hasDisconnected)
                {
                    return new PassiveScanDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: false,
                        InstrumentDisconnected: true,
                        Detail: string.Join(" ", eligibility.BlockingReasons.Select(r => r.Summary)));
                }

                var hasActiveOp = eligibility.BlockingReasons.Any(r => r.Code == HostBlockingReasonCode.ActiveOperationInProgress);
                if (hasActiveOp)
                {
                    return new PassiveScanDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: true,
                        InstrumentDisconnected: false,
                        Detail: string.Join(" ", eligibility.BlockingReasons.Select(r => r.Summary)));
                }

                var hasGateBlock = eligibility.BlockingReasons.Any(r => r.Code is
                    HostBlockingReasonCode.RecoveryConfirmationRequired or
                    HostBlockingReasonCode.UnconfirmedUnknownOperation or
                    HostBlockingReasonCode.ConfirmationSyncPending or
                    HostBlockingReasonCode.InstrumentPollingTimeoutHold or
                    HostBlockingReasonCode.InstrumentNotIdle or
                    HostBlockingReasonCode.PendingSpoolBacklog);

                var hasLowSpace = eligibility.BlockingReasons.Any(r => r.Code == HostBlockingReasonCode.InsufficientStorageSpace);
                if (hasLowSpace && !hasGateBlock)
                {
                    var spaceReason = eligibility.BlockingReasons.First(r => r.Code == HostBlockingReasonCode.InsufficientStorageSpace);
                    return new PassiveScanDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: false,
                        InstrumentDisconnected: false,
                        Detail: spaceReason.Summary,
                        InsufficientDiskSpace: true);
                }

                return new PassiveScanDispatchOutcome(
                    PreInvokeJournalOutcome.JournalWriteFailed,
                    null,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: string.Join(" ", eligibility.BlockingReasons.Select(r => r.Summary)),
                    GateRejected: true);
            }
        }

        // Pre-invoke Command Journal MUST succeed BEFORE touching instrument socket!
        var journalResult = await Journal.TryJournalPreInvokeAsync(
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

        string? preLaunchRejectionDetail = null;
        PassiveScanDispatchOutcome? preLaunchRejectedOutcome = null;

        lock (_activeOpSync)
        {
            if (_shuttingDown)
            {
                preLaunchRejectionDetail = "DeviceHost entered shutdown before invoking instrument.";
                preLaunchRejectedOutcome = new PassiveScanDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: "DeviceHost is shutting down.");
            }
            else if (_rebuildingSession)
            {
                preLaunchRejectionDetail = "Instrument session rebuild is in progress before instrument invoke.";
                preLaunchRejectedOutcome = new PassiveScanDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: "Instrument session rebuild is in progress.",
                    GateRejected: true);
            }
            else if (!IsConnected)
            {
                preLaunchRejectionDetail = "Instrument disconnected before instrument invoke.";
                preLaunchRejectedOutcome = new PassiveScanDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: false,
                    InstrumentDisconnected: true,
                    Detail: "Instrument is disconnected.");
            }
            else if (!TryValidateScanPermit(command, requireOpenAcceptanceGate: command.FrozenPermit is not null, out var lockStaleDetail))
            {
                preLaunchRejectionDetail = lockStaleDetail;
                preLaunchRejectedOutcome = new PassiveScanDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: lockStaleDetail,
                    StalePermit: true);
            }
            else if (_activeOperationId is not null)
            {
                // Another scan is currently running on this exclusive controller.
                // Transition this journaled command to NotExecuted because we never wrote to socket.
                preLaunchRejectionDetail = "Instrument busy with another active operation.";
                preLaunchRejectedOutcome = new PassiveScanDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: true,
                    InstrumentDisconnected: false,
                    Detail: $"Instrument busy with active operation '{_activeOperationId}'.");
            }
            else
            {
                _activeOperationId = command.OperationId;
                _stopRequested = false;
            }
        }

        if (preLaunchRejectedOutcome is not null)
        {
            await Journal.TransitionOperationStateAsync(
                command.OperationId,
                JournalExecutionState.NotExecuted,
                detail: preLaunchRejectionDetail,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);

            var updatedRecord = await Journal.GetOperationAsync(command.OperationId, CancellationToken.None).ConfigureAwait(false);
            return preLaunchRejectedOutcome with { Record = updatedRecord ?? preLaunchRejectedOutcome.Record };
        }

        NotifyStatusSnapshotChanged();

        // Launch scan execution asynchronously so the control stream stays responsive for Stop/Query!
        var completionTask = Task.Run(() => RunPassiveScanLoopAsync(command), CancellationToken.None);
        lock (_activeOpSync)
        {
            if (string.Equals(_activeOperationId, command.OperationId, StringComparison.Ordinal))
            {
                _activeScanTask = completionTask;
            }
        }

        return new PassiveScanDispatchOutcome(
            PreInvokeJournalOutcome.Journaled,
            journalResult.Record,
            InstrumentBusy: false,
            InstrumentDisconnected: false,
            Detail: "Accepted",
            CompletionTask: completionTask);
    }

    public async Task<AutoZeroDispatchOutcome> DispatchAutoZeroAsync(
        AutoZeroDispatchCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Mode is not (PhoenixAutoZeroMode.Sample or PhoenixAutoZeroMode.Percent100 or PhoenixAutoZeroMode.Percent0))
        {
            return new AutoZeroDispatchOutcome(
                PreInvokeJournalOutcome.JournalWriteFailed,
                null,
                InstrumentBusy: false,
                InstrumentDisconnected: false,
                Detail: $"Unsupported AutoZero mode '{command.Mode}'.",
                GateRejected: true);
        }

        if (_shuttingDown)
        {
            return new AutoZeroDispatchOutcome(
                PreInvokeJournalOutcome.JournalWriteFailed,
                null,
                InstrumentBusy: false,
                InstrumentDisconnected: false,
                Detail: "DeviceHost is shutting down and no longer accepts new work.");
        }

        if (!IsConnected)
        {
            return new AutoZeroDispatchOutcome(
                PreInvokeJournalOutcome.JournalWriteFailed,
                null,
                InstrumentBusy: false,
                InstrumentDisconnected: true,
                Detail: "Instrument is disconnected.");
        }

        var existingCmd = await Journal.GetCommandAsync(command.DeviceCommandId, cancellationToken).ConfigureAwait(false);
        if (existingCmd is null)
        {
            lock (_activeOpSync)
            {
                if (_rebuildingSession)
                {
                    return new AutoZeroDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: false,
                        InstrumentDisconnected: false,
                        Detail: "Instrument session rebuild is in progress.",
                        GateRejected: true);
                }
            }

            if (!TryValidateCommandPermit(
                command.ExpectedConnectionSessionId,
                command.FrozenPermit,
                requireOpenAcceptanceGate: false,
                out var preEvalStaleDetail))
            {
                return new AutoZeroDispatchOutcome(
                    PreInvokeJournalOutcome.JournalWriteFailed,
                    null,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: preEvalStaleDetail,
                    StalePermit: true);
            }

            var (eligibility, _) = await EvaluateStatusAndSpoolAsync(expectedPointCount: 1, cancellationToken).ConfigureAwait(false);
            if (!eligibility.CanExecuteNewScan)
            {
                var hasShutdown = eligibility.BlockingReasons.Any(r => r.Code == HostBlockingReasonCode.ShuttingDown);
                if (hasShutdown)
                {
                    return new AutoZeroDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: false,
                        InstrumentDisconnected: false,
                        Detail: eligibility.BlockingReasons[0].Summary);
                }

                var hasDisconnected = eligibility.BlockingReasons.Any(r => r.Code is
                    HostBlockingReasonCode.InstrumentOffline or
                    HostBlockingReasonCode.InstrumentReconnecting or
                    HostBlockingReasonCode.HardwareIdentityMismatch);
                if (hasDisconnected)
                {
                    return new AutoZeroDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: false,
                        InstrumentDisconnected: true,
                        Detail: string.Join(" ", eligibility.BlockingReasons.Select(r => r.Summary)));
                }

                var hasActiveOp = eligibility.BlockingReasons.Any(r => r.Code == HostBlockingReasonCode.ActiveOperationInProgress);
                if (hasActiveOp)
                {
                    return new AutoZeroDispatchOutcome(
                        PreInvokeJournalOutcome.JournalWriteFailed,
                        null,
                        InstrumentBusy: true,
                        InstrumentDisconnected: false,
                        Detail: string.Join(" ", eligibility.BlockingReasons.Select(r => r.Summary)));
                }

                return new AutoZeroDispatchOutcome(
                    PreInvokeJournalOutcome.JournalWriteFailed,
                    null,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: string.Join(" ", eligibility.BlockingReasons.Select(r => r.Summary)),
                    GateRejected: true);
            }
        }

        // Pre-invoke Command Journal MUST succeed BEFORE touching instrument socket (never auto-retry uncertain commands).
        var journalResult = await Journal.TryJournalPreInvokeAsync(
            command.OperationId,
            command.DeviceCommandId,
            command.ActionType,
            command.ActionVersion,
            command.SemanticDigest,
            expectedHostGeneration: null,
            cancellationToken).ConfigureAwait(false);

        if (journalResult.Outcome != PreInvokeJournalOutcome.Journaled)
        {
            return new AutoZeroDispatchOutcome(
                journalResult.Outcome,
                journalResult.Record,
                InstrumentBusy: false,
                InstrumentDisconnected: false,
                Detail: journalResult.ErrorDetail);
        }

        string? preLaunchRejectionDetail = null;
        AutoZeroDispatchOutcome? preLaunchRejectedOutcome = null;

        lock (_activeOpSync)
        {
            if (_shuttingDown)
            {
                preLaunchRejectionDetail = "DeviceHost entered shutdown before invoking AutoZero.";
                preLaunchRejectedOutcome = new AutoZeroDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: "DeviceHost is shutting down.");
            }
            else if (_rebuildingSession)
            {
                preLaunchRejectionDetail = "Instrument session rebuild is in progress before AutoZero invoke.";
                preLaunchRejectedOutcome = new AutoZeroDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: "Instrument session rebuild is in progress.",
                    GateRejected: true);
            }
            else if (!IsConnected)
            {
                preLaunchRejectionDetail = "Instrument disconnected before AutoZero invoke.";
                preLaunchRejectedOutcome = new AutoZeroDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: false,
                    InstrumentDisconnected: true,
                    Detail: "Instrument is disconnected.");
            }
            else if (!TryValidateCommandPermit(
                command.ExpectedConnectionSessionId,
                command.FrozenPermit,
                requireOpenAcceptanceGate: command.FrozenPermit is not null,
                out var lockStaleDetail))
            {
                preLaunchRejectionDetail = lockStaleDetail;
                preLaunchRejectedOutcome = new AutoZeroDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: false,
                    InstrumentDisconnected: false,
                    Detail: lockStaleDetail,
                    StalePermit: true);
            }
            else if (_activeOperationId is not null)
            {
                preLaunchRejectionDetail = $"Instrument busy with active operation '{_activeOperationId}'.";
                preLaunchRejectedOutcome = new AutoZeroDispatchOutcome(
                    PreInvokeJournalOutcome.Journaled,
                    journalResult.Record,
                    InstrumentBusy: true,
                    InstrumentDisconnected: false,
                    Detail: preLaunchRejectionDetail);
            }
            else
            {
                _activeOperationId = command.OperationId;
                _stopRequested = false;
            }
        }

        if (preLaunchRejectedOutcome is not null)
        {
            await Journal.TransitionOperationStateAsync(
                command.OperationId,
                JournalExecutionState.NotExecuted,
                detail: preLaunchRejectionDetail,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);

            var rejectedRecord = await Journal.GetOperationAsync(command.OperationId, CancellationToken.None).ConfigureAwait(false);
            return preLaunchRejectedOutcome with { Record = rejectedRecord ?? preLaunchRejectedOutcome.Record };
        }

        NotifyStatusSnapshotChanged();

        var shouldStartReconnect = false;
        var instrumentDisconnected = false;
        var gateRejected = false;
        var stalePermit = false;
        string? detail = null;

        await _serialChannel.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!TryEnterPhysicalInvokeWindow(
                command.ExpectedConnectionSessionId,
                command.FrozenPermit,
                out var preInvokeDisconnected,
                out var preInvokeDetail))
            {
                instrumentDisconnected = preInvokeDisconnected;
                stalePermit = !preInvokeDisconnected && !_shuttingDown && !_rebuildingSession;
                gateRejected = !preInvokeDisconnected && !stalePermit;
                detail = preInvokeDetail;
                await Journal.TransitionOperationStateAsync(
                    command.OperationId,
                    JournalExecutionState.NotExecuted,
                    detail: preInvokeDetail,
                    cancellationToken: CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await Journal.TransitionOperationStateAsync(
                    command.OperationId,
                    JournalExecutionState.InFlight,
                    detail: $"Sending SetAutoZeroMode({command.Mode}).",
                    cancellationToken: CancellationToken.None).ConfigureAwait(false);

                byte[] payload = [(byte)command.Mode];
                var exchange = await _transport.SendSingleResponseAsync(
                    PhoenixCommandIds.SetAutoZeroMode,
                    payload,
                    _options.CommandTimeout,
                    CancellationToken.None).ConfigureAwait(false);

                if (exchange.Succeeded && exchange.FinalResponse?.ResponseType == PhoenixResponseType.Success)
                {
                    detail = $"AutoZero mode '{command.Mode}' applied.";
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Completed,
                        observedPoints: 0,
                        evidenceGap: false,
                        detail: detail,
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }
                else if (exchange.IsExplicitRejection)
                {
                    var responseCode = exchange.FinalResponse?.ResponseType.ToString() ?? "NACK";
                    detail = $"SetAutoZeroMode rejected: {exchange.ErrorDetail ?? responseCode}";
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Failed,
                        observedPoints: 0,
                        evidenceGap: false,
                        detail: detail,
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    if (exchange.TimedOut && IsConnected)
                    {
                        _pollingTimeoutHold = true;
                        _canAcceptNewOrdinaryWork = false;
                    }

                    if (exchange.Disconnected || !IsConnected)
                    {
                        _canAcceptNewOrdinaryWork = false;
                        instrumentDisconnected = true;
                        shouldStartReconnect = true;
                        HostEventEmitted?.Invoke("InstrumentDisconnected", command.OperationId, 0, exchange.ErrorDetail);
                    }
                    else
                    {
                        _canAcceptNewOrdinaryWork = false;
                    }

                    var cause = exchange.TimedOut
                        ? "timeout"
                        : exchange.Disconnected
                            ? "disconnect"
                            : exchange.CorruptedFrame
                                ? "corrupted frame"
                                : "ambiguous response";
                    detail = $"AutoZero outcome uncertain ({cause}): {exchange.ErrorDetail ?? "no valid response"}. Do not retry before reconciling instrument state.";
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Unknown,
                        evidenceGap: true,
                        detail: detail,
                        cancellationToken: CancellationToken.None,
                        requiresRecoveryConfirmation: true).ConfigureAwait(false);
                    await BestEffortMarkRecoveryConfirmationAsync(detail, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            lock (_activeOpSync)
            {
                if (string.Equals(_activeOperationId, command.OperationId, StringComparison.Ordinal))
                {
                    _activeOperationId = null;
                }
            }

            _serialChannel.Release();
        }

        if (shouldStartReconnect)
        {
            StartInProcessReconnectLoop();
        }

        NotifyStatusSnapshotChanged();

        var finalRecord = await Journal.GetOperationAsync(command.OperationId, CancellationToken.None).ConfigureAwait(false);
        return new AutoZeroDispatchOutcome(
            PreInvokeJournalOutcome.Journaled,
            finalRecord,
            InstrumentBusy: false,
            InstrumentDisconnected: instrumentDisconnected,
            Detail: detail,
            GateRejected: gateRejected,
            StalePermit: stalePermit);
    }

    public Task<StopExecutionResult> DispatchStopAsync(
        string stopOperationId,
        string targetOperationId,
        string reason,
        string? targetHostSessionId = null,
        long? targetHostGeneration = null,
        string? technicalOriginSummary = null,
        CancellationToken cancellationToken = default)
        => DispatchStopCoreAsync(
            stopOperationId,
            targetOperationId,
            reason,
            targetHostSessionId,
            targetHostGeneration,
            technicalOriginSummary,
            cancellationToken,
            CancellationToken.None);

    private async Task<StopExecutionResult> DispatchStopCoreAsync(
        string stopOperationId,
        string targetOperationId,
        string reason,
        string? targetHostSessionId,
        long? targetHostGeneration,
        string? technicalOriginSummary,
        CancellationToken cancellationToken,
        CancellationToken executionCancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stopOperationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetOperationId);

        // Verify late Stop against bound HostSession if provided.
        if (!string.IsNullOrWhiteSpace(targetHostSessionId) &&
            !string.Equals(targetHostSessionId, Journal.HostSessionId, StringComparison.Ordinal))
        {
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                StopExecutionStatus.TargetNotFound,
                EvidenceGap: false,
                ObservedPoints: 0,
                Detail: $"TargetHostSessionId '{targetHostSessionId}' does not match active session '{Journal.HostSessionId}'.");
        }

        var opRecord = await Journal.GetOperationAsync(targetOperationId, cancellationToken).ConfigureAwait(false);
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

        if (targetHostGeneration.HasValue && opRecord.HostGeneration != targetHostGeneration.Value)
        {
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                StopExecutionStatus.TargetNotFound,
                EvidenceGap: false,
                ObservedPoints: opRecord.ObservedPoints,
                Detail: $"TargetHostGeneration {targetHostGeneration.Value} does not match operation generation {opRecord.HostGeneration}.");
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

        var isKnownActiveTarget = string.Equals(ActiveOperationId, targetOperationId, StringComparison.Ordinal);

        // Late Stop for an already-settled operation (Interrupted/Failed/NotExecuted/Unknown) MUST NOT
        // preempt or mis-stop a different subsequent scan currently active on the instrument!
        if (!isKnownActiveTarget &&
            opRecord.State is JournalExecutionState.Interrupted or JournalExecutionState.Failed or JournalExecutionState.NotExecuted or JournalExecutionState.Unknown or JournalExecutionState.SemanticConflict)
        {
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                StopExecutionStatus.TargetNotFound,
                EvidenceGap: opRecord.EvidenceGap,
                ObservedPoints: opRecord.ObservedPoints,
                Detail: $"Operation '{targetOperationId}' is already in terminal state '{opRecord.State}' and is not the active scan.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        // Once admission starts, communication cancellation must not abandon the Stop.
        // Host shutdown supplies its remaining budget separately.
        using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(executionCancellationToken);
        stopCts.CancelAfter(_options.GracefulShutdownBudget > TimeSpan.Zero
            ? _options.GracefulShutdownBudget
            : TimeSpan.FromMilliseconds(100));
        var stopToken = stopCts.Token;

        // FT-14: Journal Stop intent before invoking CancelStop.
        // Narrow exception: if Stop journal write fails completely, ONLY allow safe Stop when target is
        // the known currently active operation, and explicitly record EvidenceGap = true!
        var stopLogDegraded = false;
        PreInvokeJournalResult stopJournalResult;
        try
        {
            stopJournalResult = await Journal.TryJournalStopAsync(
                stopOperationId,
                targetOperationId,
                reason,
                technicalOriginSummary,
                stopToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            stopJournalResult = new PreInvokeJournalResult(
                PreInvokeJournalOutcome.JournalWriteFailed,
                null,
                $"Stop journal write threw: {ex.Message}");
        }

        if (stopJournalResult.Outcome is PreInvokeJournalOutcome.SemanticConflict or PreInvokeJournalOutcome.StaleGeneration)
        {
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                StopExecutionStatus.Failed,
                EvidenceGap: false,
                ObservedPoints: opRecord.ObservedPoints,
                Detail: stopJournalResult.ErrorDetail ?? $"Stop '{stopOperationId}' was rejected by the journal ({stopJournalResult.Outcome}).");
        }

        if (stopJournalResult.Outcome == PreInvokeJournalOutcome.IdempotentReplay)
        {
            var priorStop = stopJournalResult.Record;
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                priorStop?.State == JournalExecutionState.Completed ? StopExecutionStatus.Stopped : StopExecutionStatus.Failed,
                EvidenceGap: priorStop is not
                {
                    State: JournalExecutionState.Completed or JournalExecutionState.NotExecuted or JournalExecutionState.Failed,
                    EvidenceGap: false,
                },
                ObservedPoints: opRecord.ObservedPoints,
                Detail: $"Stop '{stopOperationId}' was already journaled as '{priorStop?.State}'; CancelStop was not reissued.");
        }

        if (stopJournalResult.Outcome == PreInvokeJournalOutcome.JournalWriteFailed)
        {
            if (!isKnownActiveTarget)
            {
                return new StopExecutionResult(
                    stopOperationId,
                    targetOperationId,
                    StopExecutionStatus.Failed,
                    EvidenceGap: true,
                    ObservedPoints: opRecord.ObservedPoints,
                    Detail: $"Stop journal write failed and target '{targetOperationId}' is not the known active operation; SDK call refused.");
            }

            stopLogDegraded = true;
            _canAcceptNewOrdinaryWork = false;
        }

        async Task<StopExecutionResult> SettleUnissuedStopAsync(
            StopExecutionStatus status,
            CommandJournalRecord? target,
            string detail,
            bool evidenceGap = false)
        {
            if (stopJournalResult.Outcome == PreInvokeJournalOutcome.Journaled)
            {
                try
                {
                    await Journal.TransitionOperationStateAsync(
                        stopOperationId,
                        JournalExecutionState.NotExecuted,
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is SqliteException or IOException)
                {
                    _canAcceptNewOrdinaryWork = false;
                    return new StopExecutionResult(
                        stopOperationId,
                        targetOperationId,
                        StopExecutionStatus.Failed,
                        EvidenceGap: true,
                        ObservedPoints: target?.ObservedPoints ?? 0,
                        Detail: $"{detail} Could not settle unissued Stop '{stopOperationId}' in the journal: {ex.Message}");
                }
            }

            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                status,
                EvidenceGap: evidenceGap || stopLogDegraded || target?.EvidenceGap == true,
                ObservedPoints: target?.ObservedPoints ?? 0,
                Detail: detail);
        }

        Task SettleIssuedStopAsync(JournalExecutionState state, string detail, bool? evidenceGap = null) =>
            stopJournalResult.Outcome == PreInvokeJournalOutcome.Journaled
                ? BestEffortTransitionAsync(stopOperationId, state, evidenceGap: evidenceGap, detail: detail)
                : Task.CompletedTask;

        // Only signal high-priority preemption when targeting the active operation (never mis-stop another scan!).
        if (string.Equals(ActiveOperationId, targetOperationId, StringComparison.Ordinal))
        {
            _stopRequested = true;
        }

        var serialAcquired = false;
        var stopIssued = false;
        try
        {
            await _serialChannel.WaitAsync(stopToken).ConfigureAwait(false);
            serialAcquired = true;

            // Re-check whether natural completion won the race before acquiring serial channel.
            opRecord = await Journal.GetOperationAsync(targetOperationId, stopToken).ConfigureAwait(false);
            if (opRecord is { State: JournalExecutionState.Completed })
            {
                if (ActiveOperationId is null)
                {
                    _stopRequested = false;
                }

                return await SettleUnissuedStopAsync(
                    StopExecutionStatus.AlreadyCompleted,
                    opRecord,
                    "Operation completed naturally before Stop reached instrument.").ConfigureAwait(false);
            }

            // Re-verify target settled state and active target under serial channel so a late Stop
            // never leaves an unissued InFlight Stop journal row or sends CancelStop to a newer scan.
            var activeNow = ActiveOperationId;
            if (!string.Equals(activeNow, targetOperationId, StringComparison.Ordinal) &&
                opRecord is { State: JournalExecutionState.Interrupted or JournalExecutionState.Failed or JournalExecutionState.NotExecuted or JournalExecutionState.Unknown or JournalExecutionState.SemanticConflict })
            {
                return await SettleUnissuedStopAsync(
                    StopExecutionStatus.TargetNotFound,
                    opRecord,
                    $"Operation '{targetOperationId}' settled as '{opRecord.State}' before Stop reached serial channel.").ConfigureAwait(false);
            }

            if (activeNow is not null && !string.Equals(activeNow, targetOperationId, StringComparison.Ordinal))
            {
                return await SettleUnissuedStopAsync(
                    StopExecutionStatus.TargetNotFound,
                    opRecord,
                    $"Active operation is now '{activeNow}', not '{targetOperationId}'; late Stop isolated.").ConfigureAwait(false);
            }

            if (!IsConnected)
            {
                return await SettleUnissuedStopAsync(
                    StopExecutionStatus.Failed,
                    opRecord,
                    "Instrument connection already closed before CancelStop could be sent.",
                    evidenceGap: true).ConfigureAwait(false);
            }

            // Send CancelStop(0x06, 0x02) targeting ScanPassive (0x02, 0x12).
            byte[] cancelArgs = [PhoenixCommandIds.ScanPassive.Command, PhoenixCommandIds.ScanPassive.SubCommand];
            stopToken.ThrowIfCancellationRequested();
            stopIssued = true;
            var cancelExchange = await _transport.SendMultiResponseAsync(
                PhoenixCommandIds.CancelStop,
                cancelArgs,
                _options.StopTimeout,
                stopToken).ConfigureAwait(false);

            if (cancelExchange.TimedOut)
            {
                // Controlled fault isolation: Stop timed out -> actively close TCP socket!
                _transport.Close();
                _canAcceptNewOrdinaryWork = false;
                var timeoutDetail = $"Stop '{stopOperationId}' timed out; TCP closed for controlled fault isolation.";
                await BestEffortTransitionAsync(
                    targetOperationId,
                    JournalExecutionState.Unknown,
                    evidenceGap: true,
                    detail: timeoutDetail,
                    cancellationToken: stopToken).ConfigureAwait(false);
                await SettleIssuedStopAsync(JournalExecutionState.Unknown, timeoutDetail, evidenceGap: true).ConfigureAwait(false);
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
                var disconnectDetail = $"Instrument disconnected during Stop '{stopOperationId}'.";
                await BestEffortTransitionAsync(
                    targetOperationId,
                    JournalExecutionState.Unknown,
                    evidenceGap: true,
                    detail: disconnectDetail,
                    cancellationToken: stopToken).ConfigureAwait(false);
                await SettleIssuedStopAsync(JournalExecutionState.Unknown, disconnectDetail, evidenceGap: true).ConfigureAwait(false);
                await Journal.MarkRequiresRecoveryConfirmationAsync(disconnectDetail, CancellationToken.None).ConfigureAwait(false);

                return new StopExecutionResult(
                    stopOperationId,
                    targetOperationId,
                    StopExecutionStatus.Failed,
                    EvidenceGap: true,
                    ObservedPoints: opRecord?.ObservedPoints ?? 0,
                    Detail: "Instrument disconnected during Stop.");
            }

            if (!cancelExchange.Succeeded || cancelExchange.FinalResponse?.ResponseType != PhoenixResponseType.Success)
            {
                _canAcceptNewOrdinaryWork = false;
                var rejectCode = cancelExchange.FinalResponse?.ResponseType.ToString() ?? "NoResponse";
                var rejectDetail = $"Stop '{stopOperationId}' rejected by instrument ({rejectCode}): {cancelExchange.ErrorDetail ?? "CancelStop failed"}.";
                await BestEffortTransitionAsync(
                    targetOperationId,
                    JournalExecutionState.Unknown,
                    evidenceGap: true,
                    detail: rejectDetail,
                    cancellationToken: stopToken).ConfigureAwait(false);
                await SettleIssuedStopAsync(JournalExecutionState.Failed, rejectDetail, evidenceGap: true).ConfigureAwait(false);

                return new StopExecutionResult(
                    stopOperationId,
                    targetOperationId,
                    StopExecutionStatus.Failed,
                    EvidenceGap: true,
                    ObservedPoints: opRecord?.ObservedPoints ?? 0,
                    Detail: rejectDetail);
            }

            // Confirm physical stop completed: GetSysState MUST succeed and report Idle.
            var idleCheck = await ConfirmInstrumentIdleAsync(_options.StopTimeout, stopToken).ConfigureAwait(false);
            if (!idleCheck.ConfirmedIdle)
            {
                _canAcceptNewOrdinaryWork = false;
                var unconfirmedDetail = $"Stop '{stopOperationId}': {idleCheck.FailureDetail}";

                await BestEffortTransitionAsync(
                    targetOperationId,
                    JournalExecutionState.Unknown,
                    evidenceGap: true,
                    detail: unconfirmedDetail,
                    cancellationToken: stopToken).ConfigureAwait(false);
                await SettleIssuedStopAsync(JournalExecutionState.Failed, unconfirmedDetail, evidenceGap: true).ConfigureAwait(false);

                return new StopExecutionResult(
                    stopOperationId,
                    targetOperationId,
                    StopExecutionStatus.Failed,
                    EvidenceGap: true,
                    ObservedPoints: opRecord?.ObservedPoints ?? 0,
                    Detail: unconfirmedDetail);
            }

            var stopDetail = stopLogDegraded
                ? $"Stopped under narrow Stop-journal-failure exception by '{stopOperationId}' ({reason}); EVIDENCE GAP."
                : string.IsNullOrWhiteSpace(technicalOriginSummary)
                    ? $"Stopped by '{stopOperationId}' ({reason})."
                    : $"Stopped by '{stopOperationId}' ({reason}; origin={technicalOriginSummary}).";

            await BestEffortTransitionAsync(
                targetOperationId,
                JournalExecutionState.Interrupted,
                evidenceGap: stopLogDegraded ? true : null,
                detail: stopDetail,
                cancellationToken: stopToken,
                requiresRecoveryConfirmation: !string.IsNullOrWhiteSpace(technicalOriginSummary) ? true : null).ConfigureAwait(false);

            await SettleIssuedStopAsync(JournalExecutionState.Completed, stopDetail).ConfigureAwait(false);

            CommandJournalRecord? updated = null;
            try
            {
                updated = await Journal.GetOperationAsync(targetOperationId, stopToken).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort read under degraded journal.
            }

            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                stopLogDegraded ? StopExecutionStatus.StopLogDegradedStopped : StopExecutionStatus.Stopped,
                EvidenceGap: stopLogDegraded,
                ObservedPoints: updated?.ObservedPoints ?? opRecord?.ObservedPoints ?? 0,
                Detail: stopLogDegraded
                    ? "Stopped via narrow Stop-journal-failure exception; evidence gap recorded."
                    : "Stopped cleanly.");
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            _canAcceptNewOrdinaryWork = false;
            _transport.Close();
            var detail = $"Stop '{stopOperationId}' execution budget expired; instrument TCP closed for controlled fault isolation.";
            if (!stopIssued)
            {
                return await SettleUnissuedStopAsync(
                    StopExecutionStatus.TimedOutIsolated,
                    opRecord,
                    detail,
                    evidenceGap: true).ConfigureAwait(false);
            }

            await BestEffortTransitionAsync(
                targetOperationId,
                JournalExecutionState.Unknown,
                evidenceGap: true,
                detail: detail).ConfigureAwait(false);
            await SettleIssuedStopAsync(JournalExecutionState.Unknown, detail, evidenceGap: true).ConfigureAwait(false);
            return new StopExecutionResult(
                stopOperationId,
                targetOperationId,
                StopExecutionStatus.TimedOutIsolated,
                EvidenceGap: true,
                ObservedPoints: opRecord?.ObservedPoints ?? 0,
                Detail: detail);
        }
        finally
        {
            if (serialAcquired)
            {
                _serialChannel.Release();
            }

            if (stopIssued || stopJournalResult.Outcome == PreInvokeJournalOutcome.Journaled)
            {
                // The scan can release its active slot before Stop finishes settling or observing the instrument.
                NotifyStatusSnapshotChanged();
            }

            if (!IsConnected && !_shuttingDown && !_hardwareIdentityMismatch)
            {
                StartInProcessReconnectLoop();
            }
        }
    }

    /// <summary>
    /// Graceful DeviceHost shutdown within a bounded total budget (ADR-0005 default: 10 s):
    /// 1. Stop accepting new work immediately.
    /// 2. Bounded stop of any active operation while preserving reliable partial spectrum and unacked Spool copies.
    /// 3. Best-effort Logout and close instrument connection within remaining budget.
    /// 4. Best-effort WAL checkpoint without deleting unacked Spool copies.
    /// If budget expires, closes connections honestly and leaves real journal evidence for restart reconciliation.
    /// </summary>
    public async Task GracefulShutdownAsync(
        TimeSpan? totalBudget = null,
        CancellationToken cancellationToken = default)
    {
        lock (_permitInvokeSync)
        {
            _shuttingDown = true;
            _canAcceptNewOrdinaryWork = false;
        }

        NotifyStatusSnapshotChanged();

        var budget = totalBudget ?? _options.GracefulShutdownBudget;
        if (budget <= TimeSpan.Zero)
        {
            budget = TimeSpan.FromMilliseconds(100);
        }

        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budgetCts.CancelAfter(budget);

        await StopReconnectLoopAsync(budgetCts.Token).ConfigureAwait(false);

        _idleObservationCts.Cancel();
        if (_idleObservationTask is not null)
        {
            try
            {
                await _idleObservationTask.WaitAsync(budgetCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (budgetCts.IsCancellationRequested)
            {
                // The remaining shutdown steps share this same bounded budget.
            }
        }

        if (_telemetryObservationTask is not null)
        {
            try
            {
                await _telemetryObservationTask.WaitAsync(budgetCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (budgetCts.IsCancellationRequested)
            {
                // The remaining shutdown steps share this same bounded budget.
            }
        }

        var activeOp = ActiveOperationId;
        Task? activeTask;
        lock (_activeOpSync)
        {
            activeTask = _activeScanTask;
        }

        if (!string.IsNullOrWhiteSpace(activeOp))
        {
            try
            {
                await DispatchStopCoreAsync(
                    stopOperationId: $"shutdown-stop-{Guid.NewGuid():N}",
                    targetOperationId: activeOp,
                    reason: "DeviceHost graceful shutdown",
                    targetHostSessionId: null,
                    targetHostGeneration: null,
                    technicalOriginSummary: null,
                    cancellationToken: budgetCts.Token,
                    executionCancellationToken: budgetCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutdown budget exhausted during stop; leave honest journal evidence for restart reconciliation.
                _transport.Close();
                return;
            }
            catch
            {
                // Best-effort during shutdown.
            }

            if (activeTask is not null)
            {
                try
                {
                    await activeTask.WaitAsync(budgetCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Budget expired or task faulted.
                }
            }
        }

        try
        {
            await GracefulLogoutAndCloseAsync(budgetCts.Token).ConfigureAwait(false);
        }
        catch
        {
            _transport.Close();
        }

        try
        {
            if (!budgetCts.IsCancellationRequested)
            {
                await Spool.CheckpointTruncateAsync(budgetCts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort checkpoint; unacked spool chunks remain durable in SQLite/WAL.
        }
    }

    public async Task GracefulLogoutAndCloseAsync(CancellationToken cancellationToken = default)
    {
        SetAcceptanceGate(false);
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
                NotifyStatusSnapshotChanged();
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
            await GracefulShutdownAsync(_options.GracefulShutdownBudget).ConfigureAwait(false);
        }
        catch
        {
            _transport.Close();
        }

        await _transport.DisposeAsync().ConfigureAwait(false);
        await Store.DisposeAsync().ConfigureAwait(false);
        _serialChannel.Dispose();
        _idleObservationCts.Dispose();
    }

    private async Task ConnectAndLoginExclusiveAsync(CancellationToken cancellationToken)
    {
        var target = Volatile.Read(ref _selectedTarget);
        await _transport.ConnectAsync(target?.Host ?? _options.Host, target?.Port ?? _options.Port,
            _options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
        await ExchangeControllerLoginAsync(_transport, PhoenixLoginType.Login, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExchangeControllerLoginAsync(
        PhoenixTcpTransport transport, PhoenixLoginType action, CancellationToken cancellationToken)
    {
        var loginArgs = PhoenixPayloadCodec.EncodeLoginRequest(
            action,
            _options.AuthKey,
            _options.ControllerUserName);

        var loginExchange = await transport.SendSingleResponseAsync(
            PhoenixCommandIds.UserLogin,
            loginArgs,
            _options.CommandTimeout,
            cancellationToken).ConfigureAwait(false);

        if (!loginExchange.Succeeded ||
            loginExchange.FinalResponse is not { ResponseType: PhoenixResponseType.Success })
        {
            var actionLabel = action == PhoenixLoginType.Login ? "login" : "logout";
            var reason = loginExchange.FinalResponse?.ResponseType.ToString() ?? loginExchange.ErrorDetail ?? "Unknown";
            throw new InvalidOperationException($"Exclusive Controller {actionLabel} failed: {reason}");
        }
    }

    private async Task<PhoenixHardwareIdentity> ReadHardwareIdentityAsync(
        PhoenixTcpTransport transport, CancellationToken cancellationToken)
    {
        var infoExchange = await transport.SendSingleResponseAsync(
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

        return new PhoenixHardwareIdentity(sn, model, fw, hw);
    }

    private async Task VerifyHardwareIdentityAsync(CancellationToken cancellationToken)
    {
        var identity = await ReadHardwareIdentityAsync(_transport, cancellationToken).ConfigureAwait(false);
        var (sn, model, _, _) = identity;
        var target = Volatile.Read(ref _selectedTarget);
        var expectedSerial = target?.SerialNumber ?? _options.ExpectedSerialNumber;
        var expectedModel = target?.Model ?? _options.ExpectedModel;
        if (!string.IsNullOrWhiteSpace(expectedSerial) &&
            !string.Equals(sn, expectedSerial, StringComparison.Ordinal))
        {
            _hardwareIdentityMismatch = true;
            _canAcceptNewOrdinaryWork = false;
            _transport.Close();
            NotifyStatusSnapshotChanged();
            throw new HardwareIdentityMismatchException(
                $"Hardware serial number mismatch: expected '{expectedSerial}', actual '{sn}'.");
        }

        if (!string.IsNullOrWhiteSpace(expectedModel) &&
            !string.Equals(model, expectedModel, StringComparison.Ordinal))
        {
            _hardwareIdentityMismatch = true;
            _canAcceptNewOrdinaryWork = false;
            _transport.Close();
            NotifyStatusSnapshotChanged();
            throw new HardwareIdentityMismatchException(
                $"Hardware model mismatch: expected '{expectedModel}', actual '{model}'.");
        }

        _hardwareIdentityMismatch = false;
        HardwareIdentity = identity;
    }

    private async Task ConnectLoginAndVerifyAsync(CancellationToken cancellationToken)
    {
        await ConnectAndLoginExclusiveAsync(cancellationToken).ConfigureAwait(false);
        await VerifyHardwareIdentityAsync(cancellationToken).ConfigureAwait(false);

        var stateExchange = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetSysState,
            arguments: null,
            timeout: _options.CommandTimeout,
            cancellationToken).ConfigureAwait(false);

        if (!stateExchange.Succeeded || stateExchange.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 5 })
        {
            _transport.Close();
            throw new InvalidOperationException(
                $"GetSysState verification failed after reconnect: {stateExchange.ErrorDetail ?? stateExchange.FinalResponse?.ResponseType.ToString() ?? "no response"}");
        }

        _lastObservedState = (PhoenixSystemState)stateExchange.FinalResponse.Data[0];
        _lastObservedErrorCode = BinaryPrimitives.ReadUInt32LittleEndian(stateExchange.FinalResponse.Data.AsSpan(1, 4));
        _pollingTimeoutHold = false;
        _idleTimeoutHold = false;
        ClearTelemetryCache(notify: false);
        await Journal.IncrementConnectionGenerationAsync(cancellationToken).ConfigureAwait(false);
    }

    private void RecordConnectedStartupStages()
    {
        if (!_completedStages.Contains(StartupStage.InstrumentConnectedAndLoggedIn))
        {
            _completedStages.Add(StartupStage.InstrumentConnectedAndLoggedIn);
        }

        if (!_completedStages.Contains(StartupStage.HardwareIdentityVerified))
        {
            _completedStages.Add(StartupStage.HardwareIdentityVerified);
        }

        if (!_completedStages.Contains(StartupStage.Reconciled))
        {
            _completedStages.Add(StartupStage.Reconciled);
        }
    }

    private async Task HandleDetectedDisconnectAsync(bool wasIdleObservation, CancellationToken cancellationToken = default)
    {
        if (_shuttingDown)
        {
            return;
        }

        var unackedChunks = await Spool.CountTotalUnackedSpoolChunksAsync(cancellationToken).ConfigureAwait(false);
        var hasPendingCommands = await Journal.HasPendingInFlightCommandsAsync(cancellationToken).ConfigureAwait(false);
        var completelyIdle = wasIdleObservation &&
            ActiveOperationId is null &&
            unackedChunks == 0 &&
            !hasPendingCommands;

        if (!completelyIdle)
        {
            _canAcceptNewOrdinaryWork = false;
            await Store.MarkRequiresRecoveryConfirmationAsync(
                "Instrument TCP disconnected while an operation or pending spool was present.",
                includePendingSpoolOperations: true,
                cancellationToken).ConfigureAwait(false);
        }

        ClearTelemetryCache(notify: false);
        StartInProcessReconnectLoop();
    }

    private void StartInProcessReconnectLoop()
    {
        if (_shuttingDown || _hardwareIdentityMismatch || IsConnected ||
            (_options.AwaitSelectedInstrument && SelectedInstrumentId is null))
        {
            return;
        }

        lock (_reconnectSync)
        {
            if (_shuttingDown || _hardwareIdentityMismatch || IsConnected ||
                (_options.AwaitSelectedInstrument && SelectedInstrumentId is null))
            {
                return;
            }

            if (_reconnectTask is { IsCompleted: false })
            {
                return;
            }

            _pollingTimeoutHold = false;
            _idleTimeoutHold = false;
            Volatile.Write(
                ref _disconnectedLinkState,
                _options.FastReconnectWindow > TimeSpan.Zero
                    ? (int)InstrumentLinkState.ReconnectingFast
                    : (int)InstrumentLinkState.OfflineRetrying);

            _reconnectCts?.Dispose();
            _reconnectCts = new CancellationTokenSource();
            var startedUtc = _timeProvider.GetUtcNow();
            var token = _reconnectCts.Token;
            _reconnectTask = Task.Run(() => RunInstrumentReconnectLoopAsync(startedUtc, token), CancellationToken.None);
        }

        NotifyStatusSnapshotChanged();
    }

    private async Task StopReconnectLoopAsync(CancellationToken cancellationToken)
    {
        Task? runningTask;
        CancellationTokenSource? cts;
        lock (_reconnectSync)
        {
            cts = _reconnectCts;
            runningTask = _reconnectTask;
            _reconnectCts = null;
            _reconnectTask = null;
        }

        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        if (runningTask is not null)
        {
            try
            {
                await runningTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown or manual rebuild preemption.
            }
        }

        cts?.Dispose();
    }

    private async Task RunInstrumentReconnectLoopAsync(DateTimeOffset disconnectStartedUtc, CancellationToken ct)
    {
        var fastDeadline = disconnectStartedUtc + _options.FastReconnectWindow;
        var fastBackoffs = _options.FastReconnectBackoffs is { Count: > 0 }
            ? _options.FastReconnectBackoffs
            : [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)];
        var fastAttemptIndex = 0;

        try
        {
            while (!ct.IsCancellationRequested && !_shuttingDown && !_hardwareIdentityMismatch && !IsConnected)
            {
                var now = _timeProvider.GetUtcNow();
                TimeSpan delay;
                if (now < fastDeadline)
                {
                    var rawBackoff = fastBackoffs[Math.Min(fastAttemptIndex, fastBackoffs.Count - 1)];
                    fastAttemptIndex++;
                    var remaining = fastDeadline - now;
                    delay = rawBackoff <= remaining ? rawBackoff : remaining;
                    if (delay <= TimeSpan.Zero)
                    {
                        delay = TimeSpan.FromMilliseconds(1);
                    }
                }
                else
                {
                    var prev = Interlocked.Exchange(ref _disconnectedLinkState, (int)InstrumentLinkState.OfflineRetrying);
                    if (prev != (int)InstrumentLinkState.OfflineRetrying)
                    {
                        NotifyStatusSnapshotChanged();
                    }

                    delay = _options.OfflineRetryInterval;
                }

                await Task.Delay(delay, _timeProvider, ct).ConfigureAwait(false);

                if (ct.IsCancellationRequested || _shuttingDown || _hardwareIdentityMismatch || IsConnected)
                {
                    break;
                }

                if (_timeProvider.GetUtcNow() >= fastDeadline)
                {
                    var prev = Interlocked.Exchange(ref _disconnectedLinkState, (int)InstrumentLinkState.OfflineRetrying);
                    if (prev != (int)InstrumentLinkState.OfflineRetrying)
                    {
                        NotifyStatusSnapshotChanged();
                    }
                }

                await _serialChannel.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (ct.IsCancellationRequested || _shuttingDown || _hardwareIdentityMismatch || IsConnected)
                    {
                        break;
                    }

                    await ConnectLoginAndVerifyAsync(ct).ConfigureAwait(false);
                    RecordConnectedStartupStages();
                    NotifyStatusSnapshotChanged();
                    return;
                }
                catch (HardwareIdentityMismatchException)
                {
                    // Hard-blocked: immediately stop auto-retry.
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    _transport.Close();
                }
                finally
                {
                    _serialChannel.Release();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled by shutdown or manual rebuild.
        }
    }

    private sealed class HardwareIdentityMismatchException(string message) : InvalidOperationException(message);

    private static readonly PhoenixCommandId SimulatorSetScanSampleName = new(0xFE, 0x01);
    private const int SimulatorMaxSampleNameBytes = 255;

    /// <summary>
    /// Selects the simulator sample spectrum for the next scan. An empty name clears the previous selection.
    /// The command only selects simulated data, so a rejection response is ignored and the scan continues.
    /// </summary>
    private async Task<PhoenixWireExchange> SendSimulatorScanSampleNameAsync(string? sampleLabel)
    {
        var name = sampleLabel?.Trim() ?? string.Empty;
        var payload = System.Text.Encoding.UTF8.GetBytes(name);
        if (payload.Length > SimulatorMaxSampleNameBytes)
        {
            payload = [];
        }

        return await _transport.SendSingleResponseAsync(SimulatorSetScanSampleName, payload, _options.CommandTimeout)
            .ConfigureAwait(false);
    }

    private async Task RunPassiveScanLoopAsync(PassiveScanDispatchCommand command)
    {
        uint nextPointIndex = 0;
        uint nextChunkIndex = 0;
        var emptyReads = 0;
        DateTimeOffset? lastSpaceCheckUtc = null;
        var shouldStartReconnect = false;
        OpticalVerificationEvidenceSnapshot? verifiedOpticalEvidence = null;

        try
        {
            // Step 1: SetScanSpeed + ScanPassive under serial channel.
            await _serialChannel.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!TryEnterPhysicalInvokeWindow(command, out var preInFlightDisconnected, out var preInFlightDetail))
                {
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.NotExecuted,
                        detail: preInFlightDetail,
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                    shouldStartReconnect = preInFlightDisconnected;
                    return;
                }

                await Journal.TransitionOperationStateAsync(
                    command.OperationId, JournalExecutionState.InFlight).ConfigureAwait(false);

                // Authoritative post-InFlight linearization check: zero awaits remain before writing to _transport.
                if (!TryEnterPhysicalInvokeWindow(command, out var postInFlightDisconnected, out var postInFlightDetail))
                {
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.NotExecuted,
                        detail: postInFlightDetail,
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                    shouldStartReconnect = postInFlightDisconnected;
                    return;
                }

                var sendSimulatorSampleName = Volatile.Read(ref _selectedTarget) is { } selectedTarget
                    ? selectedTarget.IsSimulator
                    : _options.SendSimulatorScanSampleName;
                if (sendSimulatorSampleName)
                {
                    var sampleExchange = await SendSimulatorScanSampleNameAsync(command.SampleLabel).ConfigureAwait(false);
                    if (!sampleExchange.Succeeded || !IsConnected)
                    {
                        // No physical command has been sent for this operation yet, so its outcome is certain.
                        // A timed-out exchange may still answer late; the polling hold forces a session rebuild
                        // before any further command can read from this connection. A response code other than
                        // Success only means no sample spectrum was selected, so the scan continues.
                        if (sampleExchange.TimedOut && IsConnected)
                        {
                            _pollingTimeoutHold = true;
                            _canAcceptNewOrdinaryWork = false;
                            NotifyStatusSnapshotChanged();
                        }

                        if (sampleExchange.Disconnected || !IsConnected)
                        {
                            _canAcceptNewOrdinaryWork = false;
                            HostEventEmitted?.Invoke("InstrumentDisconnected", command.OperationId, nextPointIndex, sampleExchange.ErrorDetail);
                            shouldStartReconnect = true;
                        }

                        await Journal.TransitionOperationStateAsync(
                            command.OperationId,
                            JournalExecutionState.NotExecuted,
                            detail: $"Simulator scan sample selection failed before scan start: {sampleExchange.ErrorDetail ?? "disconnected"}",
                            cancellationToken: CancellationToken.None).ConfigureAwait(false);
                        return;
                    }
                }

                if (command.OpticalSetup is { } opticalSetup)
                {
                    var setupResult = await ExecuteOpticalSetupAndReadinessAsync(command, opticalSetup).ConfigureAwait(false);
                    if (!setupResult.Succeeded)
                    {
                        shouldStartReconnect = setupResult.ShouldStartReconnect;
                        return;
                    }

                    verifiedOpticalEvidence = setupResult.Evidence;
                }
                else
                {
                    var speedExchange = await _transport.SendSingleResponseAsync(
                        PhoenixCommandIds.SetScanSpeed,
                        [(byte)command.ScanSpeed],
                        _options.CommandTimeout).ConfigureAwait(false);

                    if (!speedExchange.Succeeded || speedExchange.FinalResponse?.ResponseType != PhoenixResponseType.Success)
                    {
                        if (speedExchange.TimedOut && IsConnected)
                        {
                            _pollingTimeoutHold = true;
                            _canAcceptNewOrdinaryWork = false;
                            NotifyStatusSnapshotChanged();
                        }

                        if (speedExchange.Disconnected || !IsConnected)
                        {
                            _canAcceptNewOrdinaryWork = false;
                            await Journal.MarkRequiresRecoveryConfirmationAsync(
                                "Instrument TCP disconnected during SetScanSpeed.",
                                CancellationToken.None).ConfigureAwait(false);
                            HostEventEmitted?.Invoke("InstrumentDisconnected", command.OperationId, nextPointIndex, speedExchange.ErrorDetail);
                            shouldStartReconnect = true;
                        }

                        var unknownOutcome = speedExchange.TimedOut || speedExchange.Disconnected;
                        await Journal.TransitionOperationStateAsync(
                            command.OperationId,
                            unknownOutcome ? JournalExecutionState.Unknown : JournalExecutionState.Failed,
                            detail: $"SetScanSpeed failed: {speedExchange.ErrorDetail ?? speedExchange.FinalResponse?.ResponseType.ToString()}",
                            requiresRecoveryConfirmation: unknownOutcome).ConfigureAwait(false);
                        return;
                    }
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
                    if (startExchange.TimedOut && IsConnected)
                    {
                        _pollingTimeoutHold = true;
                        _canAcceptNewOrdinaryWork = false;
                        NotifyStatusSnapshotChanged();
                    }

                    if (startExchange.Disconnected || !IsConnected)
                    {
                        _canAcceptNewOrdinaryWork = false;
                        await Journal.MarkRequiresRecoveryConfirmationAsync(
                            "Instrument TCP disconnected during ScanPassive start.",
                            CancellationToken.None).ConfigureAwait(false);
                        HostEventEmitted?.Invoke("InstrumentDisconnected", command.OperationId, nextPointIndex, startExchange.ErrorDetail);
                        shouldStartReconnect = true;
                    }

                    var unknownOutcome = startExchange.TimedOut || startExchange.Disconnected;
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        unknownOutcome ? JournalExecutionState.Unknown : JournalExecutionState.Failed,
                        detail: $"ScanPassive failed: {startExchange.ErrorDetail ?? startExchange.FinalResponse?.ResponseType.ToString()}",
                        requiresRecoveryConfirmation: unknownOutcome).ConfigureAwait(false);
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
                var completedInsideSerialChannel = false;
                await _serialChannel.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_stopRequested)
                    {
                        return;
                    }

                    if (!IsConnected)
                    {
                        await HandleMidScanDisconnectAsync(
                            command.OperationId,
                            nextPointIndex,
                            detail: "Instrument disconnected during passive scan (ADR-0004 Branch A); partial spectrum preserved.",
                            recoveryReason: "Instrument TCP disconnected during passive scan.",
                            eventDetail: "Instrument disconnected mid-scan.").ConfigureAwait(false);
                        shouldStartReconnect = true;
                        return;
                    }

                    readExchange = await _transport.SendSingleResponseAsync(
                        PhoenixCommandIds.ScanPassiveRead,
                        PhoenixPayloadCodec.EncodePassiveReadRequest(nextPointIndex),
                        _options.CommandTimeout).ConfigureAwait(false);

                    // If the instrument already returned the final Success frame, persist the final chunk &
                    // Completed state BEFORE releasing _serialChannel so a racing Stop sees Completed (never overwrites it!).
                    if (!readExchange.Disconnected && !readExchange.TimedOut &&
                        readExchange.FinalResponse is { ResponseType: PhoenixResponseType.Success } finalResp)
                    {
                        var decodedFinal = PhoenixPayloadCodec.DecodePassiveScanReadResponse(finalResp.Data);
                        if (decodedFinal.Points.Count > 0)
                        {
                            var rawBytes = PhoenixPayloadCodec.EncodeWavelengthPoints(decodedFinal.Points);
                            if (!TryEvaluateInFlightSpaceIfDue(ref lastSpaceCheckUtc, rawBytes.Length, out var inFlightCheck))
                            {
                                await ExecuteLocalControlledStopLockedAsync(
                                    command.OperationId,
                                    nextPointIndex,
                                    inFlightCheck?.DiagnosticMessage ?? "Local storage exhausted during final chunk.",
                                    sendCancelStop: false).ConfigureAwait(false);
                                return;
                            }

                            try
                            {
                                var digest = ChunkDigestCalculator.ComputeSha256Hex(rawBytes);
                                await Spool.AppendSpoolChunkAsync(
                                    command.OperationId,
                                    streamId: "primary",
                                    chunkIndex: nextChunkIndex,
                                    startPointIndex: decodedFinal.StartIndex,
                                    pointCount: (uint)decodedFinal.Points.Count,
                                    payload: rawBytes,
                                    chunkDigest: digest,
                                    isFinalChunk: true).ConfigureAwait(false);

                                nextChunkIndex++;
                                nextPointIndex = decodedFinal.StartIndex + (uint)decodedFinal.Points.Count;
                                PublishScanPointTelemetry(decodedFinal.Points[^1], force: true);
                            }
                            catch (Exception ex)
                            {
                                await ExecuteLocalControlledStopLockedAsync(
                                    command.OperationId,
                                    nextPointIndex,
                                    $"Spool write failed on final chunk: {ex.Message}",
                                    sendCancelStop: false).ConfigureAwait(false);
                                return;
                            }
                        }

                        string? completedEvidenceJson = null;
                        if (verifiedOpticalEvidence is not null)
                        {
                            completedEvidenceJson = JsonSerializer.Serialize(
                                verifiedOpticalEvidence with
                                {
                                    Stage = "Completed",
                                    BlockingReason = null,
                                    ObservedAtUtc = _timeProvider.GetUtcNow(),
                                },
                                EvidenceJsonOptions);
                        }

                        await Journal.TransitionOperationStateWithEvidenceAsync(
                            command.OperationId,
                            JournalExecutionState.Completed,
                            completedEvidenceJson,
                            observedPoints: nextPointIndex).ConfigureAwait(false);
                        ReleaseActiveOperation(command.OperationId);
                        HostEventEmitted?.Invoke("ScanCompleted", command.OperationId, nextPointIndex, null);
                        completedInsideSerialChannel = true;
                    }
                }
                finally
                {
                    _serialChannel.Release();
                }

                if (completedInsideSerialChannel)
                {
                    return;
                }

                if (readExchange.Disconnected)
                {
                    // ADR-0004 Branch A: TCP disconnect aborts the passive scan on Lambda35Peak_0_4_5_18;
                    // preserve all reliably read partial chunks honestly without fabricating or rescanning.
                    var detail = nextPointIndex > 0
                        ? $"Instrument TCP disconnected mid-scan (ADR-0004 Branch A); preserved {nextPointIndex} reliable partial points."
                        : $"Instrument TCP disconnected before reading any points: {readExchange.ErrorDetail}";
                    await HandleMidScanDisconnectAsync(
                        command.OperationId,
                        nextPointIndex,
                        detail: detail,
                        recoveryReason: $"Instrument TCP disconnected during passive scan '{command.OperationId}'.",
                        eventDetail: readExchange.ErrorDetail).ConfigureAwait(false);
                    shouldStartReconnect = true;
                    return;
                }

                if (readExchange.TimedOut || readExchange.FinalResponse is null)
                {
                    if (IsConnected)
                    {
                        _pollingTimeoutHold = true;
                    }

                    _canAcceptNewOrdinaryWork = false;
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Unknown,
                        observedPoints: nextPointIndex,
                        evidenceGap: true,
                        detail: $"Passive scan read failed: {readExchange.ErrorDetail}").ConfigureAwait(false);
                    NotifyStatusSnapshotChanged();
                    return;
                }

                var resp = readExchange.FinalResponse;
                if (resp.ResponseType == PhoenixResponseType.CommandNotExecuted)
                {
                    // Under Lambda35Peak_0_4_5_18, CancelStop clears passive buffer and returns CommandNotExecuted.
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Interrupted,
                        observedPoints: nextPointIndex,
                        detail: "Passive scan cancelled (CommandNotExecuted).").ConfigureAwait(false);
                    return;
                }

                if (resp.ResponseType != PhoenixResponseType.MoreData)
                {
                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.Failed,
                        observedPoints: nextPointIndex,
                        detail: $"ScanPassiveRead returned {resp.ResponseType}.").ConfigureAwait(false);
                    return;
                }

                var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(resp.Data);
                if (decoded.Points.Count > 0)
                {
                    emptyReads = 0;
                    var rawBytes = PhoenixPayloadCodec.EncodeWavelengthPoints(decoded.Points);

                    // Interval-based in-flight local disk space check (ADR-0002 / ADR-0005).
                    if (!TryEvaluateInFlightSpaceIfDue(ref lastSpaceCheckUtc, rawBytes.Length, out var inFlightCheck))
                    {
                        await ExecuteLocalControlledStopAsync(
                            command.OperationId,
                            nextPointIndex,
                            inFlightCheck?.DiagnosticMessage ?? "Local storage exhausted during active scan.").ConfigureAwait(false);
                        return;
                    }

                    try
                    {
                        var digest = ChunkDigestCalculator.ComputeSha256Hex(rawBytes);
                        await Spool.AppendSpoolChunkAsync(
                            command.OperationId,
                            streamId: "primary",
                            chunkIndex: nextChunkIndex,
                            startPointIndex: decoded.StartIndex,
                            pointCount: (uint)decoded.Points.Count,
                            payload: rawBytes,
                            chunkDigest: digest,
                            isFinalChunk: false).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // In-flight spool write failure -> trigger local controlled stop preserving already-spooled partial spectrum!
                        await ExecuteLocalControlledStopAsync(
                            command.OperationId,
                            nextPointIndex,
                            $"In-flight spool write failed ({ex.Message}); local controlled stop triggered to preserve partial spectrum.").ConfigureAwait(false);
                        return;
                    }

                    nextChunkIndex++;
                    nextPointIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                    PublishScanPointTelemetry(decoded.Points[^1], force: false);

                    await Journal.TransitionOperationStateAsync(
                        command.OperationId,
                        JournalExecutionState.InFlight,
                        observedPoints: nextPointIndex).ConfigureAwait(false);

                    HostEventEmitted?.Invoke(
                        "ScanProgress",
                        command.OperationId,
                        nextPointIndex,
                        null);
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
                            await Journal.TransitionOperationStateAsync(
                                command.OperationId,
                                JournalExecutionState.Interrupted,
                                observedPoints: nextPointIndex,
                                detail: "Instrument reported Idle while returning empty MoreData.").ConfigureAwait(false);
                            return;
                        }

                        emptyReads = 0;
                    }
                }

                await Task.Delay(_options.PollInterval).ConfigureAwait(false);
            }
        }
        finally
        {
            ReleaseActiveOperation(command.OperationId);
            if (shouldStartReconnect && !_shuttingDown && !_hardwareIdentityMismatch)
            {
                StartInProcessReconnectLoop();
            }
        }
    }

    /// <summary>
    /// Controlled manual instrument session rebuild (ADR-0005 / S1-R5):
    /// Refuses while an active physical scan is running, cleanly closes any old TCP connection,
    /// reconnects, executes Exclusive Controller login, GetSysInfo hardware identity verification,
    /// GetSysState == Idle check, mints a new ConnectionSessionId (invalidating old permits),
    /// and never bypasses any pending operator confirmation or Unknown operation gate.
    /// </summary>
    public async Task<RebuildInstrumentSessionOutcome> RebuildInstrumentSessionAsync(
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        lock (_activeOpSync)
        {
            if (_options.AwaitSelectedInstrument && SelectedInstrumentId is null)
            {
                return TargetOutcome(false, false, "Select an instrument before rebuilding its connection.");
            }

            if (_shuttingDown)
            {
                return new RebuildInstrumentSessionOutcome(
                    Accepted: false,
                    Succeeded: false,
                    Store.ConnectionSessionId,
                    Store.ConnectionGeneration,
                    CurrentInstrumentLinkState,
                    "DeviceHost is shutting down.");
            }

            if (_activeOperationId is { } activeOp)
            {
                return new RebuildInstrumentSessionOutcome(
                    Accepted: false,
                    Succeeded: false,
                    Store.ConnectionSessionId,
                    Store.ConnectionGeneration,
                    CurrentInstrumentLinkState,
                    $"Cannot rebuild instrument session while operation '{activeOp}' is active.");
            }

            if (_rebuildingSession)
            {
                return new RebuildInstrumentSessionOutcome(
                    Accepted: false,
                    Succeeded: false,
                    Store.ConnectionSessionId,
                    Store.ConnectionGeneration,
                    CurrentInstrumentLinkState,
                    "Instrument session rebuild is already in progress.");
            }

            _rebuildingSession = true;
        }

        try
        {
            await StopReconnectLoopAsync(cancellationToken).ConfigureAwait(false);

            await _serialChannel.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_shuttingDown)
                {
                    return new RebuildInstrumentSessionOutcome(
                        Accepted: false,
                        Succeeded: false,
                        Store.ConnectionSessionId,
                        Store.ConnectionGeneration,
                        CurrentInstrumentLinkState,
                        "DeviceHost is shutting down.");
                }

                if (ActiveOperationId is { } activeInsideLock)
                {
                    return new RebuildInstrumentSessionOutcome(
                        Accepted: false,
                        Succeeded: false,
                        Store.ConnectionSessionId,
                        Store.ConnectionGeneration,
                        CurrentInstrumentLinkState,
                        $"Cannot rebuild instrument session while operation '{activeInsideLock}' is active.");
                }

                if (IsConnected)
                {
                    try
                    {
                        var logoutArgs = PhoenixPayloadCodec.EncodeLoginRequest(
                            PhoenixLoginType.Logout,
                            _options.AuthKey,
                            _options.ControllerUserName);
                        await _transport.SendSingleResponseAsync(
                            PhoenixCommandIds.UserLogin,
                            logoutArgs,
                            TimeSpan.FromMilliseconds(Math.Min(1500, Math.Max(200, _options.CommandTimeout.TotalMilliseconds))),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Best-effort Logout before closing TCP socket.
                    }

                    _transport.Close();
                }

                _pollingTimeoutHold = false;
                _idleTimeoutHold = false;
                _hardwareIdentityMismatch = false;
                ClearTelemetryCache(notify: true);

                try
                {
                    await ConnectLoginAndVerifyAsync(cancellationToken).ConfigureAwait(false);
                    RecordConnectedStartupStages();
                    NotifyStatusSnapshotChanged();

                    if (_lastObservedState != PhoenixSystemState.Idle)
                    {
                        return new RebuildInstrumentSessionOutcome(
                            Accepted: true,
                            Succeeded: false,
                            Store.ConnectionSessionId,
                            Store.ConnectionGeneration,
                            CurrentInstrumentLinkState,
                            $"Instrument reconnected, but GetSysState reported '{_lastObservedState}' instead of Idle.");
                    }

                    return new RebuildInstrumentSessionOutcome(
                        Accepted: true,
                        Succeeded: true,
                        Store.ConnectionSessionId,
                        Store.ConnectionGeneration,
                        CurrentInstrumentLinkState,
                        string.IsNullOrWhiteSpace(reason)
                            ? "Instrument session rebuilt and verified Connected & Idle."
                            : $"Instrument session rebuilt ({reason.Trim()}) and verified Connected & Idle.");
                }
                catch (HardwareIdentityMismatchException ex)
                {
                    NotifyStatusSnapshotChanged();
                    return new RebuildInstrumentSessionOutcome(
                        Accepted: true,
                        Succeeded: false,
                        Store.ConnectionSessionId,
                        Store.ConnectionGeneration,
                        InstrumentLinkState.HardwareIdentityMismatch,
                        ex.Message);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _transport.Close();
                    StartInProcessReconnectLoop();
                    return new RebuildInstrumentSessionOutcome(
                        Accepted: true,
                        Succeeded: false,
                        Store.ConnectionSessionId,
                        Store.ConnectionGeneration,
                        CurrentInstrumentLinkState,
                        $"Instrument session rebuild could not reconnect: {ex.Message}");
                }
            }
            finally
            {
                _serialChannel.Release();
            }
        }
        finally
        {
            lock (_activeOpSync)
            {
                _rebuildingSession = false;
            }
        }
    }

    internal async Task<(RebuildInstrumentSessionOutcome Outcome, PhoenixHardwareIdentity? Identity)> TestConnectionAsync(
        InstrumentProbeEndpoint endpoint, CancellationToken ct)
    {
        lock (_activeOpSync)
        {
            if (!_options.AwaitSelectedInstrument || _shuttingDown || _rebuildingSession ||
                _selectedTarget is not null || _transport.IsConnected || ActiveOperationId is not null || Store.HasUnreconciledState)
            {
                return (TargetOutcome(false, false, "Disconnect the current instrument and complete pending recovery before testing."), null);
            }

            _rebuildingSession = true;
        }

        try
        {
            await _serialChannel.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_shuttingDown)
                {
                    return (TargetOutcome(false, false, "DeviceHost is shutting down."), null);
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                await using var probe = new PhoenixTcpTransport();
                await probe.ConnectAsync(endpoint.Host, endpoint.Port, _options.ConnectTimeout, timeout.Token).ConfigureAwait(false);
                await ExchangeControllerLoginAsync(probe, PhoenixLoginType.Login, timeout.Token).ConfigureAwait(false);
                PhoenixHardwareIdentity identity;
                try
                {
                    identity = await ReadHardwareIdentityAsync(probe, timeout.Token).ConfigureAwait(false);
                }
                finally
                {
                    await ExchangeControllerLoginAsync(probe, PhoenixLoginType.Logout, timeout.Token).ConfigureAwait(false);
                }

                return (TargetOutcome(true, true, null), identity);
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or InvalidOperationException or TimeoutException ||
                ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return (TargetOutcome(true, false, $"Instrument connection test failed. {ex.Message}"), null);
            }
            finally
            {
                _serialChannel.Release();
            }
        }
        finally
        {
            lock (_activeOpSync)
            {
                _rebuildingSession = false;
            }
        }
    }

    internal async Task<RebuildInstrumentSessionOutcome> ChangeInstrumentTargetAsync(
        InstrumentConnectionTarget? target, bool recoverTarget, CancellationToken ct)
    {
        lock (_activeOpSync)
        {
            if (!_options.AwaitSelectedInstrument || _shuttingDown || _rebuildingSession)
            {
                return TargetOutcome(false, false, "DeviceHost cannot change its instrument target at this time.");
            }

            if (ActiveOperationId is { } activeOperation)
            {
                return TargetOutcome(false, false, $"Operation '{activeOperation}' is still active.");
            }

            _rebuildingSession = true;
        }

        try
        {
            var current = Volatile.Read(ref _selectedTarget);
            if (target is not null && current is not null)
            {
                return current.Equals(target)
                    ? TargetOutcome(true, IsConnected, IsConnected ? null : "The current instrument is reconnecting.")
                    : TargetOutcome(false, false, "Release the current instrument before connecting a different target.");
            }

            if ((!recoverTarget || target is null) && Store.HasUnreconciledState)
            {
                return TargetOutcome(false, false, "DeviceHost has unresolved operations or pending spectrum handoff.");
            }

            if (target is null)
            {
                if (current is null)
                {
                    return TargetOutcome(true, true, null);
                }

                var observed = await ObserveIdleSystemStateAsync(ct).ConfigureAwait(false);
                if (!observed.Succeeded || observed.SystemState != PhoenixSystemState.Idle ||
                    observed.ErrorCode != 0 || !IsConnected || Store.HasUnreconciledState)
                {
                    return TargetOutcome(false, false, "Release requires a reachable instrument verified idle and no pending handoff.");
                }
            }

            await _serialChannel.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                SetAcceptanceGate(false);
                if (target is null)
                {
                    return await ReleaseSelectedInstrumentAsync(ct).ConfigureAwait(false);
                }

                Volatile.Write(ref _selectedTarget, target);
                HardwareIdentity = null;
                _hardwareIdentityMismatch = false;
                ClearTelemetryCache(notify: true);
                try
                {
                    await ConnectLoginAndVerifyAsync(ct).ConfigureAwait(false);
                    RecordConnectedStartupStages();
                    return TargetOutcome(true, true, null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _transport.Close();
                    HardwareIdentity = null;
                    if (recoverTarget)
                    {
                        StartInProcessReconnectLoop();
                    }
                    else
                    {
                        Volatile.Write(ref _selectedTarget, null);
                    }

                    return TargetOutcome(true, false, $"Could not connect to {target.Host}:{target.Port}. {ex.Message}");
                }
                catch (OperationCanceledException)
                {
                    _transport.Close();
                    HardwareIdentity = null;
                    if (recoverTarget)
                    {
                        StartInProcessReconnectLoop();
                    }
                    else
                    {
                        Volatile.Write(ref _selectedTarget, null);
                    }

                    throw;
                }
            }
            finally
            {
                _serialChannel.Release();
            }
        }
        finally
        {
            lock (_activeOpSync)
            {
                _rebuildingSession = false;
            }
        }
    }

    private async Task<RebuildInstrumentSessionOutcome> ReleaseSelectedInstrumentAsync(CancellationToken ct)
    {
        var logoutArgs = PhoenixPayloadCodec.EncodeLoginRequest(
            PhoenixLoginType.Logout, _options.AuthKey, _options.ControllerUserName);
        PhoenixWireExchange logout;
        try
        {
            logout = await _transport.SendSingleResponseAsync(
                PhoenixCommandIds.UserLogin, logoutArgs, _options.CommandTimeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            FenceUnverifiedRelease();
            throw;
        }

        if (!logout.Succeeded)
        {
            // Idle can be read without exclusive control after an unacknowledged logout.
            FenceUnverifiedRelease();
            return TargetOutcome(false, false, "Exclusive Controller release could not be verified. Reconnecting to the original instrument.");
        }

        if (logout.FinalResponse?.ResponseType != PhoenixResponseType.Success)
        {
            return TargetOutcome(false, false, $"Exclusive Controller release was rejected: {logout.FinalResponse?.ResponseType}.");
        }

        _transport.Close();
        try
        {
            await Journal.IncrementConnectionGenerationAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            FenceUnverifiedRelease();
            throw;
        }
        Volatile.Write(ref _selectedTarget, null);
        HardwareIdentity = null;
        _hardwareIdentityMismatch = false;
        NotifyStatusSnapshotChanged();
        return TargetOutcome(true, true, null);
    }

    private void FenceUnverifiedRelease()
    {
        _transport.Close();
        HardwareIdentity = null;
        StartInProcessReconnectLoop();
    }

    private RebuildInstrumentSessionOutcome TargetOutcome(bool accepted, bool succeeded, string? detail) =>
        new(accepted, succeeded, Store.ConnectionSessionId, Store.ConnectionGeneration, CurrentInstrumentLinkState, detail);

    private bool TryEvaluateInFlightSpaceIfDue(
        ref DateTimeOffset? lastSpaceCheckUtc,
        int incomingChunkBytes,
        out StorageCapacityCheckResult? checkResult)
    {
        var now = _timeProvider.GetUtcNow();
        var interval = _options.Capacity.InFlightSpaceCheckInterval;
        if (lastSpaceCheckUtc is not null &&
            now >= lastSpaceCheckUtc.Value &&
            (now - lastSpaceCheckUtc.Value) < interval)
        {
            checkResult = null;
            return true;
        }

        lastSpaceCheckUtc = now;
        checkResult = LocalStorageCapacityEvaluator.EvaluateInFlight(
            Spool.DatabasePath, _spaceMonitor, _options.Capacity, incomingChunkBytes);
        return checkResult.Sufficient;
    }

    private async Task ExecuteLocalControlledStopAsync(
        string operationId,
        uint preservedPoints,
        string reason)
    {
        await _serialChannel.WaitAsync().ConfigureAwait(false);
        try
        {
            await ExecuteLocalControlledStopLockedAsync(operationId, preservedPoints, reason, sendCancelStop: true).ConfigureAwait(false);
        }
        finally
        {
            _serialChannel.Release();
        }
    }

    private async Task<(bool ConfirmedIdle, string? FailureDetail)> ConfirmInstrumentIdleAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var pollInterval = TimeSpan.FromMilliseconds(25);
        var started = _timeProvider.GetTimestamp();
        var remaining = timeout;
        string failureDetail;
        do
        {
            var stateExchange = await _transport.SendSingleResponseAsync(
                PhoenixCommandIds.GetSysState,
                arguments: null,
                timeout: remaining,
                cancellationToken).ConfigureAwait(false);

            var response = stateExchange.FinalResponse;
            if (stateExchange.Succeeded && response is { ResponseType: PhoenixResponseType.Success, Data.Length: >= 5 })
            {
                var observedState = (PhoenixSystemState)response.Data[0];
                _lastObservedState = observedState;
                _lastObservedErrorCode = BinaryPrimitives.ReadUInt32LittleEndian(response.Data.AsSpan(1, 4));
                if (observedState == PhoenixSystemState.Idle)
                {
                    return (true, null);
                }

                failureDetail = $"did not stop instrument; GetSysState reported '{observedState}'";
                if (observedState != PhoenixSystemState.Busy)
                {
                    break;
                }
            }
            else
            {
                failureDetail = $"failed to confirm Idle state: {stateExchange.ErrorDetail ?? response?.ResponseType.ToString() ?? "query failed"}";
                if (!stateExchange.Succeeded || response?.ResponseType != PhoenixResponseType.SystemBusy)
                {
                    break;
                }
            }

            remaining = timeout - _timeProvider.GetElapsedTime(started);
            if (remaining <= pollInterval)
            {
                break;
            }

            await Task.Delay(pollInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
            remaining = timeout - _timeProvider.GetElapsedTime(started);
        }
        while (remaining > TimeSpan.Zero);

        return (false, failureDetail);
    }

    private async Task ExecuteLocalControlledStopLockedAsync(
        string operationId,
        uint preservedPoints,
        string reason,
        bool sendCancelStop)
    {
        _canAcceptNewOrdinaryWork = false;
        var stopConfirmed = !sendCancelStop;
        string? unconfirmedDetail = null;

        if (sendCancelStop && IsConnected)
        {
            byte[] cancelArgs = [PhoenixCommandIds.ScanPassive.Command, PhoenixCommandIds.ScanPassive.SubCommand];
            var cancelExchange = await _transport.SendMultiResponseAsync(
                PhoenixCommandIds.CancelStop,
                cancelArgs,
                _options.StopTimeout).ConfigureAwait(false);

            if (cancelExchange.TimedOut)
            {
                _transport.Close();
                unconfirmedDetail = "CancelStop timed out during local controlled stop";
            }
            else if (cancelExchange.Succeeded && cancelExchange.FinalResponse?.ResponseType == PhoenixResponseType.Success)
            {
                var idleCheck = await ConfirmInstrumentIdleAsync(_options.StopTimeout, CancellationToken.None).ConfigureAwait(false);
                stopConfirmed = idleCheck.ConfirmedIdle;
                if (!stopConfirmed)
                {
                    unconfirmedDetail = $"CancelStop accepted, but {idleCheck.FailureDetail}";
                }
            }
            else
            {
                unconfirmedDetail = $"CancelStop failed or rejected: {cancelExchange.ErrorDetail ?? cancelExchange.FinalResponse?.ResponseType.ToString() ?? "no response"}";
            }
        }
        else if (sendCancelStop)
        {
            unconfirmedDetail = "Instrument disconnected before local controlled stop";
        }

        var detail = stopConfirmed
            ? reason
            : string.IsNullOrWhiteSpace(unconfirmedDetail)
                ? reason
                : $"{reason} ({unconfirmedDetail})";

        await BestEffortTransitionAsync(
            operationId,
            stopConfirmed ? JournalExecutionState.Interrupted : JournalExecutionState.Unknown,
            observedPoints: preservedPoints,
            evidenceGap: !stopConfirmed,
            detail: detail,
            CancellationToken.None,
            requiresRecoveryConfirmation: true).ConfigureAwait(false);
        await BestEffortMarkRecoveryConfirmationAsync(detail, CancellationToken.None).ConfigureAwait(false);

        HostEventEmitted?.Invoke("LocalControlledStop", operationId, preservedPoints, detail);
    }

    private async Task HandleMidScanDisconnectAsync(
        string operationId,
        uint observedPoints,
        string detail,
        string recoveryReason,
        string? eventDetail)
    {
        _canAcceptNewOrdinaryWork = false;
        await BestEffortTransitionAsync(
            operationId,
            observedPoints > 0 ? JournalExecutionState.Interrupted : JournalExecutionState.Unknown,
            observedPoints: observedPoints,
            evidenceGap: observedPoints == 0,
            detail: detail,
            CancellationToken.None,
            requiresRecoveryConfirmation: true).ConfigureAwait(false);
        await BestEffortMarkRecoveryConfirmationAsync(recoveryReason, CancellationToken.None).ConfigureAwait(false);
        HostEventEmitted?.Invoke("InstrumentDisconnected", operationId, observedPoints, eventDetail);
    }

    private async Task BestEffortMarkRecoveryConfirmationAsync(
        string reason,
        CancellationToken cancellationToken)
    {
        try
        {
            await Journal.MarkRequiresRecoveryConfirmationAsync(reason, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort under degraded storage.
        }
    }

    private async Task BestEffortTransitionAsync(
        string operationId,
        JournalExecutionState newState,
        uint? observedPoints = null,
        bool? evidenceGap = null,
        string? detail = null,
        CancellationToken cancellationToken = default,
        bool? requiresRecoveryConfirmation = null)
    {
        try
        {
            await Journal.TransitionOperationStateAsync(
                operationId,
                newState,
                observedPoints,
                evidenceGap,
                detail,
                cancellationToken,
                requiresRecoveryConfirmation).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort under degraded storage.
        }
    }

    private static int EstimateExpectedPointCount(double startWavelengthNm, double endWavelengthNm, double intervalNm)
    {
        if (intervalNm <= 0 || double.IsNaN(intervalNm) || double.IsInfinity(intervalNm))
        {
            return 1;
        }

        var span = Math.Abs(endWavelengthNm - startWavelengthNm);
        var estimated = Math.Floor((span / intervalNm) + 1e-9) + 1.0;
        if (!double.IsFinite(estimated) || estimated < 1.0)
        {
            return 1;
        }

        return (int)Math.Min(estimated, 100_000.0);
    }

    private sealed record OpticalSetupOutcome(
        bool Succeeded,
        bool ShouldStartReconnect,
        OpticalVerificationEvidenceSnapshot? Evidence);

    private async Task<OpticalSetupOutcome> ExecuteOpticalSetupAndReadinessAsync(
        PassiveScanDispatchCommand command,
        OpticalSetupOptions optical)
    {
        var stage = "ReadinessCheck";
        bool readinessVerified = false;
        bool baselineOrReferenceVerified = false;
        bool slitApplied = false;
        int? verifiedSlitPositionIndex = null;
        double? verifiedSlitBandwidthNm = null;
        bool lampsApplied = false;
        bool? verifiedUvLampEnabled = null;
        bool? verifiedVisibleLampEnabled = null;
        bool lampSwitchApplied = false;
        int? verifiedLampSwitchWavelengthNm = null;
        bool speedApplied = false;
        uint? verifiedScanSpeedCode = null;
        var unverifiedFields = new List<string>();

        OpticalVerificationEvidenceSnapshot BuildEvidence(string? blockingReason) => new(
            Stage: stage,
            BlockingReason: blockingReason,
            SlitApplied: slitApplied,
            VerifiedSlitPositionIndex: verifiedSlitPositionIndex,
            VerifiedSlitBandwidthNm: verifiedSlitBandwidthNm,
            LampsApplied: lampsApplied,
            VerifiedUvLampEnabled: verifiedUvLampEnabled,
            VerifiedVisibleLampEnabled: verifiedVisibleLampEnabled,
            LampSwitchApplied: lampSwitchApplied,
            VerifiedLampSwitchWavelengthNm: verifiedLampSwitchWavelengthNm,
            SpeedApplied: speedApplied,
            VerifiedScanSpeedCode: verifiedScanSpeedCode,
            ReadinessVerified: readinessVerified,
            BaselineOrReferenceVerified: baselineOrReferenceVerified,
            UnverifiedFields: unverifiedFields.Distinct(StringComparer.Ordinal).ToArray(),
            ObservedAtUtc: _timeProvider.GetUtcNow());

        async Task<OpticalSetupOutcome> FailExchangeAsync(
            PhoenixWireExchange exchange,
            string stepName,
            string? explicitReason = null)
        {
            var shouldReconnect = false;
            if (exchange.TimedOut && IsConnected)
            {
                _pollingTimeoutHold = true;
                _canAcceptNewOrdinaryWork = false;
                NotifyStatusSnapshotChanged();
            }

            if (exchange.Disconnected || !IsConnected)
            {
                _canAcceptNewOrdinaryWork = false;
                await Journal.MarkRequiresRecoveryConfirmationAsync(
                    $"Instrument TCP disconnected during {stepName}.",
                    CancellationToken.None).ConfigureAwait(false);
                HostEventEmitted?.Invoke("InstrumentDisconnected", command.OperationId, 0, exchange.ErrorDetail);
                shouldReconnect = true;
            }

            var unknownOutcome = exchange.TimedOut || exchange.Disconnected;
            var reason = explicitReason ??
                $"{stepName} failed: {exchange.ErrorDetail ?? exchange.FinalResponse?.ResponseType.ToString() ?? "NoResponse"}";
            var evidence = BuildEvidence(reason);
            await Journal.TransitionOperationStateWithEvidenceAsync(
                command.OperationId,
                unknownOutcome ? JournalExecutionState.Unknown : JournalExecutionState.Failed,
                JsonSerializer.Serialize(evidence, EvidenceJsonOptions),
                detail: reason,
                requiresRecoveryConfirmation: unknownOutcome).ConfigureAwait(false);
            return new OpticalSetupOutcome(false, shouldReconnect, evidence);
        }

        async Task<OpticalSetupOutcome> FailValidationAsync(string reason)
        {
            var evidence = BuildEvidence(reason);
            await Journal.TransitionOperationStateWithEvidenceAsync(
                command.OperationId,
                JournalExecutionState.Failed,
                JsonSerializer.Serialize(evidence, EvidenceJsonOptions),
                detail: reason).ConfigureAwait(false);
            return new OpticalSetupOutcome(false, false, evidence);
        }

        // 1. Pre-apply readiness & parameter bounds checks (before mutating hardware).
        if (optical.MeasurementMode is not ("Absorbance" or "PercentTransmittance"))
        {
            return await FailValidationAsync($"不支持的测量模式：{optical.MeasurementMode}。").ConfigureAwait(false);
        }

        if (optical.SlitPositionIndex is < 0 or > 3)
        {
            return await FailValidationAsync($"不支持的狭缝位置索引：{optical.SlitPositionIndex}。").ConfigureAwait(false);
        }

        if (!optical.UvLampEnabled && !optical.VisibleLampEnabled)
        {
            return await FailValidationAsync("UV 灯与可见光灯至少需启用一个。").ConfigureAwait(false);
        }

        var isDualLamp = optical.UvLampEnabled && optical.VisibleLampEnabled;
        if (isDualLamp && (optical.LampSwitchWavelengthNm is not { } preCheckSwitchNm || preCheckSwitchNm < 280 || preCheckSwitchNm > 450))
        {
            return await FailValidationAsync("双灯模式下缺少有效的灯切换波长（280 至 450 nm）。").ConfigureAwait(false);
        }

        if ((uint)command.ScanSpeed > 10u)
        {
            return await FailValidationAsync($"不支持的扫描速度码：{(uint)command.ScanSpeed}。").ConfigureAwait(false);
        }

        var sysStateEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetSysState,
            arguments: null,
            _options.CommandTimeout).ConfigureAwait(false);
        if (!sysStateEx.Succeeded || sysStateEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 5 })
        {
            return await FailExchangeAsync(sysStateEx, "GetSysState").ConfigureAwait(false);
        }

        var observedSysState = (PhoenixSystemState)sysStateEx.FinalResponse.Data[0];
        var observedErrorCode = BinaryPrimitives.ReadUInt32LittleEndian(sysStateEx.FinalResponse.Data.AsSpan(1, 4));
        _lastObservedState = observedSysState;
        _lastObservedErrorCode = observedErrorCode;
        if (observedSysState != PhoenixSystemState.Idle || observedErrorCode != 0)
        {
            return await FailValidationAsync($"仪器当前不处于就绪空闲状态（状态={observedSysState}，错误码={observedErrorCode}）。").ConfigureAwait(false);
        }

        var calEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetPowerOnCalibrationState,
            arguments: null,
            _options.CommandTimeout).ConfigureAwait(false);
        if (!calEx.Succeeded || calEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 1 })
        {
            return await FailExchangeAsync(calEx, "GetPowerOnCalibrationState").ConfigureAwait(false);
        }

        if (calEx.FinalResponse.Data[0] == 0)
        {
            return await FailValidationAsync("仪器开机校准未完成（GetPowerOnCalibrationState=0），无法应用光学设置并开始扫描。").ConfigureAwait(false);
        }

        readinessVerified = true;
        await Journal.UpdateOperationOpticalEvidenceAsync(
            command.OperationId,
            JsonSerializer.Serialize(BuildEvidence(null), EvidenceJsonOptions)).ConfigureAwait(false);

        // 2. Apply optical settings: slit -> lamps -> (optional) lamp switch -> scan speed.
        stage = "SlitSetup";
        var slitEx = await _transport.SendMultiResponseAsync(
            PhoenixCommandIds.MoveSlitsPositionIndex,
            [(byte)optical.SlitPositionIndex],
            _options.CommandTimeout).ConfigureAwait(false);
        if (!slitEx.Succeeded || slitEx.FinalResponse?.ResponseType != PhoenixResponseType.Success)
        {
            return await FailExchangeAsync(slitEx, "MoveSlitsPositionIndex").ConfigureAwait(false);
        }

        slitApplied = true;
        await Journal.UpdateOperationOpticalEvidenceAsync(
            command.OperationId,
            JsonSerializer.Serialize(BuildEvidence(null), EvidenceJsonOptions)).ConfigureAwait(false);

        stage = "LampSetup";
        byte targetMask = 0x03;
        byte opsMask = 0x00;
        if (optical.UvLampEnabled) opsMask |= 0x01;
        if (optical.VisibleLampEnabled) opsMask |= 0x02;

        var lampEx = await _transport.SendMultiResponseAsync(
            PhoenixCommandIds.LampControl,
            [targetMask, opsMask],
            _options.CommandTimeout).ConfigureAwait(false);
        if (!lampEx.Succeeded || lampEx.FinalResponse?.ResponseType != PhoenixResponseType.Success)
        {
            return await FailExchangeAsync(lampEx, "LampControl").ConfigureAwait(false);
        }

        lampsApplied = true;
        await Journal.UpdateOperationOpticalEvidenceAsync(
            command.OperationId,
            JsonSerializer.Serialize(BuildEvidence(null), EvidenceJsonOptions)).ConfigureAwait(false);

        if (isDualLamp)
        {
            stage = "LampSwitchSetup";
            var switchNm = optical.LampSwitchWavelengthNm!.Value;
            var switchEx = await _transport.SendMultiResponseAsync(
                PhoenixCommandIds.SetLampChangePoint,
                PhoenixPayloadCodec.EncodeInt32(switchNm),
                _options.CommandTimeout).ConfigureAwait(false);
            if (!switchEx.Succeeded || switchEx.FinalResponse?.ResponseType != PhoenixResponseType.Success)
            {
                return await FailExchangeAsync(switchEx, "SetLampChangePoint").ConfigureAwait(false);
            }

            lampSwitchApplied = true;
            await Journal.UpdateOperationOpticalEvidenceAsync(
                command.OperationId,
                JsonSerializer.Serialize(BuildEvidence(null), EvidenceJsonOptions)).ConfigureAwait(false);
        }

        stage = "SpeedSetup";
        var speedEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.SetScanSpeed,
            [(byte)command.ScanSpeed],
            _options.CommandTimeout).ConfigureAwait(false);
        if (!speedEx.Succeeded || speedEx.FinalResponse?.ResponseType != PhoenixResponseType.Success)
        {
            return await FailExchangeAsync(speedEx, "SetScanSpeed").ConfigureAwait(false);
        }

        speedApplied = true;
        await Journal.UpdateOperationOpticalEvidenceAsync(
            command.OperationId,
            JsonSerializer.Serialize(BuildEvidence(null), EvidenceJsonOptions)).ConfigureAwait(false);

        // 3. Readback verification.
        stage = "ReadbackVerification";

        var entIdxEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.ReadPositionIndex,
            [(byte)PhoenixMotorType.EntranceSlit],
            _options.CommandTimeout).ConfigureAwait(false);
        if (entIdxEx.TimedOut || entIdxEx.Disconnected)
        {
            return await FailExchangeAsync(entIdxEx, "ReadPositionIndex(EntranceSlit)").ConfigureAwait(false);
        }

        var exitIdxEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.ReadPositionIndex,
            [(byte)PhoenixMotorType.ExitSlit],
            _options.CommandTimeout).ConfigureAwait(false);
        if (exitIdxEx.TimedOut || exitIdxEx.Disconnected)
        {
            return await FailExchangeAsync(exitIdxEx, "ReadPositionIndex(ExitSlit)").ConfigureAwait(false);
        }

        var entStepsEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetMotorCurrentSteps,
            [(byte)PhoenixMotorType.EntranceSlit],
            _options.CommandTimeout).ConfigureAwait(false);
        if (entStepsEx.TimedOut || entStepsEx.Disconnected)
        {
            return await FailExchangeAsync(entStepsEx, "GetMotorCurrentSteps(EntranceSlit)").ConfigureAwait(false);
        }

        var exitStepsEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetMotorCurrentSteps,
            [(byte)PhoenixMotorType.ExitSlit],
            _options.CommandTimeout).ConfigureAwait(false);
        if (exitStepsEx.TimedOut || exitStepsEx.Disconnected)
        {
            return await FailExchangeAsync(exitStepsEx, "GetMotorCurrentSteps(ExitSlit)").ConfigureAwait(false);
        }

        if (!entIdxEx.Succeeded || entIdxEx.FinalResponse?.ResponseType != PhoenixResponseType.Success ||
            !exitIdxEx.Succeeded || exitIdxEx.FinalResponse?.ResponseType != PhoenixResponseType.Success ||
            !entStepsEx.Succeeded || entStepsEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 4 } ||
            !exitStepsEx.Succeeded || exitStepsEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 4 })
        {
            unverifiedFields.Add("slitPositionIndex");
            unverifiedFields.Add("slitBandwidthNm");
            return await FailValidationAsync("狭缝位置回读失败，无法核实实际狭缝带宽。").ConfigureAwait(false);
        }

        var entTable = PhoenixPayloadCodec.DecodeInt32List(entIdxEx.FinalResponse.Data);
        var exitTable = PhoenixPayloadCodec.DecodeInt32List(exitIdxEx.FinalResponse.Data);
        var entStep = BinaryPrimitives.ReadInt32LittleEndian(entStepsEx.FinalResponse.Data);
        var exitStep = BinaryPrimitives.ReadInt32LittleEndian(exitStepsEx.FinalResponse.Data);
        var entPosIdx = entTable.IndexOf(entStep);
        var exitPosIdx = exitTable.IndexOf(exitStep);

        if (entPosIdx < 0 || exitPosIdx < 0 || entPosIdx != exitPosIdx)
        {
            unverifiedFields.Add("slitPositionIndex");
            unverifiedFields.Add("slitBandwidthNm");
            return await FailValidationAsync($"狭缝回读步数与档位表不一致（入口={entPosIdx}，出口={exitPosIdx}）。").ConfigureAwait(false);
        }

        verifiedSlitPositionIndex = entPosIdx;
        verifiedSlitBandwidthNm = MapSlitBandwidthNm(entPosIdx);
        if (verifiedSlitBandwidthNm is null)
        {
            unverifiedFields.Add("slitBandwidthNm");
        }

        if (entPosIdx != optical.SlitPositionIndex)
        {
            return await FailValidationAsync(
                $"狭缝带宽回读核验不符：请求索引 {optical.SlitPositionIndex} ({optical.SlitBandwidthNm:0.#} nm)，实际回读索引 {entPosIdx}。").ConfigureAwait(false);
        }

        var lampReadEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetLampState,
            arguments: null,
            _options.CommandTimeout).ConfigureAwait(false);
        if (lampReadEx.TimedOut || lampReadEx.Disconnected)
        {
            return await FailExchangeAsync(lampReadEx, "GetLampState").ConfigureAwait(false);
        }

        if (!lampReadEx.Succeeded || lampReadEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 1 })
        {
            unverifiedFields.Add("uvLampEnabled");
            unverifiedFields.Add("visibleLampEnabled");
            return await FailValidationAsync("光源状态回读失败，无法核实 UV/可见光灯状态。").ConfigureAwait(false);
        }

        var lampMask = lampReadEx.FinalResponse.Data[0];
        verifiedUvLampEnabled = (lampMask & 0x01) != 0;
        verifiedVisibleLampEnabled = (lampMask & 0x02) != 0;
        if (verifiedUvLampEnabled != optical.UvLampEnabled || verifiedVisibleLampEnabled != optical.VisibleLampEnabled)
        {
            return await FailValidationAsync(
                $"光源状态回读核验不符：请求 UV={optical.UvLampEnabled}/Vis={optical.VisibleLampEnabled}，实际 UV={verifiedUvLampEnabled}/Vis={verifiedVisibleLampEnabled}。").ConfigureAwait(false);
        }

        if (isDualLamp)
        {
            var switchReadEx = await _transport.SendSingleResponseAsync(
                PhoenixCommandIds.GetLampChangePoint,
                arguments: null,
                _options.CommandTimeout).ConfigureAwait(false);
            if (switchReadEx.TimedOut || switchReadEx.Disconnected)
            {
                return await FailExchangeAsync(switchReadEx, "GetLampChangePoint").ConfigureAwait(false);
            }

            if (!switchReadEx.Succeeded || switchReadEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 4 })
            {
                unverifiedFields.Add("lampSwitchWavelengthNm");
                return await FailValidationAsync("灯切换波长回读失败，无法核实双灯切换点。").ConfigureAwait(false);
            }

            verifiedLampSwitchWavelengthNm = BinaryPrimitives.ReadInt32LittleEndian(switchReadEx.FinalResponse.Data);
            if (verifiedLampSwitchWavelengthNm != optical.LampSwitchWavelengthNm)
            {
                return await FailValidationAsync(
                    $"灯切换波长回读核验不符：请求 {optical.LampSwitchWavelengthNm} nm，实际 {verifiedLampSwitchWavelengthNm} nm。").ConfigureAwait(false);
            }
        }

        var speedReadEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetScanSpeed,
            arguments: null,
            _options.CommandTimeout).ConfigureAwait(false);
        if (speedReadEx.TimedOut || speedReadEx.Disconnected)
        {
            return await FailExchangeAsync(speedReadEx, "GetScanSpeed").ConfigureAwait(false);
        }

        if (!speedReadEx.Succeeded || speedReadEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 1 })
        {
            unverifiedFields.Add("scanSpeedCode");
            return await FailValidationAsync("扫描速度回读失败，无法核实当前扫描速度码。").ConfigureAwait(false);
        }

        verifiedScanSpeedCode = speedReadEx.FinalResponse.Data[0];
        if (verifiedScanSpeedCode != (uint)command.ScanSpeed)
        {
            return await FailValidationAsync(
                $"扫描速度回读核验不符：请求速度码 {(uint)command.ScanSpeed}，实际速度码 {verifiedScanSpeedCode}。").ConfigureAwait(false);
        }

        await Journal.UpdateOperationOpticalEvidenceAsync(
            command.OperationId,
            JsonSerializer.Serialize(BuildEvidence(null), EvidenceJsonOptions)).ConfigureAwait(false);

        // 4. Baseline/reference verification under the applied optical conditions before ScanPassive.
        stage = "BaselineVerification";
        var darkEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.GetDarkSignal,
            arguments: null,
            _options.CommandTimeout).ConfigureAwait(false);
        if (!darkEx.Succeeded || darkEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 1 })
        {
            return await FailExchangeAsync(darkEx, "GetDarkSignal").ConfigureAwait(false);
        }

        var refEx = await _transport.SendSingleResponseAsync(
            PhoenixCommandIds.ReadPoint,
            arguments: null,
            _options.CommandTimeout).ConfigureAwait(false);
        if (!refEx.Succeeded || refEx.FinalResponse is not { ResponseType: PhoenixResponseType.Success, Data.Length: >= 8 })
        {
            return await FailExchangeAsync(refEx, "ReadPoint").ConfigureAwait(false);
        }

        var (sampleAdc, referenceAdc) = PhoenixPayloadCodec.DecodePointPair(refEx.FinalResponse.Data);
        var adcValid = optical.MeasurementMode == "PercentTransmittance"
            ? sampleAdc >= 0 && referenceAdc > 0
            : sampleAdc > 0 && referenceAdc > 0;
        if (!adcValid)
        {
            return await FailValidationAsync($"参比/暗电流基线能量检查未通过（SampleADC={sampleAdc}, ReferenceADC={referenceAdc}）。").ConfigureAwait(false);
        }

        baselineOrReferenceVerified = true;
        _lastMeasurementMode = optical.MeasurementMode;
        stage = "ScanExecution";
        PublishOpticalSetupTelemetry(
            verifiedSlitBandwidthNm,
            verifiedUvLampEnabled,
            verifiedVisibleLampEnabled,
            sampleAdc,
            referenceAdc,
            optical.MeasurementMode);
        var verifiedEvidence = BuildEvidence(null);
        await Journal.UpdateOperationOpticalEvidenceAsync(
            command.OperationId,
            JsonSerializer.Serialize(verifiedEvidence, EvidenceJsonOptions)).ConfigureAwait(false);

        return new OpticalSetupOutcome(true, false, verifiedEvidence);
    }

    private void ReleaseActiveOperation(string operationId)
    {
        var released = false;
        lock (_activeOpSync)
        {
            if (string.Equals(_activeOperationId, operationId, StringComparison.Ordinal))
            {
                _activeOperationId = null;
                _activeScanTask = null;
                released = true;
            }
        }

        if (released)
        {
            NotifyStatusSnapshotChanged();
        }
    }
}
