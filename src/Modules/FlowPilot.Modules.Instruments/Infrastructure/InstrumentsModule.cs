using FlowPilot.Modules.Instruments.Application;
using FlowPilot.Modules.Instruments.Application.Ports;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Infrastructure;
using FlowPilot.Modules.Instruments.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowPilot.Modules.Instruments;

public static class InstrumentsModule
{
    public static IServiceCollection AddInstrumentsModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IInstrumentAutoZeroService>(sp => new InstrumentAutoZeroService(
            sp.GetRequiredService<IDeviceHostGateway>(),
            sp.GetService<IInstrumentRuntimeService>(),
            sp.GetService<InstrumentsPersistenceOptions>()));
        return services;
    }

    public static IServiceCollection AddInstrumentsPersistence(
        this IServiceCollection services,
        InstrumentsPersistenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);

        services.AddInstrumentsModule();
        services.TryAddSingleton(options);
        services.TryAddSingleton<IInstrumentReadQueries>(_ => new PostgresInstrumentReadQueries(options.ConnectionString));
        services.TryAddSingleton<IInstrumentUnitOfWork>(_ => new PostgresInstrumentUnitOfWork(options.ConnectionString));
        services.TryAddSingleton<IInstrumentRuntimeService, InstrumentRuntimeService>();
        services.TryAddSingleton<InstrumentRegistrationService>();
        services.TryAddSingleton<IInstrumentRegistrationService>(sp =>
            sp.GetRequiredService<InstrumentRegistrationService>());
        if (options.UseManagedInstrumentSelection)
        {
            services.TryAddSingleton<IWorkstationInstrumentService, WorkstationInstrumentService>();
        }
        return services;
    }
}
