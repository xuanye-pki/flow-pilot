using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Safety;

namespace FlowPilot.S0Probe.Tracing;

public enum ProbeTraceEventType
{
    CONNECT,
    DISCONNECT,
    TX,
    RX,
    TIMEOUT,
    ERROR,
}

public sealed record ProbeTraceFrameSummary(
    string MessageType,
    string? AckCode,
    string Source,
    string Destination,
    ushort SequenceNumber,
    string? Command,
    string? CommandName,
    string? ResponseType,
    int PayloadLength);

public sealed record ProbeTraceRecord(
    long Seq,
    string UtcTimestamp,
    double ElapsedMs,
    string Window,
    string Connection,
    ProbeTraceEventType EventType,
    string? RawHex,
    ProbeTraceFrameSummary? Frame,
    string? Detail);

public sealed class ProbeTraceLogger : IAsyncDisposable, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lock _writeLock = new();
    private readonly TimeProvider _timeProvider;
    private readonly long _startTimestamp;
    private readonly FileStream _stream;
    private readonly StreamWriter _writer;
    private long _sequence;
    private bool _disposed;

    public string FilePath { get; }

    public ProbeTraceLogger(string filePath, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _startTimestamp = _timeProvider.GetTimestamp();

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(_stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
        };
    }

    public void RecordConnect(string window, string connectionLabel, string endpoint)
        => WriteRecord(window, connectionLabel, ProbeTraceEventType.CONNECT, rawHex: null, frame: null, detail: endpoint);

    public void RecordDisconnect(string window, string connectionLabel, string reason)
        => WriteRecord(window, connectionLabel, ProbeTraceEventType.DISCONNECT, rawHex: null, frame: null, detail: reason);

    public void RecordTx(string window, string connectionLabel, PhoenixFrame frame, ReadOnlySpan<byte> rawBytes)
        => WriteRecord(
            window,
            connectionLabel,
            ProbeTraceEventType.TX,
            Convert.ToHexString(rawBytes),
            SummarizeFrame(frame, isInbound: false),
            detail: null);

    public void RecordRx(
        string window,
        string connectionLabel,
        PhoenixFrame frame,
        ReadOnlySpan<byte> rawBytes,
        string? parseError = null)
        => WriteRecord(
            window,
            connectionLabel,
            ProbeTraceEventType.RX,
            Convert.ToHexString(rawBytes),
            SummarizeFrame(frame, isInbound: true),
            detail: parseError);

    public void RecordTimeout(string window, string connectionLabel, string detail)
        => WriteRecord(window, connectionLabel, ProbeTraceEventType.TIMEOUT, rawHex: null, frame: null, detail: detail);

    public void RecordError(string window, string connectionLabel, string detail)
        => WriteRecord(window, connectionLabel, ProbeTraceEventType.ERROR, rawHex: null, frame: null, detail: detail);

    public void Flush()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _writer.Flush();
            _stream.Flush(flushToDisk: false);
        }
    }

    private void WriteRecord(
        string window,
        string connectionLabel,
        ProbeTraceEventType eventType,
        string? rawHex,
        ProbeTraceFrameSummary? frame,
        string? detail)
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            var seq = ++_sequence;
            var utc = _timeProvider.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            var elapsedMs = Math.Round(_timeProvider.GetElapsedTime(_startTimestamp).TotalMilliseconds, 3);

            var record = new ProbeTraceRecord(
                seq,
                utc,
                elapsedMs,
                window,
                connectionLabel,
                eventType,
                rawHex,
                frame,
                detail);

            var json = JsonSerializer.Serialize(record, JsonOptions);
            _writer.WriteLine(json);
            _writer.Flush();
        }
    }

    private static ProbeTraceFrameSummary SummarizeFrame(PhoenixFrame frame, bool isInbound)
    {
        string? ackCode = frame.MessageType is PhoenixMessageType.Ack or PhoenixMessageType.Nack
            ? frame.AckCode.ToString()
            : null;

        string? command = null;
        string? commandName = null;
        string? responseType = null;
        var payloadLength = 0;

        if (frame.Command is { } cmd)
        {
            command = $"0x{cmd.Id.Command:X2}/0x{cmd.Id.SubCommand:X2}";
            commandName = S0CommandWhitelist.GetCommandName(cmd.Id);
            payloadLength = cmd.Arguments.Length;

            if (isInbound && frame.MessageType == PhoenixMessageType.Data && cmd.Arguments.Length >= 1)
            {
                var rt = (PhoenixResponseType)cmd.Arguments.Span[0];
                responseType = Enum.IsDefined(rt) ? rt.ToString() : $"0x{cmd.Arguments.Span[0]:X2}";
            }
        }

        return new ProbeTraceFrameSummary(
            frame.MessageType.ToString(),
            ackCode,
            frame.Source.ToString(),
            frame.Destination.ToString(),
            frame.SequenceNumber,
            command,
            commandName,
            responseType,
            payloadLength);
    }

    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _writer.Flush();
            _writer.Dispose();
            _stream.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
