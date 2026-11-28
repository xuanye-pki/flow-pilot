using System.Text;
using FlowPilot.DeviceHost.Protocol.V1;

namespace FlowPilot.DeviceHost.Protocol;

public static class ProtocolStatusCodeFormatter
{
    public static string ToWireCode(InstrumentLinkState state) => ToScreamingSnakeCase(state);

    public static string ToWireCode(HostBlockingReasonCode code) => ToScreamingSnakeCase(code);

    public static string ToScreamingSnakeCase<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        var name = Enum.GetName(value);
        if (string.IsNullOrEmpty(name))
        {
            return "UNSPECIFIED";
        }

        var sb = new StringBuilder(name.Length + 6);
        for (var i = 0; i < name.Length; i++)
        {
            var ch = name[i];
            if (i > 0 && char.IsUpper(ch) && !char.IsUpper(name[i - 1]))
            {
                sb.Append('_');
            }

            sb.Append(char.ToUpperInvariant(ch));
        }

        return sb.ToString();
    }
}
