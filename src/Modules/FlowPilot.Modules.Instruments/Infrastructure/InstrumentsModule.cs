using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowPilot.Modules.Instruments;

public static class InstrumentsModule
{
    public static IServiceCollection AddInstrumentsModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IExclusivityLossProvider>(DefaultExclusivityLossProvider.Instance);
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
        services.TryAddSingleton<IInstrumentRuntimeService, PostgresInstrumentRuntimeService>();
        return services;
    }
}
