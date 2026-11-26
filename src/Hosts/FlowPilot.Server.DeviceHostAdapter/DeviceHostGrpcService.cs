using FlowPilot.DeviceHost.Protocol.V1;
using Grpc.Core;

namespace FlowPilot.Server.DeviceHostAdapter;

/// <summary>
/// ASP.NET Core gRPC service implementing the dual bidirectional streams for DeviceHost.
/// </summary>
public sealed class DeviceHostGrpcService : DeviceHostBridge.DeviceHostBridgeBase
{
    private readonly DeviceHostBridgeCoordinator _coordinator;

    public DeviceHostGrpcService(DeviceHostBridgeCoordinator coordinator)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
    }

    public override Task ControlStream(
        IAsyncStreamReader<ControlHostMessage> requestStream,
        IServerStreamWriter<ControlServerMessage> responseStream,
        ServerCallContext context)
    {
        var httpContext = context.GetHttpContext();
        return _coordinator.HandleControlStreamAsync(
            requestStream,
            responseStream,
            connectionId: httpContext.Connection.Id,
            isTls: httpContext.Request.IsHttps,
            clientCertificate: httpContext.Connection.ClientCertificate,
            cancellationToken: context.CancellationToken);
    }

    public override Task RawSpectrumStream(
        IAsyncStreamReader<SpectrumHostMessage> requestStream,
        IServerStreamWriter<SpectrumServerMessage> responseStream,
        ServerCallContext context)
    {
        var httpContext = context.GetHttpContext();
        return _coordinator.HandleRawSpectrumStreamAsync(
            requestStream,
            responseStream,
            connectionId: httpContext.Connection.Id,
            isTls: httpContext.Request.IsHttps,
            clientCertificate: httpContext.Connection.ClientCertificate,
            cancellationToken: context.CancellationToken);
    }
}
