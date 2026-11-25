using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;

namespace FlowPilot.InstrumentSimulator.AutoSampler;

/// <summary>
/// Independent virtual Legacy AutoSampler running the CR-terminated (\r) ASCII protocol
/// on its own TCP port with per-connection framing buffers.
/// </summary>
public sealed class AutoSamplerVirtualDevice : IAsyncDisposable
{
    private const byte CarriageReturn = 0x0D;
    private const int MaxLineLength = 1024;

    private readonly AutoSamplerOptions _options;
    private readonly AutoSamplerCommandProcessor _processor;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _serverCts = new();
    private readonly ConcurrentDictionary<string, TcpClient> _clients = new(StringComparer.Ordinal);

    private Task? _acceptLoopTask;
    private int _started;
    private int _disposed;

    public AutoSamplerState State { get; }
    public SimulatorFaultController Faults { get; }
    public IPEndPoint? Endpoint => _listener.LocalEndpoint as IPEndPoint;
    public int Port => Endpoint?.Port ?? 0;

    public AutoSamplerVirtualDevice(
        AutoSamplerOptions? options = null,
        SimulatorFaultController? faults = null,
        Action<string?>? onSamplePumped = null)
    {
        _options = options ?? new AutoSamplerOptions();
        State = new AutoSamplerState();
        Faults = faults ?? new SimulatorFaultController();
        _processor = new AutoSamplerCommandProcessor(State, _options, Faults, onSamplePumped);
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
            var id = Guid.NewGuid().ToString("N");
            _clients[id] = client;
            _ = Task.Run(() => HandleClientAsync(id, client));
        }
    }

    private async Task HandleClientAsync(string clientId, TcpClient client)
    {
        var readBuffer = new byte[1024];
        var lineBuffer = new List<byte>(128);

        try
        {
            await using var stream = client.GetStream();
            while (!_serverCts.Token.IsCancellationRequested)
            {
                int bytesRead;
                try
                {
                    bytesRead = await stream.ReadAsync(readBuffer, _serverCts.Token).ConfigureAwait(false);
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

                for (var i = 0; i < bytesRead; i++)
                {
                    var b = readBuffer[i];
                    if (b == CarriageReturn)
                    {
                        var commandText = Encoding.UTF8.GetString(lineBuffer.ToArray());
                        lineBuffer.Clear();

                        var response = await _processor.ProcessAsync(commandText, _serverCts.Token).ConfigureAwait(false);
                        if (response is not null)
                        {
                            var responseBytes = Encoding.UTF8.GetBytes(response + "\r");
                            await stream.WriteAsync(responseBytes, _serverCts.Token).ConfigureAwait(false);
                        }
                    }
                    else if (lineBuffer.Count < MaxLineLength)
                    {
                        lineBuffer.Add(b);
                    }
                }
            }
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
            client.Dispose();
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

        foreach (var client in _clients.Values)
        {
            try
            {
                client.Close();
            }
            catch
            {
            }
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

        _processor.Dispose();
        _serverCts.Dispose();
    }
}
