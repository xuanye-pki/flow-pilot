using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Modules.ScientificProcessing;

public static class ScientificProcessingModule
{
    public static IServiceCollection AddScientificProcessingModule(this IServiceCollection services)
    {
        return services;
    }

    public static IServiceCollection AddColourIntensityCalculations(this IServiceCollection services, string connectionString) =>
        services.AddSingleton<IColourIntensityCalculations>(new PostgresColourIntensityCalculations(connectionString));
}
