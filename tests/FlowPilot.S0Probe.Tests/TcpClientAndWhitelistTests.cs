using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Safety;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Tests;

public sealed class TcpClientAndWhitelistTests : IDisposable
{
    private readonly string _tempDir;

    public TcpClientAndWhitelistTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"flowpilot-s0-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    public static TheoryData<PhoenixCommandId> DisallowedCommands => new()
    {
        PhoenixCommandIds.Reboot,
        PhoenixCommandIds.SetSysInfo,
        PhoenixCommandIds.WriteCalibrationParameters,
        PhoenixCommandIds.ScanActive,
        PhoenixCommandIds.TimeScanActive,
        PhoenixCommandIds.LinearAccessoryPositionMove,
        PhoenixCommandIds.LinearAccessoryMotorReset,
        PhoenixCommandIds.ResetAccessory,
        PhoenixCommandIds.LampControl,
    };

    [Theory]
    [MemberData(nameof(DisallowedCommands))]
    public async Task DisallowedCommand_IsRejectedBeforeSocketWrite_ZeroBytesOnWire(PhoenixCommandId disallowedCommand)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var receivedBytes = 0;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var serverClient = await listener.AcceptTcpClientAsync(serverCts.Token);
            using var stream = serverClient.GetStream();
            var buffer = new byte[256];
            try
            {
                while (!serverCts.IsCancellationRequested)
                {
                    var n = await stream.ReadAsync(buffer, serverCts.Token);
                    if (n == 0)
                    {
                        break;
                    }

                    Interlocked.Add(ref receivedBytes, n);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

        var tracePath = Path.Combine(_tempDir, "whitelist-block.jsonl");
        await using (var tracer = new ProbeTraceLogger(tracePath))
        await using (var client = new PhoenixProbeClient(tracer, "conn-1", "SafetyTest"))
        {
            await client.ConnectAsync("127.0.0.1", port);

            var ex = await Assert.ThrowsAsync<UnsafeCommandBlockedException>(() =>
                client.SendCommandAsync(disallowedCommand));
            Assert.Equal(disallowedCommand, ex.CommandId);

            await client.DisconnectGracefullyAsync();
        }

        await serverTask;
        Assert.Equal(0, receivedBytes);

        var lines = await File.ReadAllLinesAsync(tracePath);
        Assert.Contains(lines, line =>
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.GetProperty("eventType").GetString() == "ERROR"
                && doc.RootElement.GetProperty("detail").GetString()!.Contains("whitelist", StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task TcpClient_ConnectsExchangesFramesAndFlushesValidJsonlTrace()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SN-TEST-001",
            Model = "Lambda35Peak-Sim",
            FirmwareVersion = "1.2.3",
            HardwareVersion = "04",
        });
        instrument.Start();
        var port = instrument.Endpoint!.Port;

        var tracePath = Path.Combine(_tempDir, "session.jsonl");
        await using (var tracer = new ProbeTraceLogger(tracePath))
        await using (var client = new PhoenixProbeClient(tracer, "conn-1", "PreFlight"))
        {
            await client.ConnectAsync("127.0.0.1", port);

            var ping = await client.SendCommandAsync(PhoenixCommandIds.Ping);
            Assert.NotNull(ping.AckFrame);
            Assert.Equal(PhoenixMessageType.Ack, ping.AckFrame.MessageType);
            Assert.NotNull(ping.Response);
            Assert.Equal(PhoenixResponseType.Success, ping.Response.ResponseType);

            var sysInfo = await client.SendCommandAsync(PhoenixCommandIds.GetSysInfo);
            Assert.NotNull(sysInfo.Response);
            Assert.Equal(PhoenixResponseType.Success, sysInfo.Response.ResponseType);
            var decoded = PhoenixPayloadCodec.DecodeSystemInfo(sysInfo.Response.Data);
            Assert.Equal("SN-TEST-001", decoded.SerialNumber);
            Assert.Equal("Lambda35Peak-Sim", decoded.Model);

            // Verify trace is already flushed to disk before DisposeAsync
            using var liveTrace = new StreamReader(File.Open(tracePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            Assert.False(string.IsNullOrEmpty(await liveTrace.ReadLineAsync()));

            await client.DisconnectGracefullyAsync();
        }

        var allLines = await File.ReadAllLinesAsync(tracePath);
        Assert.True(allLines.Length >= 6, $"Expected CONNECT + TX/RX frames + DISCONNECT, got {allLines.Length} lines.");

        var eventTypes = new List<string>();
        long previousSeq = 0;
        double previousElapsed = -1;
        var hasTxAck = false;

        foreach (var line in allLines)
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var seq = root.GetProperty("seq").GetInt64();
            Assert.True(seq > previousSeq, "Trace seq must be strictly monotonic.");
            previousSeq = seq;

            var utc = root.GetProperty("utcTimestamp").GetString();
            Assert.True(DateTimeOffset.TryParse(utc, out _));

            var elapsed = root.GetProperty("elapsedMs").GetDouble();
            Assert.True(elapsed >= previousElapsed);
            previousElapsed = elapsed;

            Assert.Equal("PreFlight", root.GetProperty("window").GetString());
            Assert.Equal("conn-1", root.GetProperty("connection").GetString());

            var eventType = root.GetProperty("eventType").GetString()!;
            eventTypes.Add(eventType);

            if (eventType is "TX" or "RX")
            {
                var rawHex = root.GetProperty("rawHex").GetString();
                Assert.False(string.IsNullOrWhiteSpace(rawHex));
                Assert.StartsWith("AA55", rawHex, StringComparison.Ordinal);

                var frame = root.GetProperty("frame");
                if (eventType == "TX" && frame.GetProperty("messageType").GetString() == "Ack")
                {
                    hasTxAck = true;
                }
            }
        }

        Assert.Equal("CONNECT", eventTypes[0]);
        Assert.Contains("TX", eventTypes);
        Assert.Contains("RX", eventTypes);
        Assert.True(hasTxAck, "Client must automatically transmit and log Ack for received Data frames.");
        Assert.Equal("DISCONNECT", eventTypes[^1]);
    }
}
