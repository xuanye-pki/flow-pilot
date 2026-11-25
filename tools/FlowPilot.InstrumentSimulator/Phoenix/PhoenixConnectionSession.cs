using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading.Channels;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;

namespace FlowPilot.InstrumentSimulator.Phoenix;

/// <summary>
/// Per-TCP-connection actor owning an isolated PhoenixFrameDecoder, request deduplication window,
/// outbound Channel (eliminating global head-of-line blocking), and ACK/retransmission tracking.
/// </summary>
internal sealed class PhoenixConnectionSession : IAsyncDisposable
{
    private const int DedupWindowSize = 10;

    private readonly TcpClient _tcpClient;
    private readonly NetworkStream _stream;
    private readonly PhoenixInstrumentOptions _options;
    private readonly SimulatorFaultController _faults;
    private readonly PhoenixFrameDecoder _decoder = new();
    private readonly CancellationTokenSource _sessionCts;
    private readonly Channel<OutboundItem> _outboundChannel;

    private readonly Lock _dedupLock = new();
    private readonly Queue<ushort> _recentRequestSequences = new();

    private readonly ConcurrentDictionary<ushort, TaskCompletionSource> _pendingAcks = new();
    private readonly ConcurrentDictionary<PhoenixCommandId, CancellationTokenSource> _activeCommandTasks = new();
    private readonly Lock _writeLock = new();

    private int _responseSequence;
    private DateTimeOffset _lastActivityUtc;
    private int _disposed;

    public string ConnectionId { get; } = Guid.NewGuid().ToString("N");
    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && _tcpClient.Connected;

    internal sealed record OutboundItem(
        PhoenixFrame Frame,
        bool CorruptCrc,
        TimeSpan? DelayBeforeSend,
        CancellationToken CancellationToken);

    public PhoenixConnectionSession(
        TcpClient tcpClient,
        PhoenixInstrumentOptions options,
        SimulatorFaultController faults,
        CancellationToken serverToken)
    {
        _tcpClient = tcpClient;
        _stream = tcpClient.GetStream();
        _options = options;
        _faults = faults;
        _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        _lastActivityUtc = options.TimeProvider.GetUtcNow();
        _outboundChannel = Channel.CreateUnbounded<OutboundItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public DateTimeOffset LastActivityUtc => _lastActivityUtc;

    public void TouchActivity() => _lastActivityUtc = _options.TimeProvider.GetUtcNow();

    public ushort NextResponseSequence()
    {
        var next = Interlocked.Increment(ref _responseSequence);
        var wrapped = (ushort)(next % ushort.MaxValue);
        return wrapped == 0 ? (ushort)1 : wrapped;
    }

    public bool IsBusy => !_activeCommandTasks.IsEmpty;

    public CancellationTokenSource RegisterActiveCommand(PhoenixCommandId id)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
        _activeCommandTasks[id] = linked;
        return linked;
    }

    public void UnregisterActiveCommand(PhoenixCommandId id, CancellationTokenSource expectedCts)
    {
        if (_activeCommandTasks.TryGetValue(id, out var existing) && ReferenceEquals(existing, expectedCts))
        {
            _activeCommandTasks.TryRemove(id, out _);
        }

        expectedCts.Dispose();
    }

    public bool CancelActiveCommand(PhoenixCommandId id)
    {
        if (_activeCommandTasks.TryRemove(id, out var cts))
        {
            cts.Cancel();
            return true;
        }

        return false;
    }

    public void CancelAllActiveCommands()
    {
        foreach (var key in _activeCommandTasks.Keys.ToList())
        {
            if (_activeCommandTasks.TryRemove(key, out var cts))
            {
                cts.Cancel();
            }
        }
    }

    public void EnqueueResponse(
        PhoenixFrame frame,
        bool corruptCrc = false,
        TimeSpan? delayBeforeSend = null,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _outboundChannel.Writer.TryWrite(new OutboundItem(frame, corruptCrc, delayBeforeSend, cancellationToken));
    }

    public async Task SendControlFrameAsync(PhoenixFrame frame, CancellationToken cancellationToken = default)
    {
        var bytes = PhoenixFrameCodec.Encode(frame);
        await WriteRawBytesAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    public void ForceDisconnect()
    {
        try
        {
            _sessionCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _tcpClient.Close();
        }
        catch
        {
        }
    }

    public async Task RunAsync(Func<PhoenixConnectionSession, PhoenixFrame, FrameInterferenceRule?, CancellationToken, Task> onDataFrameAsync)
    {
        var sendLoopTask = Task.Run(RunOutboundLoopAsync);
        var buffer = new byte[4096];

        try
        {
            while (!_sessionCts.Token.IsCancellationRequested)
            {
                int bytesRead;
                try
                {
                    bytesRead = await _stream.ReadAsync(buffer, _sessionCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                if (bytesRead == 0)
                {
                    break;
                }

                TouchActivity();
                _decoder.Append(buffer.AsSpan(0, bytesRead));

                while (_decoder.TryReadFrame(out var frame, out _))
                {
                    await HandleDecodedFrameAsync(frame, onDataFrameAsync).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _outboundChannel.Writer.TryComplete();
            CancelAllActiveCommands();
            CancelAllPendingAcks();
            try
            {
                await sendLoopTask.ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private async Task HandleDecodedFrameAsync(
        PhoenixFrame frame,
        Func<PhoenixConnectionSession, PhoenixFrame, FrameInterferenceRule?, CancellationToken, Task> onDataFrameAsync)
    {
        switch (frame.MessageType)
        {
            case PhoenixMessageType.Ack:
                if (_pendingAcks.TryRemove(frame.SequenceNumber, out var tcs))
                {
                    tcs.TrySetResult();
                }

                TouchActivity();
                break;

            case PhoenixMessageType.Nack:
                break;

            case PhoenixMessageType.Unknown:
                var nack = PhoenixFrame.CreateNack(
                    frame.Destination,
                    frame.Source,
                    frame.SequenceNumber,
                    PhoenixAckCode.DestUnreachable);
                await SendControlFrameAsync(nack, _sessionCts.Token).ConfigureAwait(false);
                break;

            case PhoenixMessageType.Data when frame.Command is not null:
                var interference = _faults.ConsumeFrameInterference(frame.Command.Id);
                if (interference?.ReturnNack == true)
                {
                    var injectedNack = PhoenixFrame.CreateNack(
                        frame.Destination,
                        frame.Source,
                        frame.SequenceNumber,
                        PhoenixAckCode.DestUnreachable);
                    await SendControlFrameAsync(injectedNack, _sessionCts.Token).ConfigureAwait(false);
                    return;
                }

                if (interference?.DropAck != true)
                {
                    var ack = PhoenixFrame.CreateAck(frame.Destination, frame.Source, frame.SequenceNumber);
                    await SendControlFrameAsync(ack, _sessionCts.Token).ConfigureAwait(false);
                }

                if (IsDuplicateRequestSequence(frame.SequenceNumber))
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await onDataFrameAsync(this, frame, interference, _sessionCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch
                    {
                    }
                });
                break;
        }
    }

    private bool IsDuplicateRequestSequence(ushort sequence)
    {
        lock (_dedupLock)
        {
            if (_recentRequestSequences.Contains(sequence))
            {
                return true;
            }

            _recentRequestSequences.Enqueue(sequence);
            while (_recentRequestSequences.Count > DedupWindowSize)
            {
                _recentRequestSequences.Dequeue();
            }

            return false;
        }
    }

    private async Task RunOutboundLoopAsync()
    {
        try
        {
            await foreach (var item in _outboundChannel.Reader.ReadAllAsync(_sessionCts.Token).ConfigureAwait(false))
            {
                if (item.CancellationToken.IsCancellationRequested || _sessionCts.Token.IsCancellationRequested)
                {
                    continue;
                }

                if (item.DelayBeforeSend is { Ticks: > 0 } delay)
                {
                    await Task.Delay(delay, _options.TimeProvider, _sessionCts.Token).ConfigureAwait(false);
                }

                await SendDataWithAckRetryAsync(item).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
    }

    private async Task SendDataWithAckRetryAsync(OutboundItem item)
    {
        var bytes = PhoenixFrameCodec.Encode(item.Frame);
        if (item.CorruptCrc && bytes.Length >= 3)
        {
            bytes[^3] ^= 0xFF;
            bytes[^2] ^= 0xFF;
        }

        if (item.Frame.MessageType != PhoenixMessageType.Data)
        {
            await WriteRawBytesAsync(bytes, _sessionCts.Token).ConfigureAwait(false);
            return;
        }

        var seq = item.Frame.SequenceNumber;
        var ackTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingAcks[seq] = ackTcs;

        try
        {
            var deadline = _options.TimeProvider.GetUtcNow() + _options.DataAckTimeout;
            while (!_sessionCts.Token.IsCancellationRequested)
            {
                await WriteRawBytesAsync(bytes, _sessionCts.Token).ConfigureAwait(false);

                // If CRC was intentionally corrupted, do not retry endlessly.
                if (item.CorruptCrc)
                {
                    return;
                }

                if (_options.DataAckTimeout <= TimeSpan.Zero)
                {
                    return;
                }

                var remaining = deadline - _options.TimeProvider.GetUtcNow();
                if (remaining <= TimeSpan.Zero)
                {
                    return;
                }

                var waitSlice = _options.MessageRetryInterval < remaining ? _options.MessageRetryInterval : remaining;
                var delayTask = Task.Delay(waitSlice, _options.TimeProvider, _sessionCts.Token);
                var completed = await Task.WhenAny(ackTcs.Task, delayTask).ConfigureAwait(false);
                if (completed == ackTcs.Task)
                {
                    await ackTcs.Task.ConfigureAwait(false);
                    return;
                }
            }
        }
        finally
        {
            _pendingAcks.TryRemove(seq, out _);
        }
    }

    private Task WriteRawBytesAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        lock (_writeLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || !_tcpClient.Connected)
            {
                return Task.CompletedTask;
            }

            _stream.Write(bytes, 0, bytes.Length);
            return Task.CompletedTask;
        }
    }

    private void CancelAllPendingAcks()
    {
        foreach (var key in _pendingAcks.Keys.ToList())
        {
            if (_pendingAcks.TryRemove(key, out var tcs))
            {
                tcs.TrySetCanceled();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        CancelAllActiveCommands();
        CancelAllPendingAcks();

        try
        {
            _sessionCts.Cancel();
        }
        catch
        {
        }

        try
        {
            _stream.Dispose();
        }
        catch
        {
        }

        try
        {
            _tcpClient.Dispose();
        }
        catch
        {
        }

        _sessionCts.Dispose();
        return ValueTask.CompletedTask;
    }
}
