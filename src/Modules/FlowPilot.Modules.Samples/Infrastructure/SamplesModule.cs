using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.Samples.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Modules.Samples;

public static class SamplesModule
{
    public static IServiceCollection AddSamplesModule(this IServiceCollection services) => services;

    public static IServiceCollection AddSamplesPersistence(this IServiceCollection services, string connectionString,
        string analysisSchema = "samples")
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath ??= "samples";
        services.AddSingleton<ISamples>(new PostgresSamples(settings.ConnectionString));
        services.AddSingleton<IAnalysisSampleInputs>(new PostgresAnalysisSampleInputs(settings.ConnectionString, analysisSchema));
        return services;
    }
}
