using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Spectra;

namespace FlowPilot.InstrumentSimulator.Phoenix;

/// <summary>
/// In-process programmable Phoenix UV/Vis virtual instrument (Mainboard + optional mutually-exclusive Linear Cell Changer).
/// Zero global static state; multiple instances can run concurrently in parallel tests on ephemeral ports.
/// </summary>
public sealed class PhoenixVirtualInstrument : IAsyncDisposable
{
    private static readonly PhoenixCommandId ConnectionOccupiedNoticeCommandId = new(0xF0, 0xF1);

    private readonly PhoenixInstrumentOptions _options;
    private readonly PassiveScanSessionStore _passiveStore = new();
    private readonly PhoenixCommandDispatcher _dispatcher;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _serverCts = new();
    private readonly ConcurrentDictionary<string, PhoenixConnectionSession> _sessions = new(StringComparer.Ordinal);
    private readonly Lock _primarySessionLock = new();
    private PhoenixConnectionSession? _primarySession;

    private Task? _acceptLoopTask;
    private Task? _timeoutLoopTask;
    private int _started;
    private int _disposed;

    public PhoenixInstrumentState State { get; }
    public SimulatorFaultController Faults { get; }
    public ISpectrumSource SpectrumSource { get; }
    public IPEndPoint? Endpoint => _listener.LocalEndpoint as IPEndPoint;
    public int Port => Endpoint?.Port ?? 0;
    public event Action<PhoenixCommandId>? CommandReceived;

    public PhoenixVirtualInstrument(
        PhoenixInstrumentOptions? options = null,
        ISpectrumSource? spectrumSource = null,
        SimulatorFaultController? faults = null)
    {
        _options = options ?? new PhoenixInstrumentOptions();
        State = new PhoenixInstrumentState(_options);
        Faults = faults ?? new SimulatorFaultController();
        SpectrumSource = spectrumSource ?? new InMemorySpectrumSource();
        var synthesizer = new SignalSynthesizer(_options.JitterMode, _options.RandomSeed);

        _dispatcher = new PhoenixCommandDispatcher(
            State,
            _options,
            SpectrumSource,
            synthesizer,
            _passiveStore,
            Faults,
            HandleVirtualReboot);

        _listener = new TcpListener(_options.BindAddress, _options.Port);
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        _listener.Start();
        _acceptLoopTask = Task.Run(RunAcceptLoopAsync);
        if (_options.SessionIdleTimeout > TimeSpan.Zero)
        {
            _timeoutLoopTask = Task.Run(RunIdleTimeoutLoopAsync);
        }
    }

    private async Task RunAcceptLoopAsync()
    {
        while (!_serverCts.Token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_serverCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            client.NoDelay = true;
            var session = new PhoenixConnectionSession(client, _options, Faults, _serverCts.Token);

            PhoenixConnectionSession? occupyingPrimary = null;
            if (_options.EnforceSingleTcpConnectionWithNotice)
            {
                lock (_primarySessionLock)
                {
                    if (_primarySession is { IsConnected: true })
                    {
                        occupyingPrimary = _primarySession;
                    }
                    else
                    {
                        _primarySession = session;
                    }
                }
            }

            if (occupyingPrimary is not null)
            {
                var holderIp = occupyingPrimary.RemoteAddress;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await session.RunAsync((s, _, _, _) =>
                        {
                            var noticePayload = BuildConnectionOccupiedPayload(holderIp);
                            var noticeFrame = PhoenixFrame.CreateData(
                                PhoenixDeviceType.Mainboard,
                                PhoenixDeviceType.PcSom,
                                s.NextResponseSequence(),
                                ConnectionOccupiedNoticeCommandId,
                                noticePayload);
                            s.EnqueueResponse(noticeFrame, disconnectAfterSend: true);
                            return Task.CompletedTask;
                        }).ConfigureAwait(false);
                    }
                    finally
                    {
                        await session.DisposeAsync().ConfigureAwait(false);
                    }
                });
                continue;
            }

            _sessions[session.ConnectionId] = session;

            _ = Task.Run(async () =>
            {
                try
                {
                    await session.RunAsync((connection, frame, interference, ct) =>
                    {
                        CommandReceived?.Invoke(frame.Command!.Id);
                        return _dispatcher.DispatchAsync(connection, frame, interference, ct);
                    }).ConfigureAwait(false);
                }
                finally
                {
                    if (_options.EnforceSingleTcpConnectionWithNotice)
                    {
                        lock (_primarySessionLock)
                        {
                            if (ReferenceEquals(_primarySession, session))
                            {
                                _primarySession = null;
                            }
                        }
                    }

                    _sessions.TryRemove(session.ConnectionId, out _);
                    State.SetPendingScanSampleName(session.ConnectionId, null);
                    await State.CancelAllCommandsForConnectionAsync(session.ConnectionId).ConfigureAwait(false);
                    State.ReleaseControllerIfOwned(session.ConnectionId);
                    _dispatcher.OnSessionDisconnected(session);
                    await session.DisposeAsync().ConfigureAwait(false);
                }
            });
        }
    }

    private async Task RunIdleTimeoutLoopAsync()
    {
        var checkInterval = _options.SessionIdleTimeout < TimeSpan.FromSeconds(1)
            ? _options.SessionIdleTimeout
            : TimeSpan.FromSeconds(1);

        try
        {
            while (!_serverCts.Token.IsCancellationRequested)
            {
                await Task.Delay(checkInterval, _options.TimeProvider, _serverCts.Token).ConfigureAwait(false);
                var now = _options.TimeProvider.GetUtcNow();

                foreach (var session in _sessions.Values)
                {
                    if (now - session.LastActivityUtc > _options.SessionIdleTimeout)
                    {
                        session.ForceDisconnect();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private byte[] BuildConnectionOccupiedPayload(IPAddress holderAddress)
    {
        var ipv4 = holderAddress.IsIPv4MappedToIPv6
            ? holderAddress.MapToIPv4()
            : holderAddress.AddressFamily == AddressFamily.InterNetwork
                ? holderAddress
                : IPAddress.Loopback;
        var ipBytes = ipv4.GetAddressBytes();
        var controller = State.GetActiveController();
        var loginSource = controller is null ? PhoenixLoginSource.Idle : PhoenixLoginSource.PcNet;
        var userBytes = controller is null ? [] : Encoding.UTF8.GetBytes(controller.UserName);

        // Real hardware 0xF0/0xF1 payload: ResponseType.Success (1B) + IPv4 little-endian (4B) + LoginSource (1B) + UserName (UTF-8)
        var payload = new byte[1 + 4 + 1 + userBytes.Length];
        payload[0] = (byte)PhoenixResponseType.Success;
        payload[1] = ipBytes[3];
        payload[2] = ipBytes[2];
        payload[3] = ipBytes[1];
        payload[4] = ipBytes[0];
        payload[5] = (byte)loginSource;
        if (userBytes.Length > 0)
        {
            userBytes.CopyTo(payload, 6);
        }

        return payload;
    }

    private void HandleVirtualReboot()
    {
        _passiveStore.ClearAll();
        State.ResetToInitialDefaults();

        foreach (var session in _sessions.Values)
        {
            session.ForceDisconnect();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _serverCts.CancelAsync().ConfigureAwait(false);

        try
        {
            _listener.Stop();
        }
        catch
        {
        }

        foreach (var session in _sessions.Values)
        {
            session.ForceDisconnect();
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (_timeoutLoopTask is not null)
        {
            try
            {
                await _timeoutLoopTask.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        _serverCts.Dispose();
    }
}
