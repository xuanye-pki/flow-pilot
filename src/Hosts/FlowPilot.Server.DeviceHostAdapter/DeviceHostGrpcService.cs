using FlowPilot.DeviceHost.Protocol.V1;
using Grpc.Core;
using Microsoft.Extensions.Hosting;

namespace FlowPilot.Server.DeviceHostAdapter;

/// <summary>
/// ASP.NET Core gRPC service implementing the dual bidirectional streams for DeviceHost.
/// </summary>
public sealed class DeviceHostGrpcService : DeviceHostBridge.DeviceHostBridgeBase
{
    private readonly DeviceHostBridgeCoordinator _coordinator;
    private readonly IHostApplicationLifetime _lifetime;

    public DeviceHostGrpcService(DeviceHostBridgeCoordinator coordinator, IHostApplicationLifetime lifetime)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _lifetime = lifetime ?? throw new ArgumentNullException(nameof(lifetime));
    }

    public override async Task ControlStream(
        IAsyncStreamReader<ControlHostMessage> requestStream,
        IServerStreamWriter<ControlServerMessage> responseStream,
        ServerCallContext context)
    {
        var httpContext = context.GetHttpContext();
        // Long-lived calls must end when shutdown begins, before Kestrel waits for requests to drain.
        using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(
            context.CancellationToken, _lifetime.ApplicationStopping);
        await _coordinator.HandleControlStreamAsync(
            requestStream,
            responseStream,
            connectionId: httpContext.Connection.Id,
            isTls: httpContext.Request.IsHttps,
            clientCertificate: httpContext.Connection.ClientCertificate,
            cancellationToken: streamCts.Token);
    }

    public override async Task RawSpectrumStream(
        IAsyncStreamReader<SpectrumHostMessage> requestStream,
        IServerStreamWriter<SpectrumServerMessage> responseStream,
        ServerCallContext context)
    {
        var httpContext = context.GetHttpContext();
        using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(
            context.CancellationToken, _lifetime.ApplicationStopping);
        await _coordinator.HandleRawSpectrumStreamAsync(
            requestStream,
            responseStream,
            connectionId: httpContext.Connection.Id,
            isTls: httpContext.Request.IsHttps,
            clientCertificate: httpContext.Connection.ClientCertificate,
            cancellationToken: streamCts.Token);
    }
}
