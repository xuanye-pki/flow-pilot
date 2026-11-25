using System.Net.Sockets;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Safety;
using FlowPilot.S0Probe.Tracing;

namespace FlowPilot.S0Probe.Transport;

public sealed record PhoenixCommandResponse(
    PhoenixResponseType ResponseType,
    byte[] Data,
    PhoenixFrame RawFrame);

public sealed record PhoenixCommandExchange(
    ushort SentSequenceNumber,
    PhoenixFrame? AckFrame,
    PhoenixCommandResponse? Response,
    bool TimedOut,
    bool Disconnected,
    string? ErrorDetail)
{
    public bool Succeeded => Response is not null && !TimedOut && !Disconnected && ErrorDetail is null;
}

public sealed record PhoenixMultiResponseExchange(
    ushort SentSequenceNumber,
    PhoenixFrame? AckFrame,
    IReadOnlyList<PhoenixCommandResponse> Responses,
    bool TimedOut,
    bool Disconnected,
    string? ErrorDetail)
{
    public bool HasAck => AckFrame is { MessageType: PhoenixMessageType.Ack };
    public bool HasMoreData => Responses.Any(r => r.ResponseType == PhoenixResponseType.MoreData);
    public PhoenixCommandResponse? FinalResponse => Responses.Count > 0 ? Responses[^1] : null;
    public bool CompletedWithSuccess => FinalResponse is { ResponseType: PhoenixResponseType.Success } && !TimedOut && !Disconnected && ErrorDetail is null;
}

/// <summary>
/// Cross-platform async TCP session client for PhoenixProtocol with S0 command whitelist enforcement
/// and wire-level .jsonl frame capture.
/// </summary>
public sealed class PhoenixProbeClient : IAsyncDisposable
{
    private readonly ProbeTraceLogger _tracer;
    private readonly PhoenixFrameDecoder _decoder = new();
    private readonly byte[] _readBuffer = new byte[4096];
    private readonly TimeSpan _defaultTimeout;

    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _sequence;
    private bool _disconnectRecorded;

    public string ConnectionLabel { get; }
    public string CurrentWindow { get; set; }
    public bool IsConnected => _client is { Connected: true } && _stream is not null;

    public PhoenixProbeClient(
        ProbeTraceLogger tracer,
        string connectionLabel,
        string initialWindow = "Session",
        TimeSpan? defaultTimeout = null)
    {
        _tracer = tracer ?? throw new ArgumentNullException(nameof(tracer));
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionLabel);
        ConnectionLabel = connectionLabel;
        CurrentWindow = initialWindow;
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(5);
    }

    public async Task ConnectAsync(
        string host,
        int port,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "TCP port must be in 1..65535.");
        }

        if (_client is not null)
        {
            throw new InvalidOperationException("Client is already connected or was previously used.");
        }

        var client = new TcpClient { NoDelay = true };
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout ?? _defaultTimeout);

        try
        {
            await client.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            _tracer.RecordTimeout(CurrentWindow, ConnectionLabel, $"TCP connect to {host}:{port} timed out.");
            throw new TimeoutException($"TCP connect to {host}:{port} timed out.");
        }
        catch (Exception ex)
        {
            client.Dispose();
            _tracer.RecordError(CurrentWindow, ConnectionLabel, $"TCP connect to {host}:{port} failed: {ex.Message}");
            throw;
        }

        _client = client;
        _stream = client.GetStream();
        _disconnectRecorded = false;
        _tracer.RecordConnect(CurrentWindow, ConnectionLabel, $"{host}:{port}");
    }

    public async Task<PhoenixCommandExchange> SendCommandAsync(
        PhoenixCommandId commandId,
        byte[]? arguments = null,
        PhoenixDeviceType destination = PhoenixDeviceType.Mainboard,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        EnforceWhitelistOrLog(commandId, destination);
        var stream = RequireStream();

        var seq = NextSequence();
        var frame = PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            destination,
            seq,
            commandId,
            arguments ?? []);

        await SendFrameCoreAsync(stream, frame, cancellationToken).ConfigureAwait(false);

        var wait = timeout ?? _defaultTimeout;
        var deadline = DateTimeOffset.UtcNow + wait;
        PhoenixFrame? controlFrame = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            var read = await ReadNextFrameAsync(
                stream,
                remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(10),
                cancellationToken).ConfigureAwait(false);

            if (read.TimedOut)
            {
                _tracer.RecordTimeout(CurrentWindow, ConnectionLabel, $"Timed out waiting for response to {S0CommandWhitelist.GetCommandName(commandId)} (seq={seq}).");
                return new PhoenixCommandExchange(seq, controlFrame, null, TimedOut: true, Disconnected: false, ErrorDetail: "Response timed out.");
            }

            if (read.Disconnected)
            {
                RecordDisconnectOnce("remote-closed");
                return new PhoenixCommandExchange(seq, controlFrame, null, TimedOut: false, Disconnected: true, ErrorDetail: read.ErrorDetail ?? "TCP connection closed.");
            }

            if (read.Frame is null)
            {
                return new PhoenixCommandExchange(seq, controlFrame, null, TimedOut: false, Disconnected: false, ErrorDetail: read.ErrorDetail ?? "Unknown read error.");
            }

            var next = read.Frame;
            if (next.MessageType is PhoenixMessageType.Ack or PhoenixMessageType.Nack)
            {
                if (next.SequenceNumber != seq)
                {
                    _tracer.RecordError(
                        CurrentWindow,
                        ConnectionLabel,
                        $"Ignored {next.MessageType} with mismatched sequence {next.SequenceNumber} (expected {seq}).");
                    continue;
                }

                controlFrame = next;
                if (next.MessageType == PhoenixMessageType.Nack)
                {
                    return new PhoenixCommandExchange(seq, controlFrame, null, TimedOut: false, Disconnected: false, ErrorDetail: $"Received NACK ({next.AckCode}).");
                }

                continue;
            }

            if (next.MessageType == PhoenixMessageType.Unknown)
            {
                return new PhoenixCommandExchange(seq, controlFrame, null, TimedOut: false, Disconnected: false, ErrorDetail: read.ParseError ?? "Malformed frame received.");
            }

            if (next.MessageType == PhoenixMessageType.Data && next.Command is not null)
            {
                if (next.Command.Id != commandId)
                {
                    _tracer.RecordError(
                        CurrentWindow,
                        ConnectionLabel,
                        $"Ignored unsolicited Data frame for {S0CommandWhitelist.GetCommandName(next.Command.Id)} while awaiting {S0CommandWhitelist.GetCommandName(commandId)}.");
                    continue;
                }

                return new PhoenixCommandExchange(seq, controlFrame, ParseResponse(next), TimedOut: false, Disconnected: false, ErrorDetail: null);
            }
        }

        _tracer.RecordTimeout(CurrentWindow, ConnectionLabel, $"Timed out waiting for response to {S0CommandWhitelist.GetCommandName(commandId)} (seq={seq}).");
        return new PhoenixCommandExchange(seq, controlFrame, null, TimedOut: true, Disconnected: false, ErrorDetail: "Response timed out.");
    }

    public async Task<ushort> SendCommandWithoutWaitingAsync(
        PhoenixCommandId commandId,
        byte[]? arguments = null,
        PhoenixDeviceType destination = PhoenixDeviceType.Mainboard,
        CancellationToken cancellationToken = default)
    {
        EnforceWhitelistOrLog(commandId, destination);
        var stream = RequireStream();

        var seq = NextSequence();
        var frame = PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            destination,
            seq,
            commandId,
            arguments ?? []);

        await SendFrameCoreAsync(stream, frame, cancellationToken).ConfigureAwait(false);
        return seq;
    }

    public async Task<PhoenixMultiResponseExchange> SendCommandMultiResponseAsync(
        PhoenixCommandId commandId,
        byte[]? arguments = null,
        PhoenixDeviceType destination = PhoenixDeviceType.Mainboard,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        EnforceWhitelistOrLog(commandId, destination);
        var stream = RequireStream();

        var seq = NextSequence();
        var frame = PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            destination,
            seq,
            commandId,
            arguments ?? []);

        await SendFrameCoreAsync(stream, frame, cancellationToken).ConfigureAwait(false);

        var wait = timeout ?? _defaultTimeout;
        var deadline = DateTimeOffset.UtcNow + wait;
        PhoenixFrame? controlFrame = null;
        var responses = new List<PhoenixCommandResponse>();

        while (DateTimeOffset.UtcNow < deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            var read = await ReadNextFrameAsync(
                stream,
                remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(10),
                cancellationToken).ConfigureAwait(false);

            if (read.TimedOut)
            {
                _tracer.RecordTimeout(CurrentWindow, ConnectionLabel, $"Timed out waiting for terminal response to {S0CommandWhitelist.GetCommandName(commandId)} (seq={seq}, receivedResponses={responses.Count}).");
                return new PhoenixMultiResponseExchange(seq, controlFrame, responses, TimedOut: true, Disconnected: false, ErrorDetail: "Response timed out.");
            }

            if (read.Disconnected)
            {
                RecordDisconnectOnce("remote-closed");
                return new PhoenixMultiResponseExchange(seq, controlFrame, responses, TimedOut: false, Disconnected: true, ErrorDetail: read.ErrorDetail ?? "TCP connection closed.");
            }

            if (read.Frame is null)
            {
                return new PhoenixMultiResponseExchange(seq, controlFrame, responses, TimedOut: false, Disconnected: false, ErrorDetail: read.ErrorDetail ?? "Unknown read error.");
            }

            var next = read.Frame;
            if (next.MessageType is PhoenixMessageType.Ack or PhoenixMessageType.Nack)
            {
                if (next.SequenceNumber != seq)
                {
                    _tracer.RecordError(
                        CurrentWindow,
                        ConnectionLabel,
                        $"Ignored {next.MessageType} with mismatched sequence {next.SequenceNumber} (expected {seq}).");
                    continue;
                }

                controlFrame = next;
                if (next.MessageType == PhoenixMessageType.Nack)
                {
                    return new PhoenixMultiResponseExchange(seq, controlFrame, responses, TimedOut: false, Disconnected: false, ErrorDetail: $"Received NACK ({next.AckCode}).");
                }

                continue;
            }

            if (next.MessageType == PhoenixMessageType.Unknown)
            {
                return new PhoenixMultiResponseExchange(seq, controlFrame, responses, TimedOut: false, Disconnected: false, ErrorDetail: read.ParseError ?? "Malformed frame received.");
            }

            if (next.MessageType == PhoenixMessageType.Data && next.Command is not null)
            {
                if (next.Command.Id != commandId)
                {
                    _tracer.RecordError(
                        CurrentWindow,
                        ConnectionLabel,
                        $"Ignored unsolicited Data frame for {S0CommandWhitelist.GetCommandName(next.Command.Id)} while awaiting {S0CommandWhitelist.GetCommandName(commandId)}.");
                    continue;
                }

                var parsed = ParseResponse(next);
                responses.Add(parsed);

                if (parsed.ResponseType != PhoenixResponseType.MoreData)
                {
                    return new PhoenixMultiResponseExchange(seq, controlFrame, responses, TimedOut: false, Disconnected: false, ErrorDetail: null);
                }
            }
        }

        _tracer.RecordTimeout(CurrentWindow, ConnectionLabel, $"Timed out waiting for terminal response to {S0CommandWhitelist.GetCommandName(commandId)} (seq={seq}, receivedResponses={responses.Count}).");
        return new PhoenixMultiResponseExchange(seq, controlFrame, responses, TimedOut: true, Disconnected: false, ErrorDetail: "Response timed out.");
    }

    public Task DisconnectGracefullyAsync(string reason = "graceful")
    {
        CloseTransport(reason, abortive: false);
        return Task.CompletedTask;
    }

    public Task DisconnectAbruptlyAsync(string reason = "abrupt-disconnect")
    {
        CloseTransport(reason, abortive: true);
        return Task.CompletedTask;
    }

    private void EnforceWhitelistOrLog(PhoenixCommandId commandId, PhoenixDeviceType destination)
    {
        try
        {
            S0CommandWhitelist.EnsureAllowed(commandId, destination);
        }
        catch (UnsafeCommandBlockedException ex)
        {
            _tracer.RecordError(CurrentWindow, ConnectionLabel, ex.Message);
            throw;
        }
    }

    private NetworkStream RequireStream()
        => _stream ?? throw new InvalidOperationException("PhoenixProbeClient is not connected.");

    private ushort NextSequence()
    {
        _sequence++;
        if (_sequence == 0)
        {
            _sequence = 1;
        }

        return _sequence;
    }

    private async Task SendFrameCoreAsync(NetworkStream stream, PhoenixFrame frame, CancellationToken cancellationToken)
    {
        var encoded = PhoenixFrameCodec.Encode(frame);
        _tracer.RecordTx(CurrentWindow, ConnectionLabel, frame, encoded);
        await stream.WriteAsync(encoded, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<FrameReadResult> ReadNextFrameAsync(
        NetworkStream stream,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        while (true)
        {
            if (_decoder.TryReadFrame(out var frame, out var rawBytes, out var parseError))
            {
                _tracer.RecordRx(CurrentWindow, ConnectionLabel, frame, rawBytes, parseError);

                if (frame.MessageType == PhoenixMessageType.Data)
                {
                    var ack = PhoenixFrame.CreateAck(frame.Destination, frame.Source, frame.SequenceNumber);
                    await SendFrameCoreAsync(stream, ack, cancellationToken).ConfigureAwait(false);
                }

                return new FrameReadResult(frame, parseError, TimedOut: false, Disconnected: false, ErrorDetail: null);
            }

            int bytesRead;
            try
            {
                bytesRead = await stream.ReadAsync(_readBuffer, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new FrameReadResult(null, null, TimedOut: true, Disconnected: false, ErrorDetail: null);
            }
            catch (IOException ex)
            {
                return new FrameReadResult(null, null, TimedOut: false, Disconnected: true, ErrorDetail: ex.Message);
            }
            catch (SocketException ex)
            {
                return new FrameReadResult(null, null, TimedOut: false, Disconnected: true, ErrorDetail: ex.Message);
            }

            if (bytesRead == 0)
            {
                return new FrameReadResult(null, null, TimedOut: false, Disconnected: true, ErrorDetail: "EOF");
            }

            _decoder.Append(_readBuffer.AsSpan(0, bytesRead));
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

    private void CloseTransport(string reason, bool abortive = false)
    {
        if (_client is null && _stream is null)
        {
            return;
        }

        if (abortive && _client is not null)
        {
            try
            {
                _client.LingerState = new LingerOption(enable: true, seconds: 0);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                _tracer.RecordError(CurrentWindow, ConnectionLabel, $"Socket LingerState error during abrupt disconnect: {ex.Message}");
            }
        }

        try
        {
            _stream?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _tracer.RecordError(CurrentWindow, ConnectionLabel, $"Stream disposal error during disconnect: {ex.Message}");
        }

        try
        {
            _client?.Dispose();
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            _tracer.RecordError(CurrentWindow, ConnectionLabel, $"Socket disposal error during disconnect: {ex.Message}");
        }

        _stream = null;
        _client = null;
        RecordDisconnectOnce(reason);
    }

    private void RecordDisconnectOnce(string reason)
    {
        if (_disconnectRecorded)
        {
            return;
        }

        _disconnectRecorded = true;
        _tracer.RecordDisconnect(CurrentWindow, ConnectionLabel, reason);
    }

    public ValueTask DisposeAsync()
    {
        CloseTransport("disposed");
        return ValueTask.CompletedTask;
    }

    private readonly record struct FrameReadResult(
        PhoenixFrame? Frame,
        string? ParseError,
        bool TimedOut,
        bool Disconnected,
        string? ErrorDetail);
}
