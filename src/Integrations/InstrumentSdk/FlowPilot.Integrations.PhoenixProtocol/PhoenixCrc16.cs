namespace FlowPilot.Integrations.PhoenixProtocol;

public static class PhoenixCrc16
{
    private static readonly ushort[] _crc16Table =
    [
        0x0000, 0xCC01, 0xD801, 0x1400,
        0xF001, 0x3C00, 0x2800, 0xE401,
        0xA001, 0x6C00, 0x7800, 0xB401,
        0x5000, 0x9C01, 0x8801, 0x4400
    ];

    public static ushort Calculate(ReadOnlySpan<byte> data)
    {
        ushort crc = 0x0000;

        for (var i = 0; i < data.Length; i++)
        {
            var b = data[i];
            crc = (ushort)(_crc16Table[(b ^ crc) & 0x0F] ^ (crc >> 4));
            crc = (ushort)(_crc16Table[((b >> 4) ^ crc) & 0x0F] ^ (crc >> 4));
        }

        return crc;
    }

    public static bool Verify(ReadOnlySpan<byte> data, ushort receivedCrc)
        => Calculate(data) == receivedCrc;
}
