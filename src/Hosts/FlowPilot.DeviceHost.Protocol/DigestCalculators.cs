using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FlowPilot.DeviceHost.Protocol;

/// <summary>
/// Computes canonical, versioned SHA-256 semantic digests over normalized business parameters
/// (never over outer Protobuf wire serialization, per ADR-0002).
/// </summary>
public static class SemanticDigestCalculator
{
    public static string ComputePassiveScanDigest(
        string actionType,
        string actionVersion,
        double startWavelengthNm,
        double endWavelengthNm,
        double intervalNm,
        uint scanSpeedCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionVersion);

        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"v1|{actionType.Trim()}|{actionVersion.Trim()}|{FormatCanonicalDouble(startWavelengthNm)}|{FormatCanonicalDouble(endWavelengthNm)}|{FormatCanonicalDouble(intervalNm)}|{scanSpeedCode}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static string ComputeAutoZeroDigest(
        string actionType,
        string actionVersion,
        string mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);

        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"v1|{actionType.Trim()}|{actionVersion.Trim()}|{mode.Trim()}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static string ComputeAutoZeroDigest(
        string actionType,
        string actionVersion,
        string instrumentId,
        string mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);

        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"v2|{actionType.Trim()}|{actionVersion.Trim()}|{instrumentId.Trim()}|{mode.Trim()}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string FormatCanonicalDouble(double value) =>
        (value == 0.0 ? 0.0 : value).ToString("G17", CultureInfo.InvariantCulture);
}

/// <summary>
/// Computes SHA-256 digests over authoritative raw spool chunk payloads.
/// </summary>
public static class ChunkDigestCalculator
{
    public static string ComputeSha256Hex(ReadOnlySpan<byte> payload)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(payload, hash);
        return Convert.ToHexStringLower(hash);
    }
}
