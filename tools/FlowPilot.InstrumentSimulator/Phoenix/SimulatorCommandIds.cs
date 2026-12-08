using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.InstrumentSimulator.Phoenix;

/// <summary>
/// Simulator-only control commands. Command group 0xFE is reserved for the simulator and is never sent to
/// real instruments; these IDs are intentionally kept out of the shared Phoenix protocol library.
/// </summary>
public static class SimulatorCommandIds
{
    /// <summary>
    /// Selects the sample spectrum for the next scan started on the same connection. Payload: UTF-8 sample name
    /// (empty clears the selection). The selection is kept only when a sample spectrum with that name exists and is
    /// consumed by the next wavelength or time scan; otherwise normal accessory/registered sample resolution applies.
    /// Response data: 1 byte, 1 when a sample spectrum with that name exists, otherwise 0.
    /// Rejected with SystemBusy while a scan runs, so the selection applies from the next scan start.
    /// </summary>
    public static readonly PhoenixCommandId SetScanSampleName = new(0xFE, 0x01);

    public const int MaxSampleNameBytes = 255;
}
