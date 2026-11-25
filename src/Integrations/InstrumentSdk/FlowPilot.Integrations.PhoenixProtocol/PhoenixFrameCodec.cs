using System.Buffers;
using System.Buffers.Binary;

namespace FlowPilot.Integrations.PhoenixProtocol;

public static class PhoenixFrameCodec
{
    public const ushort Stx = 0x55AA;
    public const byte Etx = 0xED;
    public const int HeaderSize = 8; // STX(2) + Len(2) + Route(1) + RSV(1) + Seq(2)
    public const int TrailerSize = 3; // CRC(2) + ETX(1)
    public const int MinFrameLength = HeaderSize + TrailerSize; // 11 bytes
    public const int MaxFrameLength = 512;

    private const byte AckCodeMask = 0x07;
    private const byte DeviceTypeMask = 0x07;
    private const byte MessageTypeMask = 0x03;

    public static byte[] Encode(PhoenixFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var writer = new ArrayBufferWriter<byte>(64);
        Write(writer, frame);
        return writer.WrittenSpan.ToArray();
    }

    public static void Write(IBufferWriter<byte> writer, PhoenixFrame frame)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(frame);

        var payloadLength = frame.MessageType == PhoenixMessageType.Data && frame.Command is not null
            ? 2 + frame.Command.Arguments.Length
            : 0;

        var totalLength = HeaderSize + payloadLength + TrailerSize;
        if (totalLength > MaxFrameLength)
        {
            throw new ArgumentException(
                $"Encoded Phoenix frame length {totalLength} exceeds maximum {MaxFrameLength} bytes.",
                nameof(frame));
        }

        var span = writer.GetSpan(totalLength)[..totalLength];
        var offset = 0;

        BinaryPrimitives.WriteUInt16LittleEndian(span, Stx);
        offset += 2;

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)totalLength);
        offset += 2;

        span[offset++] = (byte)(((byte)frame.Source << 3) | (byte)frame.Destination | ((byte)frame.MessageType << 6));

        byte reserved = 0;
        if (frame.MessageType is PhoenixMessageType.Ack or PhoenixMessageType.Nack)
        {
            reserved = (byte)((byte)frame.AckCode & AckCodeMask);
        }

        span[offset++] = reserved;

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], frame.SequenceNumber);
        offset += 2;

        if (frame.MessageType == PhoenixMessageType.Data && frame.Command is not null)
        {
            span[offset++] = frame.Command.Id.Command;
            span[offset++] = frame.Command.Id.SubCommand;

            if (!frame.Command.Arguments.IsEmpty)
            {
                frame.Command.Arguments.Span.CopyTo(span[offset..]);
                offset += frame.Command.Arguments.Length;
            }
        }

        var crcDataLength = totalLength - 2 - 2 - 1;
        var crc = PhoenixCrc16.Calculate(span.Slice(2, crcDataLength));
        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], crc);
        offset += 2;

        span[offset] = Etx;
        writer.Advance(totalLength);
    }

    internal static bool TryParseCompleteFrame(
        ReadOnlySpan<byte> frameSpan,
        out PhoenixFrame frame,
        out string? errorReason)
    {
        var route = frameSpan[4];
        var source = (PhoenixDeviceType)((route >> 3) & DeviceTypeMask);
        var destination = (PhoenixDeviceType)(route & DeviceTypeMask);
        var messageType = (PhoenixMessageType)((route >> 6) & MessageTypeMask);
        var reserved = frameSpan[5];
        var sequenceNumber = BinaryPrimitives.ReadUInt16LittleEndian(frameSpan[6..]);

        if (frameSpan[^1] != Etx)
        {
            errorReason = "Invalid ETX marker.";
            frame = CreateMalformedFrame(source, destination, sequenceNumber);
            return false;
        }

        var receivedCrc = BinaryPrimitives.ReadUInt16LittleEndian(frameSpan[^3..^1]);
        var crcDataLength = frameSpan.Length - 2 - 2 - 1;
        if (!PhoenixCrc16.Verify(frameSpan.Slice(2, crcDataLength), receivedCrc))
        {
            errorReason = "CRC16 verification failed.";
            frame = CreateMalformedFrame(source, destination, sequenceNumber);
            return false;
        }

        var ackCode = messageType is PhoenixMessageType.Ack or PhoenixMessageType.Nack
            ? (PhoenixAckCode)(reserved & AckCodeMask)
            : PhoenixAckCode.Ok;

        PhoenixCommandPayload? command = null;
        if (messageType == PhoenixMessageType.Data)
        {
            var payloadLength = frameSpan.Length - HeaderSize - TrailerSize;
            if (payloadLength > 0)
            {
                if (payloadLength < 2)
                {
                    errorReason = "Data frame payload is shorter than 2 bytes.";
                    frame = CreateMalformedFrame(source, destination, sequenceNumber);
                    return false;
                }

                var payload = frameSpan.Slice(HeaderSize, payloadLength);
                var args = payloadLength > 2 ? payload[2..].ToArray() : [];
                command = new PhoenixCommandPayload(new PhoenixCommandId(payload[0], payload[1]), args);
            }
        }

        errorReason = null;
        frame = new PhoenixFrame
        {
            RawLength = frameSpan.Length,
            MessageType = messageType,
            AckCode = ackCode,
            Source = source,
            Destination = destination,
            SequenceNumber = sequenceNumber,
            Command = command,
        };
        return true;
    }

    private static PhoenixFrame CreateMalformedFrame(
        PhoenixDeviceType source,
        PhoenixDeviceType destination,
        ushort sequenceNumber)
        => new()
        {
            RawLength = 0,
            MessageType = PhoenixMessageType.Unknown,
            Source = source,
            Destination = destination,
            SequenceNumber = sequenceNumber,
        };
}

/// <summary>
/// Per-connection stateful Phoenix stream decoder. Each TCP session must own its own instance.
/// </summary>
public sealed class PhoenixFrameDecoder
{
    private const int DefaultCapacity = 4096;
    private const int MaxCapacity = 65536;

    private byte[] _buffer;
    private int _length;

    public PhoenixFrameDecoder(int initialCapacity = DefaultCapacity)
    {
        if (initialCapacity < PhoenixFrameCodec.MaxFrameLength)
        {
            initialCapacity = PhoenixFrameCodec.MaxFrameLength;
        }

        _buffer = new byte[initialCapacity];
    }

    public int BufferedBytes => _length;

    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        if (data.Length >= MaxCapacity)
        {
            EnsureCapacity(MaxCapacity);
            data[^MaxCapacity..].CopyTo(_buffer);
            _length = MaxCapacity;
            return;
        }

        EnsureCapacity(_length + data.Length);
        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;
    }

    public List<PhoenixFrame> Decode(ReadOnlySpan<byte> data)
    {
        Append(data);
        var frames = new List<PhoenixFrame>();
        while (TryReadFrame(out var frame, out _))
        {
            frames.Add(frame);
        }

        return frames;
    }

    public bool TryReadFrame(out PhoenixFrame frame, out string? errorReason)
        => TryReadFrame(out frame, out _, out errorReason);

    public bool TryReadFrame(out PhoenixFrame frame, out byte[] rawBytes, out string? errorReason)
    {
        var span = _buffer.AsSpan(0, _length);
        var consumed = 0;

        while (span.Length >= 2)
        {
            var stxIndex = FindStx(span);
            if (stxIndex < 0)
            {
                // Preserve a single trailing 0xAA byte in case 0x55 arrives in the next segment.
                var keepTail = span[^1] == (byte)(PhoenixFrameCodec.Stx & 0xFF) ? 1 : 0;
                consumed += span.Length - keepTail;
                Compact(consumed);
                frame = default!;
                rawBytes = [];
                errorReason = null;
                return false;
            }

            if (stxIndex > 0)
            {
                consumed += stxIndex;
                span = span[stxIndex..];
            }

            if (span.Length < 4)
            {
                Compact(consumed);
                frame = default!;
                rawBytes = [];
                errorReason = null;
                return false;
            }

            var frameLength = BinaryPrimitives.ReadUInt16LittleEndian(span[2..]);
            if (frameLength is < PhoenixFrameCodec.MinFrameLength or > PhoenixFrameCodec.MaxFrameLength)
            {
                // False STX marker inside noise; advance past STX and keep scanning.
                consumed += 2;
                span = span[2..];
                continue;
            }

            if (span.Length < frameLength)
            {
                Compact(consumed);
                frame = default!;
                rawBytes = [];
                errorReason = null;
                return false;
            }

            var candidate = span[..frameLength];
            rawBytes = candidate.ToArray();
            PhoenixFrameCodec.TryParseCompleteFrame(candidate, out frame, out errorReason);
            consumed += frameLength;
            Compact(consumed);
            return true;
        }

        Compact(consumed);
        frame = default!;
        rawBytes = [];
        errorReason = null;
        return false;
    }

    public void Clear() => _length = 0;

    private static int FindStx(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i <= data.Length - 2; i++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(data[i..]) == PhoenixFrameCodec.Stx)
            {
                return i;
            }
        }

        return -1;
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _buffer.Length)
        {
            return;
        }

        if (required > MaxCapacity)
        {
            // Drop oldest unparseable bytes to keep memory bounded under hostile/corrupted streams.
            var dropCount = required - MaxCapacity;
            if (dropCount >= _length)
            {
                _length = 0;
                required = Math.Min(required, MaxCapacity);
            }
            else
            {
                Compact(dropCount);
                required = MaxCapacity;
            }
        }

        var nextSize = _buffer.Length;
        while (nextSize < required)
        {
            nextSize = Math.Min(nextSize * 2, MaxCapacity);
            if (nextSize < required && nextSize == MaxCapacity)
            {
                break;
            }
        }

        if (nextSize > _buffer.Length)
        {
            Array.Resize(ref _buffer, nextSize);
        }
    }

    private void Compact(int consumed)
    {
        if (consumed <= 0)
        {
            return;
        }

        if (consumed >= _length)
        {
            _length = 0;
            return;
        }

        _buffer.AsSpan(consumed, _length - consumed).CopyTo(_buffer);
        _length -= consumed;
    }
}
