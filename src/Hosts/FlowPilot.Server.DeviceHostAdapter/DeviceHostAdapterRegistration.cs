using FlowPilot.DeviceHost.Protocol;
using FlowPilot.Modules.Instruments.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowPilot.Server.DeviceHostAdapter;

/// <summary>
/// Registers the Server-side technical adapter bridging Instruments contracts and DeviceHost wire protocol.
/// </summary>
public static class DeviceHostAdapterRegistration
{
    public static IServiceCollection AddServerDeviceHostAdapter(
        this IServiceCollection services,
        DeviceHostRegistration? preRegisteredHost = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddGrpc(options =>
        {
            options.MaxReceiveMessageSize = DeviceHostProtocolLimits.MaxMessageBytes;
            options.MaxSendMessageSize = DeviceHostProtocolLimits.MaxMessageBytes;
        });

        services.TryAddSingleton<IDeviceHostRegistry>(_ => new SingleRegisteredDeviceHostRegistry(preRegisteredHost));
        services.TryAddSingleton<DeviceHostBridgeCoordinator>();
        services.TryAddSingleton<IDeviceHostGateway>(sp => sp.GetRequiredService<DeviceHostBridgeCoordinator>());
        services.TryAddSingleton<IDeviceHostInstrumentTarget>(sp => sp.GetRequiredService<DeviceHostBridgeCoordinator>());
        return services;
    }

    public static GrpcServiceEndpointConventionBuilder MapDeviceHostGrpcBridge(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.MapGrpcService<DeviceHostGrpcService>();
    }
}
