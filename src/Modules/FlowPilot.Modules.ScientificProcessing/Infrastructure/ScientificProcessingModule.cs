using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Modules.ScientificProcessing;

public static class ScientificProcessingModule
{
    public static IServiceCollection AddScientificProcessingModule(this IServiceCollection services)
    {
        return services;
    }

    public static IServiceCollection AddColourIntensityCalculations(this IServiceCollection services, string connectionString)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath ??= "scientific_processing";
        return services.AddSingleton<IColourIntensityCalculations>(new PostgresColourIntensityCalculations(settings.ConnectionString));
    }
}
