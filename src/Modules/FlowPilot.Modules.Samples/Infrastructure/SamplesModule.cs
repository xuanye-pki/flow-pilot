using Microsoft.Extensions.DependencyInjection;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.Samples.Infrastructure;

namespace FlowPilot.Modules.Samples;

public static class SamplesModule
{
    public static IServiceCollection AddSamplesModule(this IServiceCollection services)
    {
        return services;
    }

    public static IServiceCollection AddChiantiSamples(this IServiceCollection services, string connectionString) =>
        services.AddSingleton<IChiantiSamples>(new PostgresChiantiSamples(connectionString));
}
