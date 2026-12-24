using System.Net.Sockets;
using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.DeviceHost.Instrument;

public sealed record PhoenixWireResponse(
    PhoenixResponseType ResponseType,
    byte[] Data,
    PhoenixFrame RawFrame);

public sealed record PhoenixWireExchange(
    ushort SequenceNumber,
    bool HasAck,
    IReadOnlyList<PhoenixWireResponse> Responses,
    bool TimedOut,
    bool Disconnected,
    string? ErrorDetail,
    bool ReceivedNack = false,
    bool CorruptedFrame = false)
{
    public PhoenixWireResponse? FinalResponse => Responses.Count > 0 ? Responses[^1] : null;
    public bool Succeeded =>
        FinalResponse is not null &&
        !TimedOut &&
        !Disconnected &&
        !ReceivedNack &&
        !CorruptedFrame &&
        ErrorDetail is null;
    public bool IsExplicitRejection =>
        !TimedOut &&
        !Disconnected &&
        !CorruptedFrame &&
        (ReceivedNack || (ErrorDetail is null && FinalResponse is { ResponseType: not PhoenixResponseType.Success and not PhoenixResponseType.MoreData }));
}

/// <summary>
/// Single-connection Phoenix TCP wire transport used exclusively by FlowPilot.DeviceHost.
/// </summary>
public sealed class PhoenixTcpTransport : IAsyncDisposable
{
    private readonly PhoenixFrameDecoder _decoder = new();
    private readonly byte[] _readBuffer = new byte[4096];
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _sequence;

    public bool IsConnected => _client is { Connected: true } && _stream is not null;

    public async Task ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be in 1..65535.");
        }

        Close();

        var client = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }

        _client = client;
        _stream = client.GetStream();
    }

    public Task<PhoenixWireExchange> SendSingleResponseAsync(
        PhoenixCommandId commandId,
        byte[]? arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => ExecuteExchangeAsync(commandId, arguments, collectUntilTerminal: false, timeout, cancellationToken);

    public Task<PhoenixWireExchange> SendMultiResponseAsync(
        PhoenixCommandId commandId,
        byte[]? arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => ExecuteExchangeAsync(commandId, arguments, collectUntilTerminal: true, timeout, cancellationToken);

    public void Close()
    {
        try
        {
            _stream?.Dispose();
        }
        catch
        {
            // Ignore close errors.
        }

        try
        {
            _client?.Dispose();
        }
        catch
        {
            // Ignore close errors.
        }

        _stream = null;
        _client = null;
    }

    public ValueTask DisposeAsync()
    {
        Close();
        return ValueTask.CompletedTask;
    }

    private async Task<PhoenixWireExchange> ExecuteExchangeAsync(
        PhoenixCommandId commandId,
        byte[]? arguments,
        bool collectUntilTerminal,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var stream = _stream;
        if (stream is null || _client is not { Connected: true })
        {
            return new PhoenixWireExchange(0, false, [], TimedOut: false, Disconnected: true, ErrorDetail: "Not connected.");
        }

        var seq = ++_sequence;
        var frame = PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            seq,
            commandId,
            arguments ?? []);

        var encoded = PhoenixFrameCodec.Encode(frame);
        try
        {
            await stream.WriteAsync(encoded, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            Close();
            return new PhoenixWireExchange(seq, false, [], TimedOut: false, Disconnected: true, ErrorDetail: ex.Message);
        }

        var deadline = DateTimeOffset.UtcNow + timeout;
        var hasAck = false;
        var responses = new List<PhoenixWireResponse>();

        while (DateTimeOffset.UtcNow < deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            var read = await ReadNextFrameAsync(
                stream,
                remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(10),
                cancellationToken).ConfigureAwait(false);

            if (read.TimedOut)
            {
                return new PhoenixWireExchange(seq, hasAck, responses, TimedOut: true, Disconnected: false, ErrorDetail: "Command timed out.");
            }

            if (read.Disconnected)
            {
                Close();
                return new PhoenixWireExchange(seq, hasAck, responses, TimedOut: false, Disconnected: true, ErrorDetail: read.Error ?? "Remote closed.");
            }

            if (read.Frame is null)
            {
                return new PhoenixWireExchange(
                    seq,
                    hasAck,
                    responses,
                    TimedOut: false,
                    Disconnected: false,
                    ErrorDetail: read.Error ?? "Decode error.",
                    CorruptedFrame: true);
            }

            var next = read.Frame;

            if (next.MessageType == PhoenixMessageType.Ack)
            {
                if (next.SequenceNumber == seq)
                {
                    hasAck = true;
                }

                continue;
            }

            if (next.MessageType == PhoenixMessageType.Nack)
            {
                if (next.SequenceNumber == seq)
                {
                    return new PhoenixWireExchange(
                        seq,
                        false,
                        responses,
                        TimedOut: false,
                        Disconnected: false,
                        ErrorDetail: $"Received NACK ({next.AckCode}).",
                        ReceivedNack: true);
                }

                continue;
            }

            if (next.MessageType == PhoenixMessageType.Data && next.Command is not null)
            {
                if (next.Command.Id != commandId)
                {
                    // Ignore unsolicited frames (e.g. 0xF0/0xF1 occupied notice) unless socket closes.
                    continue;
                }

                // Acknowledge instrument's Data frame per Phoenix protocol.
                var ackFrame = PhoenixFrame.CreateAck(
                    PhoenixDeviceType.PcSom,
                    next.Source,
                    next.SequenceNumber,
                    PhoenixAckCode.Ok);
                try
                {
                    await stream.WriteAsync(PhoenixFrameCodec.Encode(ackFrame), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
                {
                    Close();
                    return new PhoenixWireExchange(seq, hasAck, responses, TimedOut: false, Disconnected: true, ErrorDetail: ex.Message);
                }

                var argsSpan = next.Command.Arguments.Span;
                var respType = argsSpan.Length > 0 ? (PhoenixResponseType)argsSpan[0] : PhoenixResponseType.Failure;
                var data = argsSpan.Length > 1 ? argsSpan[1..].ToArray() : [];
                responses.Add(new PhoenixWireResponse(respType, data, next));

                if (!collectUntilTerminal || respType != PhoenixResponseType.MoreData)
                {
                    return new PhoenixWireExchange(seq, hasAck, responses, TimedOut: false, Disconnected: false, ErrorDetail: null);
                }
            }
        }

        return new PhoenixWireExchange(seq, hasAck, responses, TimedOut: true, Disconnected: false, ErrorDetail: "Command timed out.");
    }

    private async Task<(PhoenixFrame? Frame, bool TimedOut, bool Disconnected, string? Error)> ReadNextFrameAsync(
        NetworkStream stream,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (_decoder.TryReadFrame(out var bufferedFrame, out _, out var bufferedErr))
        {
            return (bufferedFrame, false, false, bufferedErr);
        }

        if (bufferedErr is not null)
        {
            return (null, false, false, bufferedErr);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        while (true)
        {
            int bytesRead;
            try
            {
                bytesRead = await stream.ReadAsync(_readBuffer, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (null, true, false, "Timed out reading Phoenix frame.");
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                return (null, false, true, ex.Message);
            }

            if (bytesRead == 0)
            {
                return (null, false, true, "TCP stream reached EOF.");
            }

            _decoder.Append(_readBuffer.AsSpan(0, bytesRead));
            if (_decoder.TryReadFrame(out var decoded, out _, out var decodeErr))
            {
                return (decoded, false, false, decodeErr);
            }

            if (decodeErr is not null)
            {
                return (null, false, false, decodeErr);
            }
        }
    }
}
