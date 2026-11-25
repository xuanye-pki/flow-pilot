using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Modules.Measurement;

public static class MeasurementModule
{
    public static IServiceCollection AddMeasurementModule(this IServiceCollection services)
    {
        return services;
    }
}
