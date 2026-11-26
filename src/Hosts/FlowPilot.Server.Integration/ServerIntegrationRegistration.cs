using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Server.Integration;

/// <summary>
/// Registers Server-side cross-module integration adapters implementing Measurement consumer ports
/// over Instruments and ScientificData public contracts.
/// </summary>
public static class ServerIntegrationRegistration
{
    public static IServiceCollection AddServerIntegration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
