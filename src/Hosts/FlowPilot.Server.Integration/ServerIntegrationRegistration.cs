using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowPilot.Server.Integration;

/// <summary>
/// Registers Server-side cross-module integration adapters implementing consumer ports
/// over Instruments, ScientificData, ScientificProcessing, Measurement, and Workflow public contracts.
/// </summary>
public static class ServerIntegrationRegistration
{
    public static IServiceCollection AddServerIntegration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAcquisitionInstrumentPort, InstrumentAcquisitionPortAdapter>();
        services.TryAddSingleton<IAcquisitionScientificDataPort, ScientificDataAcquisitionPortAdapter>();
        services.TryAddSingleton<IRecordedSpectrumPreviewSource>(sp => new RecordedSpectrumPreviewSourceAdapter(
            sp.GetRequiredService<IMeasurementAcquisitionService>(),
            sp.GetService<IManagedSpectrumStorage>(),
            sp.GetService<ISpSpectrumCodec>()));
        services.TryAddSingleton<IWorkflowCalculationEvidenceReader>(sp => new WorkflowCalculationEvidenceReaderAdapter(
            sp.GetRequiredService<IScientificCalculations>(),
            sp.GetRequiredService<ICalculationEvidenceVerifier>()));
        return services;
    }
}
