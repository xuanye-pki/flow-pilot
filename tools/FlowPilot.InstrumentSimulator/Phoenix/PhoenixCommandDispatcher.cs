using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Spectra;

namespace FlowPilot.InstrumentSimulator.Phoenix;

/// <summary>
/// Routes Phoenix commands via collision-free (Command, SubCommand) keys across Milestone 1
/// Mainboard (System, Motor, Lamp, Passive/Active Scan, Reset, Accessory, ReadPositionIndex)
/// and Linear Cell Changer (0x80..0x83) command families.
/// </summary>
internal sealed class PhoenixCommandDispatcher
{
    private const int PassiveBackpressureWaitMs = 10;
    private const uint MinTimeScanIntervalMs = 50;
    private const string SharedPassiveBufferKey = "instrument-passive-buffer";
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly PhoenixInstrumentState _state;
    private readonly PhoenixInstrumentOptions _options;
    private readonly ISpectrumSource _spectrumSource;
    private readonly SignalSynthesizer _synthesizer;
    private readonly PassiveScanSessionStore _passiveStore;
    private readonly SimulatorFaultController _faults;
    private readonly Action _onRebootRequested;

    private readonly ConcurrentDictionary<string, List<byte>> _initSampleAccumulators = new(StringComparer.Ordinal);

    public PhoenixCommandDispatcher(
        PhoenixInstrumentState state,
        PhoenixInstrumentOptions options,
        ISpectrumSource spectrumSource,
        SignalSynthesizer synthesizer,
        PassiveScanSessionStore passiveStore,
        SimulatorFaultController faults,
        Action onRebootRequested)
    {
        _state = state;
        _options = options;
        _spectrumSource = spectrumSource;
        _synthesizer = synthesizer;
        _passiveStore = passiveStore;
        _faults = faults;
        _onRebootRequested = onRebootRequested;
    }

    public string GetPassiveSessionKey(PhoenixConnectionSession session)
        => _options.ClearPassiveBufferOnDisconnect ? session.ConnectionId : SharedPassiveBufferKey;

    public void OnSessionDisconnected(PhoenixConnectionSession session)
    {
        _initSampleAccumulators.TryRemove(session.ConnectionId, out _);
        if (_options.ClearPassiveBufferOnDisconnect)
        {
            _passiveStore.Clear(session.ConnectionId);
        }
    }

    public async Task DispatchAsync(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        FrameInterferenceRule? interference,
        CancellationToken cancellationToken)
    {
        var command = requestFrame.Command!;
        var id = command.Id;
        var argsMemory = command.Arguments;

        // Fault injection: disconnect after ACK, silent drop, or forced response code
        var fault = _faults.ConsumeCommandFault(id);
        if (fault is not null)
        {
            if (fault.DisconnectAfterAck)
            {
                session.ForceDisconnect();
                return;
            }

            if (fault.DropSilently)
            {
                return;
            }

            if (fault.OverrideResponse is { } forcedCode)
            {
                SendSingleResponse(session, requestFrame, forcedCode, fault.OverridePayload ?? default, interference);
                return;
            }
        }

        // Linear accessory commands (0x80..0x89) silently drop without Data response when disabled or faulted.
        if (id.IsLinearAccessoryRange)
        {
            if (!_state.IsLinearAccessoryEnabled() || _faults.IsLinearAccessorySilentDropEnabled())
            {
                return;
            }
        }

        // Check login requirement
        if (RequiresLogin(id) && !_state.IsController(session.ConnectionId))
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.NotLogin, default, interference);
            return;
        }

        // Check busy state (instrument-wide)
        if (!SkipsBusyCheck(id) && _state.IsInstrumentBusy)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.SystemBusy, default, interference);
            return;
        }

        // Dispatch by (Command, SubCommand)
        if (id == PhoenixCommandIds.Ping)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetSysInfo)
        {
            var info = _state.GetSystemInfo();
            var payload = PhoenixPayloadCodec.EncodeSystemInfo(
                info.SerialNumber,
                info.Model,
                info.FirmwareVersion,
                info.HardwareVersion);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetSysInfo)
        {
            var parts = Encoding.UTF8.GetString(argsMemory.Span).Split('\n');
            if (parts.Length < 2)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetSystemInfo(parts[1], parts[0]);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetSysState)
        {
            var sysState = _state.IsInstrumentBusy ? PhoenixSystemState.Busy : PhoenixSystemState.Idle;
            var payload = PhoenixPayloadCodec.EncodeSystemState(sysState);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetUserInfo)
        {
            var controller = _state.GetActiveController();
            var payload = controller is null
                ? PhoenixPayloadCodec.EncodeUserInfo(PhoenixLoginSource.Idle, string.Empty)
                : PhoenixPayloadCodec.EncodeUserInfo(PhoenixLoginSource.PcNet, controller.UserName);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.UserLogin)
        {
            HandleUserLogin(session, requestFrame, argsMemory.Span, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetPowerOnCalibrationState)
        {
            byte[] payload = [_state.GetPowerOnCalibrationEnabled() ? (byte)1 : (byte)0];
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetPowerOnCalibrationState)
        {
            if (argsMemory.Length < 1)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetPowerOnCalibrationEnabled(argsMemory.Span[0] != 0);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.ReadCalibrationParameters)
        {
            var payload = PhoenixPayloadCodec.EncodeCalibrationParameters(_state.GetCalibrationParameters());
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.WriteCalibrationParameters)
        {
            if (argsMemory.Length == 0 || argsMemory.Length % 12 != 0)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var segments = PhoenixPayloadCodec.DecodeCalibrationParameters(argsMemory.Span);
            _state.SetCalibrationParameters(segments);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetLampChangePoint)
        {
            var payload = PhoenixPayloadCodec.EncodeInt32(_state.GetLampChangePoint());
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetLampChangePoint)
        {
            if (argsMemory.Length < 4)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetLampChangePoint(BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span));
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.GetFilterChangePoint)
        {
            var payload = PhoenixPayloadCodec.EncodeInt32List(_state.GetFilterChangePoints());
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetFilterChangePoint)
        {
            if (argsMemory.Length == 0 || argsMemory.Length % 4 != 0)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetFilterChangePoints(PhoenixPayloadCodec.DecodeInt32List(argsMemory.Span));
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.ReadPositionIndex)
        {
            if (argsMemory.Length < 1)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var motor = (PhoenixMotorType)argsMemory.Span[0];
            var payload = PhoenixPayloadCodec.EncodeInt32List(_state.GetMotorPositionIndices(motor));
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.LampControl)
        {
            if (argsMemory.Length < 2)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var targetMask = argsMemory.Span[0];
            var opsMask = argsMemory.Span[1];
            if ((targetMask & 0x01) != 0)
            {
                _state.SetLampState(PhoenixLampType.Deuterium, (opsMask & 0x01) != 0 ? PhoenixSwitchState.On : PhoenixSwitchState.Off);
            }

            if ((targetMask & 0x02) != 0)
            {
                _state.SetLampState(PhoenixLampType.Tungsten, (opsMask & 0x02) != 0 ? PhoenixSwitchState.On : PhoenixSwitchState.Off);
            }

            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.GetLampState)
        {
            byte[] payload = [_state.GetEncodedLampStateBitmask()];
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.MotorReset)
        {
            var motor = argsMemory.Length > 0 ? (PhoenixMotorType)argsMemory.Span[0] : PhoenixMotorType.Grating;
            _state.ResetMotor(motor);
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.MotorAbsMove)
        {
            if (argsMemory.Length < 5)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.MoveMotorAbsolute((PhoenixMotorType)argsMemory.Span[0], BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span.Slice(1, 4)));
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.MotorRelMove)
        {
            if (argsMemory.Length < 5)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.MoveMotorRelative((PhoenixMotorType)argsMemory.Span[0], BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span.Slice(1, 4)));
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.SetGratingWavelength)
        {
            if (argsMemory.Length < 5)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var grating = (PhoenixGratingMotorType)argsMemory.Span[0];
            var targetWl = BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span.Slice(1, 4)) / (float)PhoenixPayloadCodec.WavelengthScaleFactor;
            var actualWl = _state.SetGratingWavelength(grating, targetWl);
            var payload = PhoenixPayloadCodec.EncodeSingle(actualWl);
            await SendTwoPhaseResponseAsync(session, requestFrame, payload, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.GetGratingWavelength)
        {
            if (argsMemory.Length < 1)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var wl = _state.GetGratingWavelength((PhoenixGratingMotorType)argsMemory.Span[0]);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, PhoenixPayloadCodec.EncodeSingle(wl), interference);
            return;
        }

        if (id == PhoenixCommandIds.GetMotorCurrentSteps)
        {
            if (argsMemory.Length < 1)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var steps = _state.GetMotorPosition((PhoenixMotorType)argsMemory.Span[0]);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, PhoenixPayloadCodec.EncodeInt32(steps), interference);
            return;
        }

        if (id == PhoenixCommandIds.SetMotorParam)
        {
            if (argsMemory.Length < 7)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var motor = (PhoenixMotorType)argsMemory.Span[0];
            var maxPos = BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span.Slice(1, 4));
            var offset = BinaryPrimitives.ReadInt16LittleEndian(argsMemory.Span.Slice(5, 2));
            _state.SetMotorParam(motor, maxPos, offset);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetMotorParam)
        {
            if (argsMemory.Length < 1)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var (maxPos, offset) = _state.GetMotorParam((PhoenixMotorType)argsMemory.Span[0]);
            var payload = new byte[6];
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0, 4), maxPos);
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(4, 2), offset);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.MovePositionIndex)
        {
            if (argsMemory.Length < 2)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.MoveMotorPositionIndex((PhoenixMotorType)argsMemory.Span[0], argsMemory.Span[1]);
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.MoveSlitsPositionIndex)
        {
            if (argsMemory.Length < 1 || argsMemory.Span[0] >= 5)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.MoveMotorPositionIndex(PhoenixMotorType.EntranceSlit, argsMemory.Span[0]);
            _state.MoveMotorPositionIndex(PhoenixMotorType.ExitSlit, argsMemory.Span[0]);
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.MoveGratingByStep)
        {
            await HandleMoveGratingByStepAsync(session, requestFrame, argsMemory, interference).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.MoveGratingByWavelength)
        {
            await HandleMoveGratingByWavelengthAsync(session, requestFrame, argsMemory, interference).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.SetScanSpeed)
        {
            if (argsMemory.Length < 1 || !Enum.IsDefined((PhoenixScanSpeed)argsMemory.Span[0]))
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetScanSpeed((PhoenixScanSpeed)argsMemory.Span[0]);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetScanSpeed)
        {
            byte[] payload = [(byte)_state.GetScanSpeed()];
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetDarkSignal)
        {
            if (argsMemory.Length < 1 || !Enum.IsDefined((PhoenixSwitchState)argsMemory.Span[0]))
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetDarkSignal((PhoenixSwitchState)argsMemory.Span[0]);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetDarkSignal)
        {
            byte[] payload = [(byte)_state.GetDarkSignal()];
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetFastDarkParam)
        {
            if (argsMemory.Length < 8)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var sampleDark = BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span[..4]);
            var refDark = BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span.Slice(4, 4));
            _state.SetFastDarkParam(sampleDark, refDark);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetFastDarkParam)
        {
            var (sampleDark, refDark) = _state.GetFastDarkParam();
            var payload = PhoenixPayloadCodec.EncodePointPair(sampleDark, refDark);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetFilterResponseTime)
        {
            if (argsMemory.Length < 1 || !Enum.IsDefined((PhoenixFilterResponseTime)argsMemory.Span[0]))
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetFilterResponseTime((PhoenixFilterResponseTime)argsMemory.Span[0]);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetFilterResponseTime)
        {
            byte[] payload = [(byte)_state.GetFilterResponseTime()];
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.ReadPoint || id == PhoenixCommandIds.ReadPointGuest)
        {
            HandleReadPoint(session, requestFrame, interference);
            return;
        }

        if (id == PhoenixCommandIds.ScanActive)
        {
            await HandleActiveScanAsync(session, requestFrame, argsMemory, interference).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.TimeScanActive)
        {
            await HandleActiveTimeScanAsync(session, requestFrame, argsMemory, interference).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.ScanPassive)
        {
            HandlePassiveScanStart(session, requestFrame, argsMemory.Span, interference);
            return;
        }

        if (id == PhoenixCommandIds.ScanPassiveRead)
        {
            HandlePassiveScanRead(session, requestFrame, argsMemory.Span, PassiveScanKind.Wavelength, interference);
            return;
        }

        if (id == PhoenixCommandIds.TimeScanPassive)
        {
            HandleTimeScanPassiveStart(session, requestFrame, argsMemory.Span, interference);
            return;
        }

        if (id == PhoenixCommandIds.TimeScanPassiveRead)
        {
            HandlePassiveScanRead(session, requestFrame, argsMemory.Span, PassiveScanKind.Time, interference);
            return;
        }

        if (id == PhoenixCommandIds.CancelStop)
        {
            if (argsMemory.Length < 2)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            var targetId = new PhoenixCommandId(argsMemory.Span[0], argsMemory.Span[1]);
            await _state.CancelActiveCommandAsync(session.ConnectionId, targetId, cancellationToken).ConfigureAwait(false);
            if (_options.ClearPassiveBufferOnCancelWithCommandNotExecuted
                && (targetId == PhoenixCommandIds.ScanPassive || targetId == PhoenixCommandIds.TimeScanPassive))
            {
                _passiveStore.Clear(GetPassiveSessionKey(session), clearedByCancel: true);
            }

            byte[] echo = [argsMemory.Span[0], argsMemory.Span[1]];
            await SendTwoPhaseResponseAsync(session, requestFrame, echo, includeDataInMoreData: true, interference, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id == PhoenixCommandIds.Reboot)
        {
            // Graceful virtual reboot: acknowledge and respond, then reset in-memory instrument state and disconnect.
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            await Task.Delay(TimeSpan.FromMilliseconds(20), _options.TimeProvider, cancellationToken).ConfigureAwait(false);
            _onRebootRequested();
            return;
        }

        if (id == PhoenixCommandIds.GetAccessoryType)
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(0, 2), (short)_state.GetAccessoryType());
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(2, 2), (short)PhoenixAccessoryType.None);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.ResetAccessory)
        {
            _state.ResetLinearAccessoryMotor();
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetAccessoryForceForward)
        {
            if (argsMemory.Length < 2)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetAccessoryForceForward((PhoenixAccessoryChannel)argsMemory.Span[0], argsMemory.Span[1] != 0);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == PhoenixCommandIds.GetAccessoryForceForward)
        {
            if (argsMemory.Length < 1)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            byte[] payload = [_state.GetAccessoryForceForward((PhoenixAccessoryChannel)argsMemory.Span[0]) ? (byte)1 : (byte)0];
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return;
        }

        if (id == PhoenixCommandIds.InitSample)
        {
            HandleInitSample(session, requestFrame, argsMemory.Span, interference);
            return;
        }

        if (id == PhoenixCommandIds.SetAutoZeroMode)
        {
            if (argsMemory.Length < 1 || !Enum.IsDefined((PhoenixAutoZeroMode)argsMemory.Span[0]))
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return;
            }

            _state.SetAutoZeroMode((PhoenixAutoZeroMode)argsMemory.Span[0]);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        if (id == SimulatorCommandIds.SetScanSampleName)
        {
            HandleSetScanSampleName(session, requestFrame, argsMemory.Span, interference);
            return;
        }

        // Linear Cell Changer commands (0x80..0x83)
        if (await TryHandleLinearAccessoryAsync(session, requestFrame, id, argsMemory, interference, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidCommand, default, interference);
    }

    private async Task<bool> TryHandleLinearAccessoryAsync(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        PhoenixCommandId id,
        ReadOnlyMemory<byte> argsMemory,
        FrameInterferenceRule? interference,
        CancellationToken cancellationToken)
    {
        if (id == PhoenixCommandIds.LinearAccessoryMotorReset)
        {
            _state.ResetLinearAccessoryMotor();
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryMotorAbsMove)
        {
            if (argsMemory.Length < 4)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return true;
            }

            _state.MoveLinearAccessoryAbsolute(BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span));
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryMotorRelMove)
        {
            if (argsMemory.Length < 4)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return true;
            }

            _state.MoveLinearAccessoryRelative(BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span));
            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryMotorSetParam)
        {
            if (argsMemory.Length < 10)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return true;
            }

            var maxPos = BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span[..4]);
            var minPos = BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span.Slice(4, 4));
            var offset = BinaryPrimitives.ReadInt16LittleEndian(argsMemory.Span.Slice(8, 2));
            _state.SetLinearAccessoryParam(maxPos, minPos, offset);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryMotorGetParam)
        {
            var (maxPos, minPos, offset) = _state.GetLinearAccessoryParam();
            var payload = new byte[10];
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0, 4), maxPos);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4, 4), minPos);
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(8, 2), offset);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryPositionMove)
        {
            if (argsMemory.Length < 1 || !_state.TryMoveLinearAccessoryPositionIndex(argsMemory.Span[0]))
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return true;
            }

            await SendTwoPhaseResponseAsync(session, requestFrame, default, includeDataInMoreData: false, interference, cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryGetCurrentStep)
        {
            var payload = PhoenixPayloadCodec.EncodeInt32(_state.GetLinearAccessoryPosition());
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryGetSysInfo)
        {
            var cc = _state.LinearCellChangerOptions;
            var payload = PhoenixPayloadCodec.EncodeSystemInfo(cc.SerialNumber, cc.Model, cc.FirmwareVersion, cc.HardwareVersion);
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryGetState)
        {
            byte[] payload = [(byte)PhoenixSystemState.Idle, 0x00];
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessoryGetPositions)
        {
            var payload = PhoenixPayloadCodec.EncodeInt32List(_state.GetLinearAccessoryPositions());
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
            return true;
        }

        if (id == PhoenixCommandIds.LinearAccessorySetPositions)
        {
            if (argsMemory.Length < 4 || argsMemory.Length % 4 != 0)
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
                return true;
            }

            _state.SetLinearAccessoryPositions(PhoenixPayloadCodec.DecodeInt32List(argsMemory.Span));
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return true;
        }

        return false;
    }

    private void HandleUserLogin(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlySpan<byte> args,
        FrameInterferenceRule? interference)
    {
        if (!PhoenixPayloadCodec.TryDecodeLoginRequest(args, out var loginType, out var authKey, out var userName))
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        var responseType = loginType switch
        {
            PhoenixLoginType.Login => _state.TryLogin(session.ConnectionId, userName, authKey)
                ? PhoenixResponseType.Success
                : PhoenixResponseType.LoginFailed,
            PhoenixLoginType.Logout => _state.TryLogoutWithStatus(session.ConnectionId, userName, authKey),
            _ => PhoenixResponseType.InvalidParameter,
        };

        var disconnectAfterSend = _options.DisconnectOnLogout
            && loginType == PhoenixLoginType.Logout
            && responseType == PhoenixResponseType.Success;

        SendSingleResponse(session, requestFrame, responseType, default, interference, disconnectAfterSend: disconnectAfterSend);
    }

    private void HandleInitSample(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlySpan<byte> args,
        FrameInterferenceRule? interference)
    {
        if (args.Length < 1)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        var isEnd = args[0] != 0;
        var buffer = _initSampleAccumulators.GetOrAdd(session.ConnectionId, _ => []);
        if (args.Length > 1)
        {
            buffer.AddRange(args[1..].ToArray());
        }

        if (!isEnd)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        _initSampleAccumulators.TryRemove(session.ConnectionId, out _);
        if (buffer.Count < 2)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        var cellFlag = (PhoenixCellType)buffer[1];
        var samples = PhoenixPayloadCodec.DecodeInitSamples(cellFlag, buffer.ToArray().AsSpan(2));
        _state.SetRegisteredSamples(samples);
        SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
    }

    private void HandleSetScanSampleName(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlySpan<byte> args,
        FrameInterferenceRule? interference)
    {
        string sampleName;
        try
        {
            sampleName = StrictUtf8.GetString(args).Trim();
        }
        catch (DecoderFallbackException)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        if (args.Length > SimulatorCommandIds.MaxSampleNameBytes || sampleName.Any(char.IsControl))
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        var matched = sampleName.Length > 0 && _spectrumSource.TryGetSpectrum(sampleName, out _);
        // Only a matching name is kept; otherwise the next scan falls back to the normal sample resolution.
        _state.SetPendingScanSampleName(session.ConnectionId, matched ? sampleName : null);
        byte[] payload = [matched ? (byte)1 : (byte)0];
        SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
    }

    private void HandleReadPoint(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        FrameInterferenceRule? interference)
    {
        int sampleAdc;
        int referenceAdc;

        if (_state.IsFilterInDarkShutterPosition())
        {
            (sampleAdc, referenceAdc) = AnalyticalEnergyCurves.GetDarkShutterPoint();
        }
        else
        {
            var spectrum = ResolveActiveSpectrum();
            var wl = _state.GetGratingWavelength(PhoenixGratingMotorType.Grating);
            var (sampleDark, refDark) = _state.GetFastDarkParam();
            (sampleAdc, referenceAdc) = _synthesizer.SampleAtWavelength(
                spectrum,
                wl,
                _state.GetDarkSignal() == PhoenixSwitchState.On,
                sampleDark,
                refDark,
                _state.GetAutoZeroMode());
        }

        var payload = PhoenixPayloadCodec.EncodePointPair(sampleAdc, referenceAdc);
        SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload, interference);
    }

    private async Task HandleMoveGratingByStepAsync(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlyMemory<byte> argsMemory,
        FrameInterferenceRule? interference)
    {
        if (argsMemory.Length < 11)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        var startSteps = BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span.Slice(1, 4));
        var endSteps = BinaryPrimitives.ReadInt32LittleEndian(argsMemory.Span.Slice(5, 4));
        var microstepInterval = BinaryPrimitives.ReadInt16LittleEndian(argsMemory.Span.Slice(9, 2));
        if (microstepInterval == 0)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        if (!_state.TryRegisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, session.SessionToken, out var cts))
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.SystemBusy, default, interference);
            return;
        }

        try
        {
            var (_, offsetMicrosteps) = _state.GetMotorParam(PhoenixMotorType.Grating);
            var points = AnalyticalEnergyCurves.GenerateStepEnergyScan(
                startSteps,
                endSteps,
                microstepInterval,
                offsetMicrosteps,
                _state.GetCalibrationParameters());

            await StreamBatchesAsync(
                session,
                requestFrame,
                points,
                batch => PhoenixPayloadCodec.EncodeStepPoints(batch),
                batchDelay: TimeSpan.Zero,
                interference,
                cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _state.UnregisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, cts);
        }
    }

    private async Task HandleMoveGratingByWavelengthAsync(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlyMemory<byte> argsMemory,
        FrameInterferenceRule? interference)
    {
        if (argsMemory.Length < 11)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        if (!PhoenixPayloadCodec.TryDecodeScanRangeRequestCentiNm(
                argsMemory.Span[1..],
                out var startCenti,
                out var endCenti,
                out var intervalCenti)
            || intervalCenti <= 0)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        if (!_state.TryRegisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, session.SessionToken, out var cts))
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.SystemBusy, default, interference);
            return;
        }

        try
        {
            var points = GenerateActiveWavelengthPoints(
                startCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor,
                endCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor,
                intervalCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor,
                ResolveScanSpectrum(session));
            await StreamBatchesAsync(
                session,
                requestFrame,
                points,
                batch => PhoenixPayloadCodec.EncodeWavelengthPoints(batch),
                batchDelay: TimeSpan.Zero,
                interference,
                cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _state.UnregisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, cts);
        }
    }

    private async Task HandleActiveScanAsync(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlyMemory<byte> argsMemory,
        FrameInterferenceRule? interference)
    {
        if (!PhoenixPayloadCodec.TryDecodeScanRangeRequestCentiNm(
                argsMemory.Span,
                out var startCenti,
                out var endCenti,
                out var intervalCenti)
            || intervalCenti <= 0)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        if (!_state.TryRegisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, session.SessionToken, out var cts))
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.SystemBusy, default, interference);
            return;
        }

        try
        {
            var startWl = startCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor;
            var endWl = endCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor;
            var interval = intervalCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor;
            var points = GenerateActiveWavelengthPoints(startWl, endWl, interval, ResolveScanSpectrum(session));
            var batchDelay = CalculateScanBatchDelay((float)startWl, (float)endWl, points.Count);
            await StreamBatchesAsync(
                session,
                requestFrame,
                points,
                batch => PhoenixPayloadCodec.EncodeWavelengthPoints(batch),
                batchDelay,
                interference,
                cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _state.UnregisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, cts);
        }
    }

    private async Task HandleActiveTimeScanAsync(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlyMemory<byte> argsMemory,
        FrameInterferenceRule? interference)
    {
        uint intervalMs;
        if (argsMemory.Length >= 4)
        {
            intervalMs = BinaryPrimitives.ReadUInt32LittleEndian(argsMemory.Span[..4]);
        }
        else if (argsMemory.Length >= 2)
        {
            intervalMs = BinaryPrimitives.ReadUInt16LittleEndian(argsMemory.Span[..2]);
        }
        else
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        if (intervalMs < MinTimeScanIntervalMs)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        if (!_state.TryRegisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, session.SessionToken, out var cts))
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.SystemBusy, default, interference);
            return;
        }

        try
        {
            var spectrum = ResolveScanSpectrum(session);
            var wl = _state.GetGratingWavelength(PhoenixGratingMotorType.Grating);
            var rawPoints = _synthesizer.GenerateTimeScanPoints(spectrum, intervalMs, wl);
            var (sampleDark, refDark) = _state.GetFastDarkParam();
            var darkOn = _state.GetDarkSignal() == PhoenixSwitchState.On;
            var azMode = _state.GetAutoZeroMode();

            var index = 0;
            while (!cts.Token.IsCancellationRequested)
            {
                var pt = rawPoints[index % rawPoints.Count];
                var (s, r) = _synthesizer.ApplyPostProcessing(pt.SampleAdc, pt.ReferenceAdc, darkOn, sampleDark, refDark, azMode);
                var payload = PhoenixPayloadCodec.EncodePointPair(s, r);
                SendSingleResponse(session, requestFrame, PhoenixResponseType.MoreData, payload, interference, cts.Token);
                index++;

                var delay = _options.IgnoreScanSpeed ? TimeSpan.FromMilliseconds(5) : TimeSpan.FromMilliseconds(intervalMs);
                await Task.Delay(delay, _options.TimeProvider, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _state.UnregisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, cts);
        }
    }

    private void HandlePassiveScanStart(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlySpan<byte> args,
        FrameInterferenceRule? interference)
    {
        if (!PhoenixPayloadCodec.TryDecodeScanRangeRequestCentiNm(
                args,
                out var startCenti,
                out var endCenti,
                out var intervalCenti)
            || intervalCenti <= 0)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        StartGuardedPassiveScan(
            session,
            requestFrame,
            interference,
            PassiveScanKind.Wavelength,
            token =>
            {
                var startWl = startCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor;
                var endWl = endCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor;
                var interval = intervalCenti / (decimal)PhoenixPayloadCodec.WavelengthScaleFactor;
                var points = GenerateActiveWavelengthPoints(startWl, endWl, interval, ResolveScanSpectrum(session));
                var pointDelay = CalculatePassivePointDelay((float)startWl, (float)endWl, points.Count);

                return async (sessionKey, generation) =>
                {
                    for (var i = 0; i < points.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        await _faults.WaitAtPassiveScanPointIfArmedAsync(i, token).ConfigureAwait(false);

                        var pt = points[i];
                        var appended = await AppendWithBackpressureAsync(
                            sessionKey,
                            generation,
                            pt.WavelengthNm,
                            pt.SampleAdc,
                            pt.ReferenceAdc,
                            token).ConfigureAwait(false);
                        if (!appended)
                        {
                            break;
                        }

                        // Keep the simulated monochromator at the last acquired wavelength after scan completion or stop.
                        _state.SetGratingWavelength(PhoenixGratingMotorType.Grating, pt.WavelengthNm);

                        if (pointDelay > TimeSpan.Zero)
                        {
                            await Task.Delay(pointDelay, _options.TimeProvider, token).ConfigureAwait(false);
                        }
                    }
                };
            });
    }

    private void HandleTimeScanPassiveStart(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlySpan<byte> args,
        FrameInterferenceRule? interference)
    {
        if (args.Length < 4)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        var intervalMs = BinaryPrimitives.ReadUInt32LittleEndian(args[..4]);
        if (intervalMs < MinTimeScanIntervalMs)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        StartGuardedPassiveScan(
            session,
            requestFrame,
            interference,
            PassiveScanKind.Time,
            token =>
            {
                var spectrum = ResolveScanSpectrum(session);
                var wl = _state.GetGratingWavelength(PhoenixGratingMotorType.Grating);
                var templatePoints = _synthesizer.GenerateTimeScanPoints(spectrum, intervalMs, wl);
                if (templatePoints.Count == 0)
                {
                    throw new InvalidOperationException("Time-scan spectrum did not produce any sample points.");
                }

                return async (sessionKey, generation) =>
                {
                    var idx = 0;
                    while (!token.IsCancellationRequested)
                    {
                        await _faults.WaitAtPassiveScanPointIfArmedAsync(idx, token).ConfigureAwait(false);

                        var pt = templatePoints[idx % templatePoints.Count];
                        var (sampleDark, refDark) = _state.GetFastDarkParam();
                        var (s, r) = _synthesizer.ApplyPostProcessing(
                            pt.SampleAdc,
                            pt.ReferenceAdc,
                            _state.GetDarkSignal() == PhoenixSwitchState.On,
                            sampleDark,
                            refDark,
                            _state.GetAutoZeroMode());

                        var appended = await AppendWithBackpressureAsync(
                            sessionKey,
                            generation,
                            wavelengthNm: null,
                            s,
                            r,
                            token).ConfigureAwait(false);
                        if (!appended)
                        {
                            break;
                        }

                        idx++;
                        var delay = _options.IgnoreScanSpeed ? TimeSpan.FromMilliseconds(2) : TimeSpan.FromMilliseconds(intervalMs);
                        await Task.Delay(delay, _options.TimeProvider, token).ConfigureAwait(false);
                    }
                };
            });
    }

    private void StartGuardedPassiveScan(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        FrameInterferenceRule? interference,
        PassiveScanKind kind,
        Func<CancellationToken, Func<string, ulong, Task>> prepareWorker)
    {
        if (!_state.TryRegisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, session.SessionToken, out var cts))
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.SystemBusy, default, interference);
            return;
        }

        var sessionKey = GetPassiveSessionKey(session);
        ulong generation = 0;
        var beganSession = false;
        var startedBackgroundTask = false;
        PhoenixResponseType? errorResponse = null;

        try
        {
            var worker = prepareWorker(cts.Token);
            generation = _passiveStore.BeginSession(sessionKey, kind);
            beganSession = true;

            _ = Task.Run(async () =>
            {
                try
                {
                    await worker(sessionKey, generation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    _passiveStore.MarkFillComplete(sessionKey, generation);
                    _state.UnregisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, cts);
                }
            });
            startedBackgroundTask = true;
        }
        catch (InvalidOperationException) when (!startedBackgroundTask)
        {
            errorResponse = PhoenixResponseType.FileFormatMismatch;
        }
        catch (Exception) when (!startedBackgroundTask)
        {
            errorResponse = PhoenixResponseType.Failure;
        }
        finally
        {
            if (!startedBackgroundTask)
            {
                if (beganSession)
                {
                    _passiveStore.MarkFillComplete(sessionKey, generation);
                }

                _state.UnregisterActiveCommand(session.ConnectionId, requestFrame.Command!.Id, cts);
            }
        }

        SendSingleResponse(
            session,
            requestFrame,
            errorResponse ?? PhoenixResponseType.Success,
            default,
            interference);
    }

    private void HandlePassiveScanRead(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlySpan<byte> args,
        PassiveScanKind expectedKind,
        FrameInterferenceRule? interference)
    {
        if (args.Length < 4)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.InvalidParameter, default, interference);
            return;
        }

        if (_faults.ShouldDisconnectBeforePassiveRead())
        {
            session.ForceDisconnect();
            return;
        }

        var startIndex = BinaryPrimitives.ReadUInt32LittleEndian(args[..4]);
        var sessionKey = GetPassiveSessionKey(session);
        var snapshot = _passiveStore.Read(sessionKey, expectedKind, startIndex, PassiveScanSessionStore.MaxPointsPerRead);

        if (snapshot.Outcome == PassiveReadOutcome.NoSession)
        {
            if (_options.ClearPassiveBufferOnCancelWithCommandNotExecuted && _passiveStore.WasClearedByCancel(sessionKey))
            {
                SendSingleResponse(session, requestFrame, PhoenixResponseType.CommandNotExecuted, default, interference);
                return;
            }

            if (_options.ReturnEmptyMoreDataWhenIdlePassiveRead && !_state.IsInstrumentBusy)
            {
                var emptyPayload = expectedKind == PassiveScanKind.Wavelength
                    ? PhoenixPayloadCodec.EncodePassiveScanReadResponse(startIndex, [])
                    : PhoenixPayloadCodec.EncodeTimeScanPassiveReadResponse(startIndex, []);
                SendSingleResponse(session, requestFrame, PhoenixResponseType.MoreData, emptyPayload, interference);
                return;
            }
        }

        var responseType = snapshot.ToResponseType();

        byte[] payload;
        if (expectedKind == PassiveScanKind.Wavelength)
        {
            var mutation = snapshot.IsInvalidParameter
                ? null
                : _faults.ConsumePassiveReadValueMutation(snapshot.StartIndex, snapshot.Points.Count);

            var points = snapshot.IsInvalidParameter
                ? new List<WavelengthPoint>()
                : snapshot.Points.Select(p => new WavelengthPoint(p.WavelengthNm ?? 0f, p.SampleAdc, p.ReferenceAdc)).ToList();

            if (mutation is not null && mutation.PointOffsetInBatch < points.Count)
            {
                var target = points[mutation.PointOffsetInBatch];
                points[mutation.PointOffsetInBatch] = new WavelengthPoint(
                    target.WavelengthNm + mutation.WavelengthDeltaNm,
                    unchecked(target.SampleAdc + mutation.SampleAdcDelta),
                    unchecked(target.ReferenceAdc + mutation.ReferenceAdcDelta));
            }

            payload = PhoenixPayloadCodec.EncodePassiveScanReadResponse(snapshot.StartIndex, points);
        }
        else
        {
            var points = snapshot.IsInvalidParameter
                ? new List<TimePoint>()
                : snapshot.Points.Select(p => new TimePoint(p.SampleAdc, p.ReferenceAdc)).ToList();

            payload = PhoenixPayloadCodec.EncodeTimeScanPassiveReadResponse(snapshot.StartIndex, points);
        }

        SendSingleResponse(session, requestFrame, responseType, payload, interference);
    }

    private async Task<bool> AppendWithBackpressureAsync(
        string sessionKey,
        ulong generation,
        float? wavelengthNm,
        int sampleAdc,
        int referenceAdc,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (_passiveStore.TryAppend(sessionKey, generation, wavelengthNm, sampleAdc, referenceAdc))
            {
                case PassiveAppendOutcome.Accepted:
                    return true;
                case PassiveAppendOutcome.Rejected:
                    return false;
                case PassiveAppendOutcome.BufferFull:
                    await Task.Delay(TimeSpan.FromMilliseconds(PassiveBackpressureWaitMs), _options.TimeProvider, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    private List<WavelengthPoint> GenerateActiveWavelengthPoints(
        decimal startWl,
        decimal endWl,
        decimal interval,
        SourceSpectrum spectrum)
    {
        var (sampleDark, refDark) = _state.GetFastDarkParam();
        return _synthesizer.GenerateWavelengthScan(
            spectrum,
            startWl,
            endWl,
            interval,
            _state.GetDarkSignal() == PhoenixSwitchState.On,
            sampleDark,
            refDark,
            _state.GetAutoZeroMode());
    }

    /// <summary>
    /// Resolves the spectrum for a scan that has been accepted, consuming the connection's single-use
    /// simulator sample selection so later scans and ReadPoint use the normal sample resolution again.
    /// </summary>
    private SourceSpectrum ResolveScanSpectrum(PhoenixConnectionSession session)
    {
        var selected = _state.TakePendingScanSampleName(session.ConnectionId);
        var spectrum = selected is not null && _spectrumSource.TryGetSpectrum(selected, out var sample)
            ? sample
            : ResolveActiveSpectrum();
        _state.RecordScanSpectrum(spectrum.Name);
        return spectrum;
    }

    private SourceSpectrum ResolveActiveSpectrum()
    {
        var sampleName = _state.GetCurrentSampleName();
        if (!string.IsNullOrWhiteSpace(sampleName) && _spectrumSource.TryGetSpectrum(sampleName, out var spectrum))
        {
            return spectrum;
        }

        return _spectrumSource.GetDefaultSpectrum();
    }

    private async Task StreamBatchesAsync<T>(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        List<T> items,
        Func<List<T>, byte[]> encodeBatch,
        TimeSpan batchDelay,
        FrameInterferenceRule? interference,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, default, interference);
            return;
        }

        var maxBatch = PhoenixPayloadCodec.MaxScanBatchPoints;
        var offset = 0;
        while (offset < items.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (batchDelay > TimeSpan.Zero)
            {
                await Task.Delay(batchDelay, _options.TimeProvider, cancellationToken).ConfigureAwait(false);
            }

            var count = Math.Min(maxBatch, items.Count - offset);
            var batch = items.GetRange(offset, count);
            offset += count;
            var isLast = offset >= items.Count;
            var responseType = isLast ? PhoenixResponseType.Success : PhoenixResponseType.MoreData;
            var payload = encodeBatch(batch);

            SendSingleResponse(session, requestFrame, responseType, payload, interference, cancellationToken);
        }
    }

    private void SendSingleResponse(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        PhoenixResponseType responseType,
        ReadOnlySpan<byte> payload,
        FrameInterferenceRule? interference,
        CancellationToken cancellationToken = default,
        bool disconnectAfterSend = false)
    {
        var responseFrame = PhoenixFrame.CreateResponse(
            source: requestFrame.Destination,
            destination: requestFrame.Source,
            sequenceNumber: session.NextResponseSequence(),
            commandId: requestFrame.Command!.Id,
            responseType: responseType,
            responseData: payload);

        session.EnqueueResponse(
            responseFrame,
            corruptCrc: interference?.CorruptResponseCrc == true,
            delayBeforeSend: interference?.ResponseDelay,
            cancellationToken: cancellationToken,
            disconnectAfterSend: disconnectAfterSend);
    }

    private async Task SendTwoPhaseResponseAsync(
        PhoenixConnectionSession session,
        PhoenixFrame requestFrame,
        ReadOnlyMemory<byte> payload,
        bool includeDataInMoreData,
        FrameInterferenceRule? interference,
        CancellationToken cancellationToken)
    {
        var moreDataPayload = includeDataInMoreData ? payload.Span : ReadOnlySpan<byte>.Empty;
        SendSingleResponse(session, requestFrame, PhoenixResponseType.MoreData, moreDataPayload, interference, cancellationToken);

        if (_options.MoreDataCompletionDelay > TimeSpan.Zero)
        {
            await Task.Delay(_options.MoreDataCompletionDelay, _options.TimeProvider, cancellationToken).ConfigureAwait(false);
        }

        SendSingleResponse(session, requestFrame, PhoenixResponseType.Success, payload.Span, interference: null, cancellationToken);
    }

    private TimeSpan CalculateScanBatchDelay(float startWl, float endWl, int totalPoints)
    {
        if (_options.IgnoreScanSpeed || totalPoints <= 0)
        {
            return TimeSpan.Zero;
        }

        var speedNmPerMin = GetSpeedNmPerMinute(_state.GetScanSpeed());
        var totalMinutes = Math.Abs(endWl - startWl) / speedNmPerMin;
        var batchCount = Math.Max(1, (int)Math.Ceiling(totalPoints / (double)PhoenixPayloadCodec.MaxScanBatchPoints));
        var ms = Math.Clamp((totalMinutes * 60_000.0) / batchCount, 1.0, 3000.0);
        return TimeSpan.FromMilliseconds(ms);
    }

    private TimeSpan CalculatePassivePointDelay(float startWl, float endWl, int totalPoints)
    {
        if (_options.IgnoreScanSpeed || totalPoints <= 0)
        {
            return TimeSpan.Zero;
        }

        var speedNmPerMin = GetSpeedNmPerMinute(_state.GetScanSpeed());
        var totalMs = (Math.Abs(endWl - startWl) / speedNmPerMin) * 60_000.0;
        var perPointMs = Math.Max(1.0, totalMs / totalPoints);
        return TimeSpan.FromMilliseconds(perPointMs);
    }

    private static double GetSpeedNmPerMinute(PhoenixScanSpeed speed) => speed switch
    {
        PhoenixScanSpeed.Speed7_5 => 7.5,
        PhoenixScanSpeed.Speed15 => 15.0,
        PhoenixScanSpeed.Speed30 => 30.0,
        PhoenixScanSpeed.Speed60 => 60.0,
        PhoenixScanSpeed.Speed120 => 120.0,
        PhoenixScanSpeed.Speed240 => 240.0,
        PhoenixScanSpeed.Speed300 => 300.0,
        PhoenixScanSpeed.Speed480 => 480.0,
        PhoenixScanSpeed.Speed960 => 960.0,
        PhoenixScanSpeed.Speed1920 => 1920.0,
        PhoenixScanSpeed.Speed2880 => 2880.0,
        _ => 480.0,
    };

    private static bool RequiresLogin(PhoenixCommandId id)
        => id == PhoenixCommandIds.SetSysInfo
        || id == PhoenixCommandIds.SetPowerOnCalibrationState
        || id == PhoenixCommandIds.WriteCalibrationParameters
        || id == PhoenixCommandIds.SetLampChangePoint
        || id == PhoenixCommandIds.SetFilterChangePoint
        || id == PhoenixCommandIds.ReadPositionIndex
        || id == PhoenixCommandIds.LampControl
        || id == PhoenixCommandIds.MotorReset
        || id == PhoenixCommandIds.MotorAbsMove
        || id == PhoenixCommandIds.MotorRelMove
        || id == PhoenixCommandIds.SetGratingWavelength
        || id == PhoenixCommandIds.SetMotorParam
        || id == PhoenixCommandIds.MovePositionIndex
        || id == PhoenixCommandIds.MoveSlitsPositionIndex
        || id == PhoenixCommandIds.MoveGratingByStep
        || id == PhoenixCommandIds.MoveGratingByWavelength
        || id == PhoenixCommandIds.SetScanSpeed
        || id == PhoenixCommandIds.SetDarkSignal
        || id == PhoenixCommandIds.SetFastDarkParam
        || id == PhoenixCommandIds.GetFastDarkParam
        || id == PhoenixCommandIds.SetFilterResponseTime
        || id == PhoenixCommandIds.ReadPoint
        || id == PhoenixCommandIds.ScanActive
        || id == PhoenixCommandIds.TimeScanActive
        || id == PhoenixCommandIds.ScanPassive
        || id == PhoenixCommandIds.ScanPassiveRead
        || id == PhoenixCommandIds.TimeScanPassive
        || id == PhoenixCommandIds.TimeScanPassiveRead
        || id == PhoenixCommandIds.CancelStop
        || id == PhoenixCommandIds.Reboot
        || id == PhoenixCommandIds.SetAccessoryForceForward
        || id == PhoenixCommandIds.GetAccessoryForceForward
        || id == PhoenixCommandIds.InitSample
        || id == SimulatorCommandIds.SetScanSampleName
        || id == PhoenixCommandIds.LinearAccessoryMotorReset
        || id == PhoenixCommandIds.LinearAccessoryMotorAbsMove
        || id == PhoenixCommandIds.LinearAccessoryMotorRelMove
        || id == PhoenixCommandIds.LinearAccessoryMotorSetParam
        || id == PhoenixCommandIds.LinearAccessoryPositionMove
        || id == PhoenixCommandIds.LinearAccessorySetPositions;

    private static bool SkipsBusyCheck(PhoenixCommandId id)
        => id == PhoenixCommandIds.UserLogin
        || id == PhoenixCommandIds.Ping
        || id == PhoenixCommandIds.CancelStop
        || id == PhoenixCommandIds.ScanPassiveRead
        || id == PhoenixCommandIds.TimeScanPassiveRead
        || id == PhoenixCommandIds.GetSysState
        || id == PhoenixCommandIds.GetUserInfo;
}
