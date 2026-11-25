using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.InstrumentSimulator.Tests;

public sealed class PhoenixFrameCodecTests
{
    [Fact]
    public void EncodeAndDecode_MatchesGoldenUvTouchAckPacket()
    {
        // Golden packet from UV-Touch Phoenix.Tests: Ack, Src=Mainboard(1), Dst=PcSom(0), Seq=1
        byte[] goldenAck = [170, 85, 11, 0, 72, 0, 1, 0, 23, 75, 237];

        var frame = PhoenixFrame.CreateAck(PhoenixDeviceType.Mainboard, PhoenixDeviceType.PcSom, 1);
        var encoded = PhoenixFrameCodec.Encode(frame);
        Assert.Equal(goldenAck, encoded);

        var decoder = new PhoenixFrameDecoder();
        var decoded = decoder.Decode(goldenAck);
        var parsed = Assert.Single(decoded);
        Assert.Equal(PhoenixMessageType.Ack, parsed.MessageType);
        Assert.Equal(PhoenixAckCode.Ok, parsed.AckCode);
        Assert.Equal(PhoenixDeviceType.Mainboard, parsed.Source);
        Assert.Equal(PhoenixDeviceType.PcSom, parsed.Destination);
        Assert.Equal((ushort)1, parsed.SequenceNumber);
        Assert.Null(parsed.Command);
    }

    [Fact]
    public void EncodeAndDecode_MatchesGoldenUvTouchDataPacket()
    {
        // Golden packet from UV-Touch Phoenix.Tests: Data, Src=Mainboard(1), Dst=PcSom(0), Seq=1, Cmd=(0x03,0x02), Args=[0,0]
        byte[] goldenData = [170, 85, 15, 0, 8, 0, 1, 0, 3, 2, 0, 0, 145, 195, 237];

        var frame = PhoenixFrame.CreateData(
            PhoenixDeviceType.Mainboard,
            PhoenixDeviceType.PcSom,
            1,
            PhoenixCommandIds.GetSysState,
            new byte[] { 0x00, 0x00 });
        var encoded = PhoenixFrameCodec.Encode(frame);
        Assert.Equal(goldenData, encoded);

        var decoder = new PhoenixFrameDecoder();
        var parsed = Assert.Single(decoder.Decode(goldenData));
        Assert.Equal(PhoenixMessageType.Data, parsed.MessageType);
        Assert.NotNull(parsed.Command);
        Assert.Equal(PhoenixCommandIds.GetSysState, parsed.Command.Id);
        Assert.Equal(new byte[] { 0x00, 0x00 }, parsed.Command.Arguments.ToArray());
    }

    [Fact]
    public void NackFrame_RoundTripsAckCode()
    {
        var nack = PhoenixFrame.CreateNack(
            PhoenixDeviceType.Mainboard,
            PhoenixDeviceType.PcSom,
            42,
            PhoenixAckCode.DestUnreachable);

        var bytes = PhoenixFrameCodec.Encode(nack);
        var decoder = new PhoenixFrameDecoder();
        var parsed = Assert.Single(decoder.Decode(bytes));

        Assert.Equal(PhoenixMessageType.Nack, parsed.MessageType);
        Assert.Equal(PhoenixAckCode.DestUnreachable, parsed.AckCode);
        Assert.Equal((ushort)42, parsed.SequenceNumber);
    }

    [Fact]
    public void Decoder_HandlesByteByByteFragmentationAndStickyPacketsWithLeadingGarbage()
    {
        var f1 = PhoenixFrameCodec.Encode(PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            10,
            PhoenixCommandIds.GetSysInfo));
        var f2 = PhoenixFrameCodec.Encode(PhoenixFrame.CreateAck(
            PhoenixDeviceType.Mainboard,
            PhoenixDeviceType.PcSom,
            10));

        // Leading garbage including a false STX with invalid length, followed by two sticky frames
        byte[] stream = [0x11, 0x22, 0xAA, 0x55, 0x02, 0x00, 0xFF, .. f1, .. f2];

        var decoder = new PhoenixFrameDecoder();
        var collected = new List<PhoenixFrame>();

        for (var i = 0; i < stream.Length; i++)
        {
            collected.AddRange(decoder.Decode(stream.AsSpan(i, 1)));
        }

        Assert.Equal(2, collected.Count);
        Assert.Equal(PhoenixMessageType.Data, collected[0].MessageType);
        Assert.Equal(PhoenixCommandIds.GetSysInfo, collected[0].Command!.Id);
        Assert.Equal(PhoenixMessageType.Ack, collected[1].MessageType);
        Assert.Equal((ushort)10, collected[1].SequenceNumber);
        Assert.Equal(0, decoder.BufferedBytes);
    }

    [Fact]
    public void Decoder_MarksCorruptedCrcAsUnknownFrame()
    {
        var bytes = PhoenixFrameCodec.Encode(PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            7,
            PhoenixCommandIds.Ping));
        bytes[^3] ^= 0xFF;

        var decoder = new PhoenixFrameDecoder();
        Assert.True(decoder.TryReadFrame(out var none, out _) == false && none is null);

        decoder.Append(bytes);
        var hasFrame = decoder.TryReadFrame(out var parsed, out var errorReason);
        Assert.True(hasFrame);
        Assert.Equal(PhoenixMessageType.Unknown, parsed.MessageType);
        Assert.Equal((ushort)7, parsed.SequenceNumber);
        Assert.NotNull(errorReason);
    }

    [Fact]
    public void Decoder_StaysBoundedUnderOversizeNoise()
    {
        var decoder = new PhoenixFrameDecoder();
        var noise = new byte[100_000];
        Array.Fill(noise, (byte)0x33);

        var decoded = decoder.Decode(noise);
        Assert.Empty(decoded);
        Assert.True(decoder.BufferedBytes <= 65536);

        var valid = PhoenixFrameCodec.Encode(PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            99,
            PhoenixCommandIds.Ping));
        var recovered = Assert.Single(decoder.Decode(valid));
        Assert.Equal((ushort)99, recovered.SequenceNumber);
    }
}
