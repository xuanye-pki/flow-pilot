using System.Globalization;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;

namespace FlowPilot.InstrumentSimulator.AutoSampler;

/// <summary>
/// Implements all 16 Legacy AutoSampler ASCII commands with serialized timed execution
/// and optional callback to load the sampled vial's spectrum into a paired Phoenix Mainboard.
/// </summary>
internal sealed class AutoSamplerCommandProcessor : IDisposable
{
    private static readonly HashSet<string> _timedCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONTROL:XMOTOR:INIT",
        "CONTROL:YMOTOR:INIT",
        "CONTROL:ZMOTOR:INIT",
        "CONTROL:XYMOTOR:POSITION",
        "CONTROL:ZMOTOR:POSITION",
        "CONTROL:PUMP:START",
        "CONTROL:PUMP:STOP",
    };

    private readonly AutoSamplerState _state;
    private readonly AutoSamplerOptions _options;
    private readonly SimulatorFaultController _faults;
    private readonly Action<string?>? _onSamplePumped;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public AutoSamplerCommandProcessor(
        AutoSamplerState state,
        AutoSamplerOptions options,
        SimulatorFaultController faults,
        Action<string?>? onSamplePumped = null)
    {
        _state = state;
        _options = options;
        _faults = faults;
        _onSamplePumped = onSamplePumped;
    }

    public async Task<string?> ProcessAsync(string rawCommand, CancellationToken cancellationToken)
    {
        var trimmed = rawCommand.TrimEnd('\r', '\n').Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var commandId = ExtractCommandId(trimmed);
        var fault = _faults.ConsumeAutoSamplerFault(commandId);
        if (fault is not null)
        {
            if (fault.ExtraDelay is { Ticks: > 0 } extraDelay)
            {
                await Task.Delay(extraDelay, _options.TimeProvider, cancellationToken).ConfigureAwait(false);
            }

            if (fault.DropSilently)
            {
                return null;
            }

            if (fault.ErrorResponse is not null)
            {
                return fault.ErrorResponse;
            }
        }

        if (_timedCommands.Contains(commandId))
        {
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_options.TimedOperationDuration > TimeSpan.Zero)
                {
                    await Task.Delay(_options.TimedOperationDuration, _options.TimeProvider, cancellationToken).ConfigureAwait(false);
                }

                return ExecuteCommand(commandId, trimmed);
            }
            finally
            {
                _operationGate.Release();
            }
        }

        return ExecuteCommand(commandId, trimmed);
    }

    private string ExecuteCommand(string commandId, string fullCommand)
    {
        var upper = commandId.ToUpperInvariant();
        return upper switch
        {
            "CONTROL:XMOTOR:INIT" => HandleInitX(),
            "CONTROL:YMOTOR:INIT" => HandleInitY(),
            "CONTROL:ZMOTOR:INIT" => HandleInitZ(),
            "CONTROL:XYZMOTOR:POSITION?" => HandleQueryXyz(),
            "CONTROL:XYMOTOR:POSITION" => HandleSetXy(fullCommand),
            "CONTROL:ZMOTOR:POSITION" => HandleSetZ(fullCommand),
            "CONTROL:PUMP:ENABLE" => HandlePumpEnable(),
            "CONTROL:PUMP:START" => HandlePumpStart(),
            "CONTROL:PUMP:STOP" => HandlePumpStop(),
            "CONTROL:PUMP:MODE" => HandlePumpMode(fullCommand),
            "CONTROL:PUMP:DIRECTION" => HandlePumpDirection(fullCommand),
            "GET" => $"OK: ID.PARTNO={_options.PartNumber}, ID.CONFIG={_options.ConfigRevision}, ID.NAME=AS-90/91 CONTROLLER 93+",
            "SYSTEM:ID?" => _options.ModelName,
            "SYST:STAT?" or "SYSTEM:STATUS?" => "0",
            "SYSTEM:VERSION?" => _options.FirmwareVersion,
            _ => $"ERROR: Unknown command '{commandId}'",
        };
    }

    private string HandleInitX()
    {
        _state.SetX(0);
        return "OK";
    }

    private string HandleInitY()
    {
        _state.SetY(0);
        return "OK";
    }

    private string HandleInitZ()
    {
        _state.SetZ(0);
        return "OK";
    }

    private string HandleQueryXyz()
    {
        var (x, y, z) = _state.GetPosition();
        return $"{x},{y},{z}";
    }

    private string HandleSetXy(string fullCommand)
    {
        var param = ExtractParameter(fullCommand);
        if (param is null)
        {
            return "ERROR: Invalid command format";
        }

        var parts = param.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y))
        {
            _state.SetXY(x, y);
            return "OK";
        }

        return "ERROR: Invalid position";
    }

    private string HandleSetZ(string fullCommand)
    {
        var param = ExtractParameter(fullCommand);
        if (param is null)
        {
            return "ERROR: Invalid command format";
        }

        if (int.TryParse(param, NumberStyles.Integer, CultureInfo.InvariantCulture, out var z))
        {
            _state.SetZ(z);
            return "OK";
        }

        return "ERROR: Invalid position";
    }

    private string HandlePumpEnable()
    {
        _state.SetPumpEnabled(true);
        return "OK";
    }

    private string HandlePumpStart()
    {
        if (!_state.IsPumpEnabled())
        {
            return "ERROR: Pump not enabled";
        }

        _state.SetPumpRunning(true);

        var (x, y, _) = _state.GetPosition();
        if (_options.PositionSamples.TryGetValue((x, y), out var sampleName))
        {
            _onSamplePumped?.Invoke(sampleName);
        }

        return "OK";
    }

    private string HandlePumpStop()
    {
        _state.SetPumpRunning(false);
        return "OK";
    }

    private string HandlePumpMode(string fullCommand)
    {
        var param = ExtractParameter(fullCommand);
        if (param is null)
        {
            return "ERROR: Invalid command format";
        }

        if (int.TryParse(param, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mode))
        {
            _state.SetPumpMode(mode);
            return "OK";
        }

        return "ERROR: Invalid mode";
    }

    private string HandlePumpDirection(string fullCommand)
    {
        var param = ExtractParameter(fullCommand);
        if (param is null)
        {
            return "ERROR: Invalid command format";
        }

        var direction = param.Trim().ToUpperInvariant();
        if (direction is not ("UP" or "DOWN"))
        {
            return "ERROR: Invalid direction (must be UP or DOWN)";
        }

        _state.SetPumpDirection(direction);
        return "OK";
    }

    private static string ExtractCommandId(string command)
    {
        if (command.EndsWith('?'))
        {
            return command;
        }

        var spaceIndex = command.IndexOf(' ');
        return spaceIndex > 0 ? command[..spaceIndex] : command;
    }

    private static string? ExtractParameter(string command)
    {
        var spaceIndex = command.IndexOf(' ');
        return spaceIndex > 0 && spaceIndex < command.Length - 1
            ? command[(spaceIndex + 1)..].Trim()
            : null;
    }

    public void Dispose() => _operationGate.Dispose();
}
