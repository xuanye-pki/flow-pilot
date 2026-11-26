using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Modules.ScientificData;

public static class ScientificDataModule
{
    public static IServiceCollection AddScientificDataModule(this IServiceCollection services)
    {
        services.AddSingleton<ISpSpectrumCodec, SpSpectrumCodec>();
        return services;
    }
}
