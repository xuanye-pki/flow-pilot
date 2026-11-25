using System.Buffers.Binary;
using System.Text;

namespace FlowPilot.Integrations.PhoenixProtocol;

public readonly record struct WavelengthPoint(float WavelengthNm, int SampleAdc, int ReferenceAdc);

public readonly record struct StepPoint(int Microstep, int SampleAdc, int ReferenceAdc);

public readonly record struct TimePoint(int SampleAdc, int ReferenceAdc);

public readonly record struct CalibrationSegment(
    int StartWavelengthCentiNm,
    int EndWavelengthCentiNm,
    float FactorNmPerStep)
{
    public double StartWavelengthNm => StartWavelengthCentiNm / 100.0;
    public double EndWavelengthNm => EndWavelengthCentiNm / 100.0;
}

public readonly record struct SampleRegistration(string SampleId, short CellNumber);

public sealed record PassiveScanReadPayload(
    uint StartIndex,
    IReadOnlyList<WavelengthPoint> Points);

public sealed record TimeScanPassiveReadPayload(
    uint StartIndex,
    IReadOnlyList<TimePoint> Points);

public static class PhoenixPayloadCodec
{
    public const int WavelengthScaleFactor = 100;
    public const int MaxScanBatchPoints = 41;

    public static byte[] EncodeSystemInfo(
        string serialNumber,
        string model,
        string firmwareVersion,
        string hardwareVersion)
        => Encoding.UTF8.GetBytes($"{serialNumber}\n{model}\n{firmwareVersion}\n{hardwareVersion}");

    public static (string SerialNumber, string Model, string FirmwareVersion, string HardwareVersion) DecodeSystemInfo(
        ReadOnlySpan<byte> data)
    {
        var parts = Encoding.UTF8.GetString(data).Split('\n');
        return parts.Length >= 4
            ? (parts[0], parts[1], parts[2], parts[3])
            : (string.Empty, string.Empty, string.Empty, string.Empty);
    }

    public static byte[] EncodeSystemState(PhoenixSystemState state, uint errorCode = 0)
    {
        var result = new byte[5];
        result[0] = (byte)state;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(1), errorCode);
        return result;
    }

    public static byte[] EncodeLoginRequest(PhoenixLoginType loginType, int authKey, string userName)
    {
        var nameBytes = Encoding.UTF8.GetBytes(userName);
        var result = new byte[5 + nameBytes.Length];
        result[0] = (byte)loginType;
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(1), authKey);
        nameBytes.CopyTo(result.AsSpan(5));
        return result;
    }

    public static bool TryDecodeLoginRequest(
        ReadOnlySpan<byte> data,
        out PhoenixLoginType loginType,
        out int authKey,
        out string userName)
    {
        if (data.Length < 5)
        {
            loginType = default;
            authKey = 0;
            userName = string.Empty;
            return false;
        }

        loginType = (PhoenixLoginType)data[0];
        authKey = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(1, 4));
        userName = Encoding.UTF8.GetString(data[5..]);
        return true;
    }

    public static byte[] EncodeUserInfo(PhoenixLoginSource source, string userName)
    {
        var nameBytes = Encoding.UTF8.GetBytes(userName);
        var result = new byte[1 + nameBytes.Length];
        result[0] = (byte)source;
        nameBytes.CopyTo(result.AsSpan(1));
        return result;
    }

    public static byte[] EncodeScanRangeRequest(float startWavelengthNm, float endWavelengthNm, float intervalNm)
    {
        var result = new byte[10];
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(0, 4), (int)MathF.Round(startWavelengthNm * WavelengthScaleFactor));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4, 4), (int)MathF.Round(endWavelengthNm * WavelengthScaleFactor));
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(8, 2), (short)MathF.Round(intervalNm * WavelengthScaleFactor));
        return result;
    }

    public static bool TryDecodeScanRangeRequestCentiNm(
        ReadOnlySpan<byte> data,
        out int startCentiNm,
        out int endCentiNm,
        out short intervalCentiNm)
    {
        if (data.Length < 10)
        {
            startCentiNm = 0;
            endCentiNm = 0;
            intervalCentiNm = 0;
            return false;
        }

        startCentiNm = BinaryPrimitives.ReadInt32LittleEndian(data[..4]);
        endCentiNm = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4, 4));
        intervalCentiNm = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(8, 2));
        return true;
    }

    public static bool TryDecodeScanRangeRequest(
        ReadOnlySpan<byte> data,
        out float startWavelengthNm,
        out float endWavelengthNm,
        out float intervalNm)
    {
        if (!TryDecodeScanRangeRequestCentiNm(data, out var startCentiNm, out var endCentiNm, out var intervalCentiNm))
        {
            startWavelengthNm = 0;
            endWavelengthNm = 0;
            intervalNm = 0;
            return false;
        }

        startWavelengthNm = startCentiNm / (float)WavelengthScaleFactor;
        endWavelengthNm = endCentiNm / (float)WavelengthScaleFactor;
        intervalNm = intervalCentiNm / (float)WavelengthScaleFactor;
        return true;
    }

    public static byte[] EncodeWavelengthPoints(IReadOnlyList<WavelengthPoint> points)
    {
        var result = new byte[points.Count * 12];
        var span = result.AsSpan();
        var offset = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            BinaryPrimitives.WriteSingleLittleEndian(span[offset..], point.WavelengthNm);
            offset += 4;
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.SampleAdc);
            offset += 4;
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.ReferenceAdc);
            offset += 4;
        }

        return result;
    }

    public static List<WavelengthPoint> DecodeWavelengthPoints(ReadOnlySpan<byte> data)
    {
        var count = data.Length / 12;
        var points = new List<WavelengthPoint>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = i * 12;
            var wl = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4));
            var sample = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4, 4));
            var reference = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 8, 4));
            points.Add(new WavelengthPoint(wl, sample, reference));
        }

        return points;
    }

    public static byte[] EncodeStepPoints(IReadOnlyList<StepPoint> points)
    {
        var result = new byte[points.Count * 12];
        var span = result.AsSpan();
        var offset = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.Microstep);
            offset += 4;
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.SampleAdc);
            offset += 4;
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.ReferenceAdc);
            offset += 4;
        }

        return result;
    }

    public static List<StepPoint> DecodeStepPoints(ReadOnlySpan<byte> data)
    {
        var count = data.Length / 12;
        var points = new List<StepPoint>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = i * 12;
            var microstep = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
            var sample = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4, 4));
            var reference = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 8, 4));
            points.Add(new StepPoint(microstep, sample, reference));
        }

        return points;
    }

    public static byte[] EncodePassiveReadRequest(uint startIndex)
    {
        var result = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(result, startIndex);
        return result;
    }

    public static byte[] EncodePassiveScanReadResponse(uint startIndex, IReadOnlyList<WavelengthPoint> points)
    {
        var result = new byte[1 + 4 + (points.Count * 12)];
        var span = result.AsSpan();
        span[0] = checked((byte)points.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(1, 4), startIndex);

        var offset = 5;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            BinaryPrimitives.WriteSingleLittleEndian(span[offset..], point.WavelengthNm);
            offset += 4;
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.SampleAdc);
            offset += 4;
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.ReferenceAdc);
            offset += 4;
        }

        return result;
    }

    public static PassiveScanReadPayload DecodePassiveScanReadResponse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5)
        {
            return new PassiveScanReadPayload(0, []);
        }

        var count = data[0];
        var startIndex = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(1, 4));
        var points = DecodeWavelengthPoints(data[5..]);
        if (points.Count > count)
        {
            points = points.GetRange(0, count);
        }

        return new PassiveScanReadPayload(startIndex, points);
    }

    public static byte[] EncodeTimeScanPassiveReadResponse(uint startIndex, IReadOnlyList<TimePoint> points)
    {
        var result = new byte[1 + 4 + (points.Count * 8)];
        var span = result.AsSpan();
        span[0] = checked((byte)points.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(1, 4), startIndex);

        var offset = 5;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.SampleAdc);
            offset += 4;
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], point.ReferenceAdc);
            offset += 4;
        }

        return result;
    }

    public static TimeScanPassiveReadPayload DecodeTimeScanPassiveReadResponse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5)
        {
            return new TimeScanPassiveReadPayload(0, []);
        }

        var count = data[0];
        var startIndex = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(1, 4));
        var points = new List<TimePoint>(count);
        var available = (data.Length - 5) / 8;
        var limit = Math.Min(count, available);
        for (var i = 0; i < limit; i++)
        {
            var offset = 5 + (i * 8);
            var sample = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
            var reference = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4, 4));
            points.Add(new TimePoint(sample, reference));
        }

        return new TimeScanPassiveReadPayload(startIndex, points);
    }

    public static byte[] EncodeCalibrationParameters(IReadOnlyList<CalibrationSegment> segments)
    {
        var result = new byte[segments.Count * 12];
        var span = result.AsSpan();
        for (var i = 0; i < segments.Count; i++)
        {
            var offset = i * 12;
            var seg = segments[i];
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset, 4), seg.StartWavelengthCentiNm);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset + 4, 4), seg.EndWavelengthCentiNm);
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset + 8, 4), seg.FactorNmPerStep);
        }

        return result;
    }

    public static List<CalibrationSegment> DecodeCalibrationParameters(ReadOnlySpan<byte> data)
    {
        var count = data.Length / 12;
        var result = new List<CalibrationSegment>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = i * 12;
            var start = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
            var end = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4, 4));
            var factor = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset + 8, 4));
            result.Add(new CalibrationSegment(start, end, factor));
        }

        return result;
    }

    public static byte[] EncodeInt32List(IReadOnlyList<int> values)
    {
        var result = new byte[values.Count * 4];
        var span = result.AsSpan();
        for (var i = 0; i < values.Count; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(i * 4, 4), values[i]);
        }

        return result;
    }

    public static List<int> DecodeInt32List(ReadOnlySpan<byte> data)
    {
        var count = data.Length / 4;
        var result = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            result.Add(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(i * 4, 4)));
        }

        return result;
    }

    public static byte[] EncodePointPair(int sampleAdc, int referenceAdc)
    {
        var result = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(0, 4), sampleAdc);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4, 4), referenceAdc);
        return result;
    }

    public static (int SampleAdc, int ReferenceAdc) DecodePointPair(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
        {
            return (0, 0);
        }

        return (
            BinaryPrimitives.ReadInt32LittleEndian(data[..4]),
            BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4, 4)));
    }

    public static byte[] EncodeSingle(float value)
    {
        var result = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(result, value);
        return result;
    }

    public static byte[] EncodeInt32(int value)
    {
        var result = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(result, value);
        return result;
    }

    public static byte[] EncodeUInt32(uint value)
    {
        var result = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(result, value);
        return result;
    }

    public static List<SampleRegistration> DecodeInitSamples(PhoenixCellType cellType, ReadOnlySpan<byte> payload)
    {
        var list = new List<SampleRegistration>();
        var index = 0;

        while (index < payload.Length)
        {
            var zeroOffset = payload[index..].IndexOf((byte)0);
            var end = zeroOffset >= 0 ? index + zeroOffset : payload.Length;
            var sampleId = Encoding.UTF8.GetString(payload[index..end]);
            index = zeroOffset >= 0 ? end + 1 : payload.Length;

            if (string.IsNullOrEmpty(sampleId))
            {
                break;
            }

            if (cellType == PhoenixCellType.None)
            {
                list.Add(new SampleRegistration(sampleId, 0));
            }
            else
            {
                if (index + 2 > payload.Length)
                {
                    break;
                }

                var cellNumber = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(index, 2));
                index += 2;
                list.Add(new SampleRegistration(sampleId, cellNumber));
            }
        }

        return list;
    }
}
