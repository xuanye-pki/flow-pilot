using FlowPilot.InstrumentSimulator.AutoSampler;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;

namespace FlowPilot.InstrumentSimulator;

/// <summary>
/// Coordinates a virtual Phoenix Mainboard with at most one mutually exclusive accessory
/// (None, LinearCellChanger, or LegacyAutoSampler).
/// </summary>
public sealed class SimulatedWorkstation : IAsyncDisposable
{
    public AttachedAccessoryMode AttachedAccessory { get; }
    public PhoenixVirtualInstrument Mainboard { get; }
    public AutoSamplerVirtualDevice? AutoSampler { get; }
    public SimulatorFaultController Faults { get; }

    public SimulatedWorkstation(
        SimulatedWorkstationOptions options,
        ISpectrumSource? spectrumSource = null,
        SimulatorFaultController? faults = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        AttachedAccessory = options.AttachedAccessory;
        Faults = faults ?? new SimulatorFaultController();

        options.Mainboard.AttachedAccessory = options.AttachedAccessory;
        Mainboard = new PhoenixVirtualInstrument(options.Mainboard, spectrumSource, Faults);

        if (options.AttachedAccessory == AttachedAccessoryMode.LegacyAutoSampler)
        {
            var autoSamplerOptions = options.AutoSampler ?? new AutoSamplerOptions();
            AutoSampler = new AutoSamplerVirtualDevice(
                autoSamplerOptions,
                Faults,
                onSamplePumped: sampleName => Mainboard.State.SetActiveSampleFromAutoSampler(sampleName));
        }
    }

    public void Start()
    {
        Mainboard.Start();
        AutoSampler?.Start();
    }

    public async ValueTask DisposeAsync()
    {
        if (AutoSampler is not null)
        {
            await AutoSampler.DisposeAsync().ConfigureAwait(false);
        }

        await Mainboard.DisposeAsync().ConfigureAwait(false);
    }
}
