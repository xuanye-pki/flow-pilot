using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;

internal sealed class SpSpectrumCodec : ISpSpectrumCodec
{
    public byte[] Encode(SpSpectrumDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var stream = new MemoryStream();
        SpBinaryWriter.Write(stream, document);
        return stream.ToArray();
    }

    public SpEncodedResult EncodeWithSha256(SpSpectrumDocument document)
    {
        byte[] payload = Encode(document);
        string sha256 = SpChecksumUtility.ComputeSha256Hex(payload);
        return new SpEncodedResult(payload, sha256, payload.Length);
    }

    public string EncodeToStream(SpSpectrumDocument document, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(destination);

        using var buffer = new MemoryStream();
        SpBinaryWriter.Write(buffer, document);
        ReadOnlySpan<byte> bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        destination.Write(bytes);
        return SpChecksumUtility.ComputeSha256Hex(bytes);
    }

    public SpSpectrumDocument Decode(ReadOnlySpan<byte> payload, SpDecodeOptions? options = null)
    {
        using var stream = new MemoryStream(payload.ToArray(), writable: false);
        return SpBinaryReader.Read(stream, options ?? SpDecodeOptions.Default);
    }

    public SpSpectrumDocument Decode(Stream source, SpDecodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return SpBinaryReader.Read(source, options ?? SpDecodeOptions.Default);
    }

    public string ComputeSha256Hex(ReadOnlySpan<byte> payload) =>
        SpChecksumUtility.ComputeSha256Hex(payload);

    public string ComputeSha256Hex(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return SpChecksumUtility.ComputeSha256Hex(source);
    }
}
