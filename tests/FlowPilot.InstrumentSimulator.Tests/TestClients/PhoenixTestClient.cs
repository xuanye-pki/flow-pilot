using System.Net;
using System.Net.Sockets;
using System.Text;
using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.InstrumentSimulator.Tests.TestClients;

internal sealed record PhoenixCommandResponse(
    PhoenixResponseType ResponseType,
    byte[] Data,
    PhoenixFrame RawFrame);

/// <summary>
/// Loopback TCP client implementing the PC/SOM side of the Phoenix framing & ACK protocol for integration tests.
/// </summary>
internal sealed class PhoenixTestClient : IAsyncDisposable
{
    private readonly TcpClient _client = new();
    private readonly PhoenixFrameDecoder _decoder = new();
    private readonly byte[] _readBuffer = new byte[4096];
    private NetworkStream? _stream;
    private ushort _sequence;

    public bool AutoAckDataFrames { get; set; } = true;

    public async Task ConnectAsync(int port, CancellationToken cancellationToken = default)
    {
        await _client.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
        _client.NoDelay = true;
        _stream = _client.GetStream();
    }

    public ushort NextSequence()
    {
        _sequence++;
        if (_sequence == 0)
        {
            _sequence = 1;
        }

        return _sequence;
    }

    public async Task SendRawBytesAsync(byte[] bytes, CancellationToken cancellationToken = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("Client is not connected.");
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SendFragmentedAsync(byte[] bytes, int chunkSize, TimeSpan delayBetweenChunks, CancellationToken cancellationToken = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("Client is not connected.");
        for (var offset = 0; offset < bytes.Length; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, bytes.Length - offset);
            await stream.WriteAsync(bytes.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (delayBetweenChunks > TimeSpan.Zero)
            {
                await Task.Delay(delayBetweenChunks, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<PhoenixFrame?> TryReadNextFrameAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("Client is not connected.");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        while (true)
        {
            if (_decoder.TryReadFrame(out var frame, out _))
            {
                if (AutoAckDataFrames && frame.MessageType == PhoenixMessageType.Data)
                {
                    var ack = PhoenixFrame.CreateAck(frame.Destination, frame.Source, frame.SequenceNumber);
                    await SendRawBytesAsync(PhoenixFrameCodec.Encode(ack), cancellationToken).ConfigureAwait(false);
                }

                return frame;
            }

            int bytesRead;
            try
            {
                bytesRead = await stream.ReadAsync(_readBuffer, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (SocketException)
            {
                return null;
            }

            if (bytesRead == 0)
            {
                return null;
            }

            _decoder.Append(_readBuffer.AsSpan(0, bytesRead));
        }
    }

    public async Task<(PhoenixFrame? ControlFrame, PhoenixCommandResponse? Response)> SendAndReadSingleAsync(
        PhoenixCommandId commandId,
        byte[]? arguments = null,
        PhoenixDeviceType destination = PhoenixDeviceType.Mainboard,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(5);
        var frame = PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            destination,
            NextSequence(),
            commandId,
            arguments ?? []);
        await SendRawBytesAsync(PhoenixFrameCodec.Encode(frame), cancellationToken).ConfigureAwait(false);

        PhoenixFrame? controlFrame = null;
        var deadline = DateTimeOffset.UtcNow + wait;

        while (DateTimeOffset.UtcNow < deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            var next = await TryReadNextFrameAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(10), cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                return (controlFrame, null);
            }

            if (next.MessageType is PhoenixMessageType.Ack or PhoenixMessageType.Nack)
            {
                controlFrame = next;
                if (next.MessageType == PhoenixMessageType.Nack)
                {
                    return (controlFrame, null);
                }

                continue;
            }

            if (next.MessageType == PhoenixMessageType.Unknown)
            {
                return (controlFrame, new PhoenixCommandResponse(PhoenixResponseType.Failure, [], next));
            }

            if (next.MessageType == PhoenixMessageType.Data && next.Command is not null)
            {
                return (controlFrame, ParseResponse(next));
            }
        }

        return (controlFrame, null);
    }

    public async Task<PhoenixCommandResponse> SendCommandAsync(
        PhoenixCommandId commandId,
        byte[]? arguments = null,
        PhoenixDeviceType destination = PhoenixDeviceType.Mainboard,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var (ack, response) = await SendAndReadSingleAsync(commandId, arguments, destination, timeout, cancellationToken).ConfigureAwait(false);
        Assert.NotNull(ack);
        Assert.Equal(PhoenixMessageType.Ack, ack.MessageType);
        Assert.NotNull(response);
        return response;
    }

    public async Task<List<PhoenixCommandResponse>> SendStreamingCommandAsync(
        PhoenixCommandId commandId,
        byte[]? arguments = null,
        PhoenixDeviceType destination = PhoenixDeviceType.Mainboard,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(5);
        var frame = PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            destination,
            NextSequence(),
            commandId,
            arguments ?? []);
        await SendRawBytesAsync(PhoenixFrameCodec.Encode(frame), cancellationToken).ConfigureAwait(false);

        var responses = new List<PhoenixCommandResponse>();
        var deadline = DateTimeOffset.UtcNow + wait;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            var next = await TryReadNextFrameAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(10), cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                break;
            }

            if (next.MessageType == PhoenixMessageType.Ack)
            {
                continue;
            }

            if (next.MessageType == PhoenixMessageType.Data && next.Command is not null)
            {
                var parsed = ParseResponse(next);
                responses.Add(parsed);
                if (parsed.ResponseType != PhoenixResponseType.MoreData)
                {
                    break;
                }
            }
        }

        return responses;
    }

    public async Task<PhoenixResponseType> LoginAsync(string userName = "operator", int authKey = 1234, CancellationToken cancellationToken = default)
    {
        var payload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, authKey, userName);
        var response = await SendCommandAsync(PhoenixCommandIds.UserLogin, payload, cancellationToken: cancellationToken).ConfigureAwait(false);
        return response.ResponseType;
    }

    public async Task<PhoenixResponseType> LogoutAsync(string userName = "operator", int authKey = 1234, CancellationToken cancellationToken = default)
    {
        var payload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Logout, authKey, userName);
        var response = await SendCommandAsync(PhoenixCommandIds.UserLogin, payload, cancellationToken: cancellationToken).ConfigureAwait(false);
        return response.ResponseType;
    }

    public async Task<bool> WaitForDisconnectAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("Client is not connected.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(_readBuffer, cts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return true;
        }
        catch (SocketException)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static PhoenixCommandResponse ParseResponse(PhoenixFrame frame)
    {
        var args = frame.Command!.Arguments.Span;
        if (args.Length == 0)
        {
            return new PhoenixCommandResponse(PhoenixResponseType.Failure, [], frame);
        }

        var responseType = (PhoenixResponseType)args[0];
        var data = args.Length > 1 ? args[1..].ToArray() : [];
        return new PhoenixCommandResponse(responseType, data, frame);
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            _stream?.Dispose();
        }
        catch
        {
        }

        try
        {
            _client.Dispose();
        }
        catch
        {
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Loopback TCP client for the Legacy AutoSampler CR-terminated ASCII protocol.
/// </summary>
internal sealed class AutoSamplerTestClient : IAsyncDisposable
{
    private readonly TcpClient _client = new();
    private readonly StringBuilder _buffer = new();
    private readonly byte[] _readBuffer = new byte[1024];
    private NetworkStream? _stream;

    public async Task ConnectAsync(int port, CancellationToken cancellationToken = default)
    {
        await _client.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
        _client.NoDelay = true;
        _stream = _client.GetStream();
    }

    public async Task<string?> SendCommandAsync(string command, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("AutoSampler client is not connected.");
        var payload = Encoding.ASCII.GetBytes(command.EndsWith('\r') ? command : command + "\r");
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));

        while (true)
        {
            var existing = _buffer.ToString();
            var crIndex = existing.IndexOf('\r');
            if (crIndex >= 0)
            {
                var line = existing[..crIndex];
                _buffer.Remove(0, crIndex + 1);
                return line;
            }

            int bytesRead;
            try
            {
                bytesRead = await stream.ReadAsync(_readBuffer, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            if (bytesRead == 0)
            {
                return null;
            }

            _buffer.Append(Encoding.ASCII.GetString(_readBuffer, 0, bytesRead));
        }
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            _stream?.Dispose();
        }
        catch
        {
        }

        try
        {
            _client.Dispose();
        }
        catch
        {
        }

        return ValueTask.CompletedTask;
    }
}
