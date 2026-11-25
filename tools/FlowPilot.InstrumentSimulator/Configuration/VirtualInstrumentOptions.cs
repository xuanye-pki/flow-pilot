using System.Net;

namespace FlowPilot.InstrumentSimulator.Configuration;

public sealed class LinearCellChangerOptions
{
    public string Model { get; set; } = "CellChanger8+1";
    public string SerialNumber { get; set; } = "CC-SIM-0001";
    public string FirmwareVersion { get; set; } = "1.0.0";
    public string HardwareVersion { get; set; } = "1.0.0";
    public IReadOnlyDictionary<byte, string> CellSamples { get; set; } = new Dictionary<byte, string>();
}

public sealed class AutoSamplerOptions
{
    public IPAddress BindAddress { get; set; } = IPAddress.Loopback;
    public int Port { get; set; }
    public string ModelName { get; set; } = "S23Simulator";
    public string FirmwareVersion { get; set; } = "1.0.0";
    public string PartNumber { get; set; } = "B050-7910";
    public string ConfigRevision { get; set; } = "Rev 2.20";
    public TimeSpan TimedOperationDuration { get; set; } = TimeSpan.Zero;
    public IReadOnlyDictionary<(int X, int Y), string> PositionSamples { get; set; } = new Dictionary<(int X, int Y), string>();
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
}

public sealed class PhoenixInstrumentOptions
{
    public IPAddress BindAddress { get; set; } = IPAddress.Loopback;
    public int Port { get; set; }
    public string SerialNumber { get; set; } = "SIM-PHOENIX-0001";
    public string Model { get; set; } = "GA";
    public string FirmwareVersion { get; set; } = "0.4.5.99";
    public string HardwareVersion { get; set; } = "02";

    public AttachedAccessoryMode AttachedAccessory { get; set; } = AttachedAccessoryMode.None;
    public LinearCellChangerOptions LinearCellChanger { get; set; } = new();

    public bool InitialPowerOnCalibrated { get; set; }
    public bool IgnoreScanSpeed { get; set; } = true;
    public SignalJitterMode JitterMode { get; set; } = SignalJitterMode.None;
    public int RandomSeed { get; set; } = 42;

    public TimeSpan SessionIdleTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan DataAckTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan MessageRetryInterval { get; set; } = TimeSpan.FromMilliseconds(200);
    public TimeSpan MoreDataCompletionDelay { get; set; } = TimeSpan.FromMilliseconds(5);

    /// <summary>
    /// Conservative default matching unverified firmware recovery guarantees:
    /// clear socket-scoped passive scan buffers on TCP disconnect unless explicitly toggled for S0 experiments.
    /// </summary>
    public bool ClearPassiveBufferOnDisconnect { get; set; } = true;

    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
}

public sealed class SimulatedWorkstationOptions
{
    public AttachedAccessoryMode AttachedAccessory { get; set; } = AttachedAccessoryMode.None;
    public PhoenixInstrumentOptions Mainboard { get; set; } = new();
    public AutoSamplerOptions? AutoSampler { get; set; }

    public void Validate()
    {
        if (AttachedAccessory == AttachedAccessoryMode.LinearCellChanger && AutoSampler is not null)
        {
            throw new InvalidOperationException(
                "LinearCellChanger and LegacyAutoSampler are mutually exclusive and cannot be configured simultaneously.");
        }

        if (AttachedAccessory == AttachedAccessoryMode.None && AutoSampler is not null)
        {
            throw new InvalidOperationException(
                "AutoSampler options cannot be supplied when AttachedAccessory is None.");
        }
    }
}
