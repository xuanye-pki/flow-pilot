using System.Threading.Channels;
using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Modules.Measurement.Infrastructure;

internal sealed class AdvancementSignalChannel
{
    private readonly Channel<string> _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false,
    });

    public ChannelReader<string> Reader => _channel.Reader;

    public ValueTask WriteAsync(string reason, CancellationToken cancellationToken = default)
    {
        _channel.Writer.TryWrite(reason);
        return ValueTask.CompletedTask;
    }
}

internal sealed class ChannelSignalDispatcher(AdvancementSignalChannel channel) : ISignalDispatcher
{
    public ValueTask SignalWorkAvailableAsync(string reason, CancellationToken cancellationToken = default) =>
        channel.WriteAsync(reason, cancellationToken);
}

internal sealed class NoOpAcquisitionEventPublisher : IAcquisitionEventPublisher
{
    public static readonly NoOpAcquisitionEventPublisher Instance = new();

    public ValueTask PublishAcquisitionUpdatedAsync(AcquisitionRecord acquisition, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    public ValueTask PublishSpectrumChunkStagedAsync(
        Guid acquisitionId,
        int startIndex,
        IReadOnlyList<SpectrumPointDto> points,
        int totalReceivedPoints,
        string? yUnit = null,
        CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    public ValueTask PublishSystemStatusChangedAsync(
        string instrumentId,
        string gateState,
        string? reason,
        CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}
