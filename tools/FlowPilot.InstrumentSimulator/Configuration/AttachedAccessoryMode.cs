namespace FlowPilot.InstrumentSimulator.Configuration;

/// <summary>
/// Mutually exclusive physical sample-handling accessory attached to a single virtual instrument.
/// Linear Cell Changer and Legacy AutoSampler are never attached simultaneously.
/// </summary>
public enum AttachedAccessoryMode
{
    None = 0,
    LinearCellChanger = 1,
    LegacyAutoSampler = 2,
}

public enum SignalJitterMode
{
    None = 0,
    Relative = 1,
    Absolute = 2,
}
