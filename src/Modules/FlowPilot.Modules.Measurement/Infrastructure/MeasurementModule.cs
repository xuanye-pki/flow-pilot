using FlowPilot.Modules.Measurement.Application;
using FlowPilot.Modules.Measurement.Application.Ports;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Measurement.Infrastructure;
using FlowPilot.Modules.Measurement.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowPilot.Modules.Measurement;

public static class MeasurementModule
{
    public static IServiceCollection AddMeasurementModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<AdvancementSignalChannel>();
        services.TryAddSingleton<ISignalDispatcher, ChannelSignalDispatcher>();
        services.TryAddSingleton<IAcquisitionEventPublisher>(NoOpAcquisitionEventPublisher.Instance);
        return services;
    }

    public static IServiceCollection AddMeasurementPersistence(
        this IServiceCollection services,
        MeasurementPersistenceOptions persistenceOptions,
        MeasurementAdvancementOptions? advancementOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(persistenceOptions);
        ArgumentException.ThrowIfNullOrWhiteSpace(persistenceOptions.ConnectionString);

        services.AddMeasurementModule();
        services.TryAddSingleton(persistenceOptions);
        services.TryAddSingleton(advancementOptions ?? new MeasurementAdvancementOptions());
        services.TryAddSingleton<IMeasurementUnitOfWork>(_ =>
            new PostgresMeasurementUnitOfWork(persistenceOptions.ConnectionString));
        services.TryAddSingleton<IMeasurementReadQueries>(_ =>
            new PostgresMeasurementReadQueries(persistenceOptions.ConnectionString));
        services.TryAddSingleton<IMeasurementAcquisitionService, MeasurementAcquisitionService>();
        services.AddHostedService<AcquisitionAdvancementWorker>();
        return services;
    }
}
