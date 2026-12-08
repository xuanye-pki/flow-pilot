using System.Text.Json;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Spectra;

namespace FlowPilot.InstrumentSimulator.Phoenix;

public sealed record ActiveControllerSession(string ConnectionId, string UserName, int AuthKey);

public sealed class PhoenixInstrumentState
{
    private const int MicrostepsPerStep = AnalyticalEnergyCurves.MicrostepsPerStep;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed record ActiveCommandHandle(CancellationTokenSource Cts, TaskCompletionSource Done);

    private readonly Lock _lock = new();
    private readonly PhoenixInstrumentOptions _initialOptions;
    private readonly Dictionary<(string ConnectionId, PhoenixCommandId CommandId), ActiveCommandHandle> _activeCommands = new();

    private ActiveControllerSession? _activeController;
    private string _serialNumber = string.Empty;
    private string _model = string.Empty;
    private string _firmwareVersion = string.Empty;
    private string _hardwareVersion = string.Empty;

    private bool _powerOnCalibrationEnabled;
    private int _lampChangePointNm = 340;
    private List<int> _filterChangePointsNm = [];
    private List<CalibrationSegment> _calibrationSegments = [];

    private readonly Dictionary<PhoenixMotorType, (int MaxPosition, short OffsetMicrosteps)> _motorLimits = new();
    private readonly Dictionary<PhoenixMotorType, int> _motorPositions = new();
    private readonly Dictionary<PhoenixMotorType, List<int>> _motorPositionIndices = new();
    private readonly Dictionary<PhoenixGratingMotorType, float> _gratingWavelengths = new();
    private readonly Dictionary<PhoenixLampType, PhoenixSwitchState> _lampStates = new();

    private PhoenixScanSpeed _scanSpeed = PhoenixScanSpeed.Speed480;
    private PhoenixSwitchState _darkSignal = PhoenixSwitchState.Off;
    private int _sampleDarkParam;
    private int _referenceDarkParam;
    private PhoenixFilterResponseTime _filterResponseTime = PhoenixFilterResponseTime.ZeroPointTwo;
    private PhoenixAutoZeroMode _autoZeroMode = PhoenixAutoZeroMode.Sample;

    private readonly Dictionary<PhoenixAccessoryChannel, bool> _accessoryForceForward = new();
    private int _linearAccessoryPosition;
    private (int MaxPosition, int MinPosition, short Offset) _linearAccessoryParam;
    private List<int> _linearAccessoryPositions = [];
    private byte _activeCellIndex;

    private readonly Dictionary<byte, string> _cellSampleOverrides = new();
    private readonly List<SampleRegistration> _registeredSamples = [];
    private string? _activeSampleOverride;
    private readonly Dictionary<string, string> _pendingScanSampleNames = new(StringComparer.Ordinal);
    private string? _lastScanSpectrumName;

    public PhoenixInstrumentState(PhoenixInstrumentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _initialOptions = options;
        ResetToInitialDefaults();
    }

    public AttachedAccessoryMode AttachedAccessory => _initialOptions.AttachedAccessory;
    public LinearCellChangerOptions LinearCellChangerOptions => _initialOptions.LinearCellChanger;

    public bool IsInstrumentBusy
    {
        get
        {
            lock (_lock)
            {
                return _activeCommands.Count > 0;
            }
        }
    }

    public void ResetToInitialDefaults()
    {
        ActiveCommandHandle[] activeHandles;
        lock (_lock)
        {
            activeHandles = [.. _activeCommands.Values];
            _activeCommands.Clear();
            _activeController = null;
            _serialNumber = _initialOptions.SerialNumber;
            _model = _initialOptions.Model;
            _firmwareVersion = _initialOptions.FirmwareVersion;
            _hardwareVersion = _initialOptions.HardwareVersion;

            _powerOnCalibrationEnabled = _initialOptions.InitialPowerOnCalibrated;
            _lampChangePointNm = 340;
            _filterChangePointsNm = [980, 795, 685, 560, 420, 384, 327, 190, 0];
            _calibrationSegments =
            [
                new(0, 19423, 0.047132f),
                new(19423, 25365, 0.047121f),
                new(25365, 36502, 0.047131f),
                new(36502, 43583, 0.047128f),
                new(43583, 48600, 0.045859f),
                new(48600, 54607, 0.048249f),
                new(54607, 65610, 0.046328f),
                new(65610, 87167, 0.047556f),
                new(87167, 110000, 0.047556f),
            ];

            _motorLimits.Clear();
            _motorLimits[PhoenixMotorType.Grating] = (26000, 1693);
            _motorLimits[PhoenixMotorType.ProGrating] = (28000, 2000);
            _motorLimits[PhoenixMotorType.LampSelect] = (400, 0);
            _motorLimits[PhoenixMotorType.Filter] = (600, 0);
            _motorLimits[PhoenixMotorType.EntranceSlit] = (400, 0);
            _motorLimits[PhoenixMotorType.ExitSlit] = (400, 0);

            _motorPositions.Clear();
            foreach (var (motor, limit) in _motorLimits)
            {
                _motorPositions[motor] = limit.OffsetMicrosteps / MicrostepsPerStep;
            }

            _motorPositionIndices.Clear();
            _motorPositionIndices[PhoenixMotorType.Filter] = [72, 92, 111, 131, 152, 172, 192, 211, 238];
            _motorPositionIndices[PhoenixMotorType.ExitSlit] = [14, 32, 50, 68, 86];
            _motorPositionIndices[PhoenixMotorType.LampSelect] = [2, 112];
            _motorPositionIndices[PhoenixMotorType.EntranceSlit] = [16, 34, 52, 70, 88];

            _gratingWavelengths.Clear();
            _gratingWavelengths[PhoenixGratingMotorType.Grating] = 0f;
            _gratingWavelengths[PhoenixGratingMotorType.ProGrating] = 0f;
            _gratingWavelengths[PhoenixGratingMotorType.All] = 0f;

            _lampStates.Clear();
            _lampStates[PhoenixLampType.Deuterium] = PhoenixSwitchState.Off;
            _lampStates[PhoenixLampType.Tungsten] = PhoenixSwitchState.Off;

            _scanSpeed = PhoenixScanSpeed.Speed480;
            _darkSignal = PhoenixSwitchState.Off;
            _sampleDarkParam = 0;
            _referenceDarkParam = 0;
            _filterResponseTime = PhoenixFilterResponseTime.ZeroPointTwo;
            _autoZeroMode = PhoenixAutoZeroMode.Sample;

            _accessoryForceForward.Clear();
            _accessoryForceForward[PhoenixAccessoryChannel.Accessory1] = false;
            _accessoryForceForward[PhoenixAccessoryChannel.Accessory2] = false;

            _linearAccessoryParam = (3000, -9000, 0);
            _linearAccessoryPosition = 0;
            _linearAccessoryPositions = [-5500, -4500, -3500, -2500, -1500, -500, 500, 1500];
            _activeCellIndex = 0;

            _cellSampleOverrides.Clear();
            foreach (var (cell, sample) in _initialOptions.LinearCellChanger.CellSamples)
            {
                _cellSampleOverrides[cell] = sample;
            }

            _registeredSamples.Clear();
            _activeSampleOverride = null;
            _pendingScanSampleNames.Clear();
            _lastScanSpectrumName = null;
        }

        foreach (var handle in activeHandles)
        {
            try
            {
                handle.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            handle.Done.TrySetResult();
        }
    }

    #region Exclusive Controller Login

    public bool TryLogin(string connectionId, string userName, int authKey)
    {
        lock (_lock)
        {
            if (_activeController is null)
            {
                if (_activeCommands.Count > 0)
                {
                    return false;
                }

                _activeController = new ActiveControllerSession(connectionId, userName, authKey);
                return true;
            }

            // Re-login on the same connection with identical credentials is idempotent.
            return _activeController.ConnectionId == connectionId
                && string.Equals(_activeController.UserName, userName, StringComparison.Ordinal)
                && _activeController.AuthKey == authKey;
        }
    }

    public bool TryLogout(string connectionId, string userName, int authKey)
        => TryLogoutWithStatus(connectionId, userName, authKey) == PhoenixResponseType.Success;

    public PhoenixResponseType TryLogoutWithStatus(string connectionId, string userName, int authKey)
    {
        lock (_lock)
        {
            if (_activeController is null)
            {
                return PhoenixResponseType.Success;
            }

            if (_activeController.ConnectionId != connectionId
                || !string.Equals(_activeController.UserName, userName, StringComparison.Ordinal)
                || _activeController.AuthKey != authKey)
            {
                return PhoenixResponseType.LoginFailed;
            }

            if (_activeCommands.Count > 0)
            {
                return PhoenixResponseType.SystemBusy;
            }

            _activeController = null;
            return PhoenixResponseType.Success;
        }
    }

    public void ReleaseControllerIfOwned(string connectionId)
    {
        lock (_lock)
        {
            if (_activeController is not null && _activeController.ConnectionId == connectionId)
            {
                _activeController = null;
            }
        }
    }

    public bool IsController(string connectionId)
    {
        lock (_lock)
        {
            return _activeController is not null && _activeController.ConnectionId == connectionId;
        }
    }

    public ActiveControllerSession? GetActiveController()
    {
        lock (_lock)
        {
            return _activeController;
        }
    }

    internal bool TryRegisterActiveCommand(
        string connectionId,
        PhoenixCommandId id,
        CancellationToken sessionToken,
        out CancellationTokenSource cts)
    {
        lock (_lock)
        {
            if (_activeCommands.Count > 0)
            {
                cts = null!;
                return false;
            }

            cts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeCommands[(connectionId, id)] = new ActiveCommandHandle(cts, done);
            return true;
        }
    }

    internal void UnregisterActiveCommand(
        string connectionId,
        PhoenixCommandId id,
        CancellationTokenSource expectedCts)
    {
        TaskCompletionSource? done = null;
        lock (_lock)
        {
            var key = (connectionId, id);
            if (_activeCommands.TryGetValue(key, out var handle) && ReferenceEquals(handle.Cts, expectedCts))
            {
                _activeCommands.Remove(key);
                done = handle.Done;
            }
        }

        done?.TrySetResult();
        expectedCts.Dispose();
    }

    internal async Task<bool> CancelActiveCommandAsync(
        string connectionId,
        PhoenixCommandId id,
        CancellationToken cancellationToken = default)
    {
        ActiveCommandHandle? handle;
        lock (_lock)
        {
            _activeCommands.TryGetValue((connectionId, id), out handle);
        }

        if (handle is null)
        {
            return false;
        }

        try
        {
            handle.Cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            await handle.Done.Task.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        catch (OperationCanceledException)
        {
        }

        return true;
    }

    internal async Task CancelAllCommandsForConnectionAsync(string connectionId)
    {
        List<ActiveCommandHandle> handles;
        lock (_lock)
        {
            handles = _activeCommands
                .Where(pair => string.Equals(pair.Key.ConnectionId, connectionId, StringComparison.Ordinal))
                .Select(pair => pair.Value)
                .ToList();
        }

        if (handles.Count == 0)
        {
            return;
        }

        foreach (var handle in handles)
        {
            try
            {
                handle.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        try
        {
            await Task.WhenAll(handles.Select(h => h.Done.Task)).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal void CancelAllActiveCommands()
    {
        ActiveCommandHandle[] handles;
        lock (_lock)
        {
            handles = [.. _activeCommands.Values];
        }

        foreach (var handle in handles)
        {
            try
            {
                handle.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    #endregion

    #region System Info & Calibration

    public (string SerialNumber, string Model, string FirmwareVersion, string HardwareVersion) GetSystemInfo()
    {
        lock (_lock)
        {
            return (_serialNumber, _model, _firmwareVersion, _hardwareVersion);
        }
    }

    public void SetSystemInfo(string model, string serialNumber)
    {
        lock (_lock)
        {
            _model = model;
            _serialNumber = serialNumber;
        }
    }

    public bool GetPowerOnCalibrationEnabled()
    {
        lock (_lock)
        {
            return _powerOnCalibrationEnabled;
        }
    }

    public void SetPowerOnCalibrationEnabled(bool enabled)
    {
        lock (_lock)
        {
            _powerOnCalibrationEnabled = enabled;
        }
    }

    public IReadOnlyList<CalibrationSegment> GetCalibrationParameters()
    {
        lock (_lock)
        {
            return [.. _calibrationSegments];
        }
    }

    public void SetCalibrationParameters(IEnumerable<CalibrationSegment> segments)
    {
        lock (_lock)
        {
            _calibrationSegments = [.. segments];
        }
    }

    public int GetLampChangePoint()
    {
        lock (_lock)
        {
            return _lampChangePointNm;
        }
    }

    public void SetLampChangePoint(int wavelengthNm)
    {
        lock (_lock)
        {
            _lampChangePointNm = wavelengthNm;
        }
    }

    public IReadOnlyList<int> GetFilterChangePoints()
    {
        lock (_lock)
        {
            return [.. _filterChangePointsNm];
        }
    }

    public void SetFilterChangePoints(IEnumerable<int> points)
    {
        lock (_lock)
        {
            _filterChangePointsNm = [.. points];
        }
    }

    #endregion

    #region Motors & Wavelength Conversion (Fixed Unit Math)

    public (int MaxPosition, short OffsetMicrosteps) GetMotorParam(PhoenixMotorType motor)
    {
        lock (_lock)
        {
            return _motorLimits.TryGetValue(motor, out var param) ? param : (10000, (short)0);
        }
    }

    public void SetMotorParam(PhoenixMotorType motor, int maxPosition, short offsetMicrosteps)
    {
        lock (_lock)
        {
            if (!_motorLimits.TryGetValue(motor, out var existing))
            {
                return;
            }

            var resolvedMax = maxPosition == 0 ? existing.MaxPosition : maxPosition;
            _motorLimits[motor] = (resolvedMax, offsetMicrosteps);
        }
    }

    public int GetMotorPosition(PhoenixMotorType motor)
    {
        lock (_lock)
        {
            return _motorPositions.TryGetValue(motor, out var pos) ? pos : 0;
        }
    }

    public IReadOnlyList<int> GetMotorPositionIndices(PhoenixMotorType motor)
    {
        lock (_lock)
        {
            return _motorPositionIndices.TryGetValue(motor, out var list) ? [.. list] : [];
        }
    }

    public void ResetMotor(PhoenixMotorType motor)
    {
        lock (_lock)
        {
            if (!_motorLimits.TryGetValue(motor, out var limit))
            {
                return;
            }

            // Consistent with constructor: home position is OffsetMicrosteps / MicrostepsPerStep (0 nm).
            var homePosition = limit.OffsetMicrosteps / MicrostepsPerStep;
            _motorPositions[motor] = homePosition;
            UpdateWavelengthFromPositionLocked(motor, homePosition);
        }
    }

    public void MoveMotorAbsolute(PhoenixMotorType motor, int targetStep)
    {
        lock (_lock)
        {
            if (!_motorLimits.TryGetValue(motor, out var limit))
            {
                return;
            }

            var clamped = Math.Clamp(targetStep, 0, limit.MaxPosition);
            _motorPositions[motor] = clamped;
            UpdateWavelengthFromPositionLocked(motor, clamped);
        }
    }

    public void MoveMotorRelative(PhoenixMotorType motor, int deltaStep)
    {
        lock (_lock)
        {
            if (!_motorLimits.TryGetValue(motor, out var limit))
            {
                return;
            }

            var current = _motorPositions.GetValueOrDefault(motor);
            var clamped = Math.Clamp(current + deltaStep, 0, limit.MaxPosition);
            _motorPositions[motor] = clamped;
            UpdateWavelengthFromPositionLocked(motor, clamped);
        }
    }

    public void MoveMotorPositionIndex(PhoenixMotorType motor, byte positionIndex)
    {
        lock (_lock)
        {
            if (!_motorPositionIndices.TryGetValue(motor, out var indices) || positionIndex >= indices.Count)
            {
                return;
            }

            if (!_motorLimits.TryGetValue(motor, out var limit))
            {
                return;
            }

            var clamped = Math.Clamp(indices[positionIndex], 0, limit.MaxPosition);
            _motorPositions[motor] = clamped;
            UpdateWavelengthFromPositionLocked(motor, clamped);
        }
    }

    public bool IsFilterInDarkShutterPosition()
    {
        lock (_lock)
        {
            if (!_motorPositionIndices.TryGetValue(PhoenixMotorType.Filter, out var indices)
                || AnalyticalEnergyCurves.DarkFilterPositionIndex >= indices.Count)
            {
                return false;
            }

            var darkStep = indices[AnalyticalEnergyCurves.DarkFilterPositionIndex];
            return _motorPositions.GetValueOrDefault(PhoenixMotorType.Filter) == darkStep;
        }
    }

    public float GetGratingWavelength(PhoenixGratingMotorType gratingMotor)
    {
        lock (_lock)
        {
            return _gratingWavelengths.TryGetValue(gratingMotor, out var wl) ? wl : 0f;
        }
    }

    public float SetGratingWavelength(PhoenixGratingMotorType gratingMotor, float targetWavelengthNm)
    {
        lock (_lock)
        {
            var clampedWl = Math.Max(0f, targetWavelengthNm);
            SetAndSyncGratingWavelengthLocked(gratingMotor, clampedWl);
            UpdatePositionFromWavelengthLocked(gratingMotor, clampedWl);

            if (gratingMotor is PhoenixGratingMotorType.Grating or PhoenixGratingMotorType.All && clampedWl > 0f)
            {
                UpdateFilterFromWavelengthLocked(clampedWl);
            }

            return clampedWl;
        }
    }

    private void SetAndSyncGratingWavelengthLocked(PhoenixGratingMotorType gratingMotor, float wavelengthNm)
    {
        _gratingWavelengths[PhoenixGratingMotorType.All] = wavelengthNm;
        if (gratingMotor == PhoenixGratingMotorType.All)
        {
            _gratingWavelengths[PhoenixGratingMotorType.Grating] = wavelengthNm;
            _gratingWavelengths[PhoenixGratingMotorType.ProGrating] = wavelengthNm;
        }
        else
        {
            _gratingWavelengths[gratingMotor] = wavelengthNm;
        }
    }

    private void UpdatePositionFromWavelengthLocked(PhoenixGratingMotorType gratingMotor, float wavelengthNm)
    {
        if (gratingMotor == PhoenixGratingMotorType.All)
        {
            _motorPositions[PhoenixMotorType.Grating] = WavelengthToStepLocked(wavelengthNm, PhoenixMotorType.Grating);
            _motorPositions[PhoenixMotorType.ProGrating] = WavelengthToStepLocked(wavelengthNm, PhoenixMotorType.ProGrating);
        }
        else
        {
            var motor = gratingMotor == PhoenixGratingMotorType.Grating
                ? PhoenixMotorType.Grating
                : PhoenixMotorType.ProGrating;
            _motorPositions[motor] = WavelengthToStepLocked(wavelengthNm, motor);
        }
    }

    private void UpdateWavelengthFromPositionLocked(PhoenixMotorType motor, int step)
    {
        if (motor is not (PhoenixMotorType.Grating or PhoenixMotorType.ProGrating))
        {
            return;
        }

        var grating = motor == PhoenixMotorType.Grating
            ? PhoenixGratingMotorType.Grating
            : PhoenixGratingMotorType.ProGrating;

        var wavelengthNm = StepToWavelengthLocked(step, motor);
        _gratingWavelengths[grating] = wavelengthNm;
        _gratingWavelengths[PhoenixGratingMotorType.All] = wavelengthNm;
    }

    private void UpdateFilterFromWavelengthLocked(float wavelengthNm)
    {
        if (_filterChangePointsNm.Count == 0)
        {
            return;
        }

        var filterIndex = (byte)(_filterChangePointsNm.Count - 1);
        for (byte i = 0; i < _filterChangePointsNm.Count; i++)
        {
            if (wavelengthNm > _filterChangePointsNm[i])
            {
                filterIndex = i;
                break;
            }
        }

        if (_motorPositionIndices.TryGetValue(PhoenixMotorType.Filter, out var indices)
            && filterIndex < indices.Count)
        {
            _motorPositions[PhoenixMotorType.Filter] = indices[filterIndex];
        }
    }

    private int WavelengthToStepLocked(float wavelengthNm, PhoenixMotorType motor)
    {
        var limit = _motorLimits[motor];
        var factor = GetCalibrationFactorForWavelengthNmLocked(wavelengthNm);
        var step = (int)Math.Round((limit.OffsetMicrosteps / (double)MicrostepsPerStep) + (wavelengthNm / factor));
        return Math.Clamp(step, 0, limit.MaxPosition);
    }

    private float StepToWavelengthLocked(int step, PhoenixMotorType motor)
    {
        var limit = _motorLimits[motor];
        var zeroStep = limit.OffsetMicrosteps / (double)MicrostepsPerStep;
        if (step <= zeroStep)
        {
            return 0f;
        }

        // Fixed-point refinement across multi-segment calibration table using consistent nm units.
        var deltaSteps = step - zeroStep;
        var factor = GetCalibrationFactorForWavelengthNmLocked(0.0);
        var estimatedWl = deltaSteps * factor;
        for (var iter = 0; iter < 3; iter++)
        {
            var nextFactor = GetCalibrationFactorForWavelengthNmLocked(estimatedWl);
            estimatedWl = deltaSteps * nextFactor;
        }

        return (float)Math.Max(0.0, estimatedWl);
    }

    private double GetCalibrationFactorForWavelengthNmLocked(double wavelengthNm)
    {
        // Calibration table stores wavelength bounds in 0.01 nm (centi-nm); convert input nm -> centi-nm.
        var centiNm = wavelengthNm * 100.0;
        for (var i = 0; i < _calibrationSegments.Count; i++)
        {
            var seg = _calibrationSegments[i];
            var min = Math.Min(seg.StartWavelengthCentiNm, seg.EndWavelengthCentiNm);
            var max = Math.Max(seg.StartWavelengthCentiNm, seg.EndWavelengthCentiNm);
            if (centiNm >= min && centiNm <= max && seg.FactorNmPerStep > 0)
            {
                return seg.FactorNmPerStep;
            }
        }

        return _calibrationSegments.Count > 0 && _calibrationSegments[0].FactorNmPerStep > 0
            ? _calibrationSegments[0].FactorNmPerStep
            : 0.047132;
    }

    #endregion

    #region Lamps & Scan Settings

    public void SetLampState(PhoenixLampType lamp, PhoenixSwitchState state)
    {
        lock (_lock)
        {
            if (lamp == PhoenixLampType.All)
            {
                _lampStates[PhoenixLampType.Deuterium] = state;
                _lampStates[PhoenixLampType.Tungsten] = state;
            }
            else if (lamp is PhoenixLampType.Deuterium or PhoenixLampType.Tungsten)
            {
                _lampStates[lamp] = state;
            }
        }
    }

    public byte GetEncodedLampStateBitmask()
    {
        lock (_lock)
        {
            byte mask = 0;
            if (_lampStates.GetValueOrDefault(PhoenixLampType.Deuterium) == PhoenixSwitchState.On)
            {
                mask |= 0x01;
            }

            if (_lampStates.GetValueOrDefault(PhoenixLampType.Tungsten) == PhoenixSwitchState.On)
            {
                mask |= 0x02;
            }

            return mask;
        }
    }

    public PhoenixScanSpeed GetScanSpeed()
    {
        lock (_lock)
        {
            return _scanSpeed;
        }
    }

    public void SetScanSpeed(PhoenixScanSpeed speed)
    {
        lock (_lock)
        {
            _scanSpeed = speed;
        }
    }

    public PhoenixSwitchState GetDarkSignal()
    {
        lock (_lock)
        {
            return _darkSignal;
        }
    }

    public void SetDarkSignal(PhoenixSwitchState state)
    {
        lock (_lock)
        {
            _darkSignal = state;
        }
    }

    public (int SampleDark, int ReferenceDark) GetFastDarkParam()
    {
        lock (_lock)
        {
            return (_sampleDarkParam, _referenceDarkParam);
        }
    }

    public void SetFastDarkParam(int sampleDark, int referenceDark)
    {
        lock (_lock)
        {
            _sampleDarkParam = sampleDark;
            _referenceDarkParam = referenceDark;
        }
    }

    public PhoenixFilterResponseTime GetFilterResponseTime()
    {
        lock (_lock)
        {
            return _filterResponseTime;
        }
    }

    public void SetFilterResponseTime(PhoenixFilterResponseTime responseTime)
    {
        lock (_lock)
        {
            _filterResponseTime = responseTime;
        }
    }

    public PhoenixAutoZeroMode GetAutoZeroMode()
    {
        lock (_lock)
        {
            return _autoZeroMode;
        }
    }

    public void SetAutoZeroMode(PhoenixAutoZeroMode mode)
    {
        lock (_lock)
        {
            _autoZeroMode = mode;
        }
    }

    #endregion

    #region Accessories & Active Sample Selection

    public bool GetAccessoryForceForward(PhoenixAccessoryChannel channel)
    {
        lock (_lock)
        {
            return _accessoryForceForward.GetValueOrDefault(channel);
        }
    }

    public void SetAccessoryForceForward(PhoenixAccessoryChannel channel, bool enabled)
    {
        lock (_lock)
        {
            _accessoryForceForward[channel] = enabled;
        }
    }

    public PhoenixAccessoryType GetAccessoryType()
        => AttachedAccessory == AttachedAccessoryMode.LinearCellChanger
            ? PhoenixAccessoryType.CellChanger8Plus1
            : PhoenixAccessoryType.None;

    public bool IsLinearAccessoryEnabled()
    {
        lock (_lock)
        {
            return AttachedAccessory == AttachedAccessoryMode.LinearCellChanger
                || _accessoryForceForward.GetValueOrDefault(PhoenixAccessoryChannel.Accessory1);
        }
    }

    public (int MaxPosition, int MinPosition, short Offset) GetLinearAccessoryParam()
    {
        lock (_lock)
        {
            return _linearAccessoryParam;
        }
    }

    public void SetLinearAccessoryParam(int maxPosition, int minPosition, short offset)
    {
        lock (_lock)
        {
            _linearAccessoryParam = (maxPosition, minPosition, offset);
        }
    }

    public int GetLinearAccessoryPosition()
    {
        lock (_lock)
        {
            return _linearAccessoryPosition;
        }
    }

    public byte GetActiveCellIndex()
    {
        lock (_lock)
        {
            return _activeCellIndex;
        }
    }

    public IReadOnlyList<int> GetLinearAccessoryPositions()
    {
        lock (_lock)
        {
            return [.. _linearAccessoryPositions];
        }
    }

    public void SetLinearAccessoryPositions(IEnumerable<int> positions)
    {
        lock (_lock)
        {
            _linearAccessoryPositions = [.. positions];
        }
    }

    public void ResetLinearAccessoryMotor()
    {
        lock (_lock)
        {
            _linearAccessoryPosition = _linearAccessoryParam.Offset;
            _activeCellIndex = 0;
        }
    }

    public void MoveLinearAccessoryAbsolute(int step)
    {
        lock (_lock)
        {
            _linearAccessoryPosition = Math.Clamp(step, _linearAccessoryParam.MinPosition, _linearAccessoryParam.MaxPosition);
        }
    }

    public void MoveLinearAccessoryRelative(int delta)
    {
        lock (_lock)
        {
            _linearAccessoryPosition = Math.Clamp(
                _linearAccessoryPosition + delta,
                _linearAccessoryParam.MinPosition,
                _linearAccessoryParam.MaxPosition);
        }
    }

    public bool TryMoveLinearAccessoryPositionIndex(byte positionIndex)
    {
        lock (_lock)
        {
            if (positionIndex >= _linearAccessoryPositions.Count)
            {
                return false;
            }

            _linearAccessoryPosition = Math.Clamp(
                _linearAccessoryPositions[positionIndex],
                _linearAccessoryParam.MinPosition,
                _linearAccessoryParam.MaxPosition);
            _activeCellIndex = positionIndex;
            _activeSampleOverride = null;
            return true;
        }
    }

    public void SetRegisteredSamples(IEnumerable<SampleRegistration> samples)
    {
        lock (_lock)
        {
            _registeredSamples.Clear();
            _registeredSamples.AddRange(samples);
        }
    }

    public void SetActiveSampleFromAutoSampler(string? sampleName)
    {
        lock (_lock)
        {
            _activeSampleOverride = sampleName;
        }
    }

    /// <summary>
    /// Sets or clears (null) the sample spectrum selected by the simulator-only command for the next scan started
    /// on <paramref name="connectionId"/>. The selection is single-use and never affects other connections.
    /// </summary>
    public void SetPendingScanSampleName(string connectionId, string? sampleName)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(sampleName))
            {
                _pendingScanSampleNames.Remove(connectionId);
            }
            else
            {
                _pendingScanSampleNames[connectionId] = sampleName;
            }
        }
    }

    /// <summary>Returns and clears the pending selection so it applies to exactly one scan.</summary>
    public string? TakePendingScanSampleName(string connectionId)
    {
        lock (_lock)
        {
            return _pendingScanSampleNames.Remove(connectionId, out var name) ? name : null;
        }
    }

    /// <summary>Name of the source spectrum used by the most recently started scan, for diagnostics and tests.</summary>
    public string? LastScanSpectrumName
    {
        get
        {
            lock (_lock)
            {
                return _lastScanSpectrumName;
            }
        }
    }

    public void RecordScanSpectrum(string spectrumName)
    {
        lock (_lock)
        {
            _lastScanSpectrumName = spectrumName;
        }
    }

    public string? GetCurrentSampleName()
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(_activeSampleOverride))
            {
                return _activeSampleOverride;
            }

            if (AttachedAccessory == AttachedAccessoryMode.LinearCellChanger)
            {
                var registered = _registeredSamples.FirstOrDefault(s => s.CellNumber == _activeCellIndex);
                if (!string.IsNullOrWhiteSpace(registered.SampleId))
                {
                    return registered.SampleId;
                }

                if (_cellSampleOverrides.TryGetValue(_activeCellIndex, out var configuredSample))
                {
                    return configuredSample;
                }
            }
            else if (_registeredSamples.Count > 0)
            {
                return _registeredSamples[0].SampleId;
            }

            return null;
        }
    }

    #endregion

    #region Optional Cross-Platform Snapshot Persistence

    public void SaveSnapshot(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        StateSnapshot snapshot;
        lock (_lock)
        {
            snapshot = new StateSnapshot
            {
                SerialNumber = _serialNumber,
                Model = _model,
                PowerOnCalibrationEnabled = _powerOnCalibrationEnabled,
                LampChangePointNm = _lampChangePointNm,
                FilterChangePointsNm = [.. _filterChangePointsNm],
                CalibrationSegments = [.. _calibrationSegments],
                ScanSpeed = _scanSpeed,
                DarkSignal = _darkSignal,
                SampleDarkParam = _sampleDarkParam,
                ReferenceDarkParam = _referenceDarkParam,
                FilterResponseTime = _filterResponseTime,
                AutoZeroMode = _autoZeroMode,
                ActiveCellIndex = _activeCellIndex,
                LinearAccessoryPositions = [.. _linearAccessoryPositions],
            };
        }

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(filePath, JsonSerializer.Serialize(snapshot, _jsonOptions));
    }

    public bool LoadSnapshotIfExists(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            return false;
        }

        var json = File.ReadAllText(filePath);
        var snapshot = JsonSerializer.Deserialize<StateSnapshot>(json, _jsonOptions);
        if (snapshot is null)
        {
            return false;
        }

        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(snapshot.SerialNumber))
            {
                _serialNumber = snapshot.SerialNumber;
            }

            if (!string.IsNullOrWhiteSpace(snapshot.Model))
            {
                _model = snapshot.Model;
            }

            _powerOnCalibrationEnabled = snapshot.PowerOnCalibrationEnabled;
            _lampChangePointNm = snapshot.LampChangePointNm;
            if (snapshot.FilterChangePointsNm is { Count: > 0 })
            {
                _filterChangePointsNm = [.. snapshot.FilterChangePointsNm];
            }

            if (snapshot.CalibrationSegments is { Count: > 0 })
            {
                _calibrationSegments = [.. snapshot.CalibrationSegments];
            }

            _scanSpeed = snapshot.ScanSpeed;
            _darkSignal = snapshot.DarkSignal;
            _sampleDarkParam = snapshot.SampleDarkParam;
            _referenceDarkParam = snapshot.ReferenceDarkParam;
            _filterResponseTime = snapshot.FilterResponseTime;
            _autoZeroMode = snapshot.AutoZeroMode;
            _activeCellIndex = snapshot.ActiveCellIndex;
            if (snapshot.LinearAccessoryPositions is { Count: > 0 })
            {
                _linearAccessoryPositions = [.. snapshot.LinearAccessoryPositions];
            }
        }

        return true;
    }

    private sealed class StateSnapshot
    {
        public string SerialNumber { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public bool PowerOnCalibrationEnabled { get; set; }
        public int LampChangePointNm { get; set; }
        public List<int>? FilterChangePointsNm { get; set; }
        public List<CalibrationSegment>? CalibrationSegments { get; set; }
        public PhoenixScanSpeed ScanSpeed { get; set; }
        public PhoenixSwitchState DarkSignal { get; set; }
        public int SampleDarkParam { get; set; }
        public int ReferenceDarkParam { get; set; }
        public PhoenixFilterResponseTime FilterResponseTime { get; set; }
        public PhoenixAutoZeroMode AutoZeroMode { get; set; }
        public byte ActiveCellIndex { get; set; }
        public List<int>? LinearAccessoryPositions { get; set; }
    }

    #endregion
}
