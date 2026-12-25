namespace FlowPilot.Modules.ScientificData.Contracts.SpFormat;

public interface ISpSpectrumCodec
{
    byte[] Encode(SpSpectrumDocument document);

    SpEncodedResult EncodeWithSha256(SpSpectrumDocument document);

    string EncodeToStream(SpSpectrumDocument document, Stream destination);

    SpSpectrumDocument Decode(ReadOnlySpan<byte> payload, SpDecodeOptions? options = null);

    SpSpectrumDocument Decode(Stream source, SpDecodeOptions? options = null);

    string ComputeSha256Hex(ReadOnlySpan<byte> payload);

    string ComputeSha256Hex(Stream source);
}
