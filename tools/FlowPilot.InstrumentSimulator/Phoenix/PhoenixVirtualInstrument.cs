using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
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
    private readonly PhoenixInstrumentOptions _options;
    private readonly PassiveScanSessionStore _passiveStore = new();
    private readonly PhoenixCommandDispatcher _dispatcher;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _serverCts = new();
    private readonly ConcurrentDictionary<string, PhoenixConnectionSession> _sessions = new(StringComparer.Ordinal);

    private Task? _acceptLoopTask;
    private Task? _timeoutLoopTask;
    private int _started;
    private int _disposed;

    public PhoenixInstrumentState State { get; }
    public SimulatorFaultController Faults { get; }
    public ISpectrumSource SpectrumSource { get; }
    public IPEndPoint? Endpoint => _listener.LocalEndpoint as IPEndPoint;
    public int Port => Endpoint?.Port ?? 0;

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
            _sessions[session.ConnectionId] = session;

            _ = Task.Run(async () =>
            {
                try
                {
                    await session.RunAsync(_dispatcher.DispatchAsync).ConfigureAwait(false);
                }
                finally
                {
                    _sessions.TryRemove(session.ConnectionId, out _);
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
