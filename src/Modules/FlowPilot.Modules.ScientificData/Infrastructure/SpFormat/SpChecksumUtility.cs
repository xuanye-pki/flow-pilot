using System.Security.Cryptography;
using System.Text;

namespace FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;

internal static class SpChecksumUtility
{
    private static readonly byte[] SaltBytes = Encoding.ASCII.GetBytes(SpBinaryWireConstants.EsChecksumSalt);

    public static byte[] ComputeSaltedEsMd5(ReadOnlySpan<byte> payloadWithoutChecksum)
    {
        // Legacy Pki.Matchar.DSet ES wire format mandates salted MD5 as the 16-byte trailing checksum.
        // Authoritative Flow Pilot artifact integrity uses SHA-256 via ComputeSha256Hex.
#pragma warning disable CA5351
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
#pragma warning restore CA5351
        hasher.AppendData(payloadWithoutChecksum);
        hasher.AppendData(SaltBytes);
        return hasher.GetHashAndReset();
    }

    public static byte[] ComputeSaltedEsMd5(Stream stream, long startPosition, long byteCount)
    {
        stream.Seek(startPosition, SeekOrigin.Begin);

#pragma warning disable CA5351
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
#pragma warning restore CA5351

        byte[] buffer = new byte[(int)Math.Min(64 * 1024, Math.Max(1, byteCount))];
        long remaining = byteCount;
        while (remaining > 0)
        {
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = stream.Read(buffer, 0, toRead);
            if (read <= 0)
            {
                throw new EndOfStreamException("Unexpected end of stream while computing ES checksum.");
            }

            hasher.AppendData(buffer.AsSpan(0, read));
            remaining -= read;
        }

        hasher.AppendData(SaltBytes);
        return hasher.GetHashAndReset();
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> payload)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(payload, digest);
        return Convert.ToHexStringLower(digest);
    }

    public static string ComputeSha256Hex(Stream source)
    {
        byte[] digest = SHA256.HashData(source);
        return Convert.ToHexStringLower(digest);
    }
}
