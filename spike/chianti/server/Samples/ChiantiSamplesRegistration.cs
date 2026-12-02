using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.Samples.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Modules.Samples;

public static class ChiantiSamplesRegistration
{
    public static IServiceCollection AddChiantiSamples(this IServiceCollection services, string connectionString) =>
        services.AddSingleton<IChiantiSamples>(new PostgresChiantiSamples(connectionString));
}
