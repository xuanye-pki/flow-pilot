using System.Globalization;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodAccessoryDecimal
{
    public static bool OverrideInRange(string raw, decimal min, decimal max)
    {
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number < min || number > max)
            return false;
        if (number != max && !(number == min && min <= 0)) return true;

        // The persisted string can carry more digits than decimal.TryParse. At the fixed
        // integral bounds, reject excess magnitude that was rounded onto either boundary.
        var mantissa = raw.AsSpan().Trim();
        var exponentAt = mantissa.IndexOfAny('e', 'E');
        var exponent = 0;
        if (exponentAt >= 0)
        {
            if (!int.TryParse(mantissa[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                return false;
            mantissa = mantissa[..exponentAt];
        }
        var negative = mantissa[0] == '-';
        if (mantissa[0] is '-' or '+') mantissa = mantissa[1..];
        var pointAt = mantissa.IndexOf('.');
        var digits = mantissa.ToString().Replace(".", "", StringComparison.Ordinal);
        var significant = digits.TrimStart('0');
        if (number == 0) return !negative || significant.Length == 0;
        var point = (long)(pointAt < 0 ? mantissa.Length : pointAt) + exponent - (digits.Length - significant.Length);
        var ceiling = decimal.Abs(number).ToString("0", CultureInfo.InvariantCulture);
        if (point != ceiling.Length) return point < ceiling.Length;
        var width = Math.Max(significant.Length, ceiling.Length);
        return string.CompareOrdinal(significant.PadRight(width, '0'), ceiling.PadRight(width, '0')) <= 0;
    }

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static bool ReadProjectedValue(string? text, decimal? alias, out decimal? exact)
    {
        exact = null;
        if (alias is null) return text is null;
        if (text is not { Length: > 0 and <= 31 } ||
            !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Invariant, out var value) ||
            Format(value) != text || !ScanningQuantDecimalWire.AgreesWith(text, alias.Value))
            return false;
        exact = value;
        return true;
    }

    private static string Format(decimal value) => value.ToString("0.############################", Invariant);
    public static string? FormatOptional(decimal? value) => value is { } present ? Format(present) : null;
}
