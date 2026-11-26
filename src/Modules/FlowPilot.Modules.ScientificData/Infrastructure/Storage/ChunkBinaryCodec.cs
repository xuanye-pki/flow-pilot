using System.Buffers.Binary;
using System.Security.Cryptography;
using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Modules.ScientificData.Infrastructure.Storage;

/// <summary>
/// Canonical binary encoding for spectrum chunk points in chunks.bin:
/// 16 bytes per point = IEEE-754 little-endian double WavelengthNm + double SignalValue.
/// </summary>
internal static class ChunkBinaryCodec
{
    public const int BytesPerPoint = 16;

    public static byte[] Encode(IReadOnlyList<SpectrumChunkPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        var buffer = new byte[checked(points.Count * BytesPerPoint)];
        var span = buffer.AsSpan();

        for (int i = 0; i < points.Count; i++)
        {
            int offset = i * BytesPerPoint;
            BinaryPrimitives.WriteDoubleLittleEndian(span.Slice(offset, 8), points[i].WavelengthNm);
            BinaryPrimitives.WriteDoubleLittleEndian(span.Slice(offset + 8, 8), points[i].SignalValue);
        }

        return buffer;
    }

    public static void DecodeInto(
        ReadOnlySpan<byte> payload,
        int expectedPointCount,
        Span<double> wavelengthsDestination,
        Span<double> signalsDestination)
    {
        int expectedBytes = checked(expectedPointCount * BytesPerPoint);
        if (payload.Length != expectedBytes)
        {
            throw new InvalidDataException(
                $"Chunk payload length mismatch: expected {expectedBytes} bytes for {expectedPointCount} points, found {payload.Length} bytes.");
        }

        for (int i = 0; i < expectedPointCount; i++)
        {
            int offset = i * BytesPerPoint;
            wavelengthsDestination[i] = BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(offset, 8));
            signalsDestination[i] = BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(offset + 8, 8));
        }
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> payload) =>
        Convert.ToHexStringLower(SHA256.HashData(payload));
}
