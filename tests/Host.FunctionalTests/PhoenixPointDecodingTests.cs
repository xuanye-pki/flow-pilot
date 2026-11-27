using System.Buffers.Binary;
using FlowPilot.Server.Integration;

namespace FlowPilot.Tests.Host;

public sealed class PhoenixPointDecodingTests
{
    private static byte[] EncodeRawPoints(params (float WavelengthNm, int SampleAdc, int ReferenceAdc)[] points)
    {
        var buffer = new byte[points.Length * 12];
        var span = buffer.AsSpan();
        for (var i = 0; i < points.Length; i++)
        {
            var offset = i * 12;
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset, 4), points[i].WavelengthNm);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset + 4, 4), points[i].SampleAdc);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset + 8, 4), points[i].ReferenceAdc);
        }

        return buffer;
    }

    [Fact]
    public void DecodeRawPhoenixPointsRejectsByteCountMismatchInsteadOfSilentlyTruncating()
    {
        var twoPoints = EncodeRawPoints((400.0f, 1000, 10000), (401.0f, 2000, 10000));

        // Too few bytes for expectedPointCount = 3
        Assert.Throws<InvalidDataException>(() => InstrumentAcquisitionPortAdapter.DecodeRawPhoenixPoints(twoPoints, expectedPointCount: 3));

        // Extra trailing bytes for expectedPointCount = 1
        Assert.Throws<InvalidDataException>(() => InstrumentAcquisitionPortAdapter.DecodeRawPhoenixPoints(twoPoints, expectedPointCount: 1));

        // Non-multiple of 12 bytes
        var corrupted = new byte[15];
        Assert.Throws<InvalidDataException>(() => InstrumentAcquisitionPortAdapter.DecodeRawPhoenixPoints(corrupted, expectedPointCount: 1));
    }

    [Fact]
    public void DecodeRawPhoenixPointsPreservesNaNForNonPositiveAdcInsteadOfFabricatingZero()
    {
        var payload = EncodeRawPoints(
            (400.0f, 10_000, 100_000), // valid positive ADC -> -log10(0.1) = 1.0
            (401.0f, 0, 100_000),      // zero sample ADC -> MUST be NaN, NOT 0.0
            (402.0f, -50, 100_000),    // negative sample ADC -> MUST be NaN, NOT 0.0
            (403.0f, 10_000, 0),       // zero reference ADC -> MUST be NaN, NOT 0.0
            (404.0f, 10_000, -10));    // negative reference ADC -> MUST be NaN, NOT 0.0

        var decoded = InstrumentAcquisitionPortAdapter.DecodeRawPhoenixPoints(payload, expectedPointCount: 5);

        Assert.Equal(5, decoded.Count);
        Assert.Equal(400.0, decoded[0].WavelengthNm, precision: 4);
        Assert.Equal(1.0, decoded[0].SignalValue, precision: 6);

        Assert.True(double.IsNaN(decoded[1].SignalValue), "Zero sample ADC must yield NaN, not fabricated 0.0.");
        Assert.True(double.IsNaN(decoded[2].SignalValue), "Negative sample ADC must yield NaN, not fabricated 0.0.");
        Assert.True(double.IsNaN(decoded[3].SignalValue), "Zero reference ADC must yield NaN, not fabricated 0.0.");
        Assert.True(double.IsNaN(decoded[4].SignalValue), "Negative reference ADC must yield NaN, not fabricated 0.0.");
    }
}
