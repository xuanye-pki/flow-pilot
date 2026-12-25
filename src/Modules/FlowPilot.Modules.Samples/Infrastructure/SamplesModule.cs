using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.Samples.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Modules.Samples;

public static class SamplesModule
{
    public static IServiceCollection AddSamplesModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }

    public static IServiceCollection AddSamplesPersistence(
        this IServiceCollection services,
        SamplesPersistenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DefaultSchema);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AnalysisSchema);

        services.AddSamplesModule();
        var settings = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        settings.SearchPath ??= options.DefaultSchema;
        services.AddSingleton<ISamples>(new PostgresSamples(settings.ConnectionString));
        services.AddSingleton<IAnalysisSampleInputs>(
            new PostgresAnalysisSampleInputs(settings.ConnectionString, options.AnalysisSchema));
        return services;
    }
}
