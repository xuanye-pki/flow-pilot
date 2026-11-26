using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Server.DeviceHostAdapter;

/// <summary>
/// Registers the Server-side technical adapter bridging Instruments contracts and DeviceHost wire protocol.
/// </summary>
public static class DeviceHostAdapterRegistration
{
    public static IServiceCollection AddServerDeviceHostAdapter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
