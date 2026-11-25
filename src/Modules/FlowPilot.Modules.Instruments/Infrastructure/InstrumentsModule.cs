using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Modules.Instruments;

public static class InstrumentsModule
{
    public static IServiceCollection AddInstrumentsModule(this IServiceCollection services)
    {
        return services;
    }
}
