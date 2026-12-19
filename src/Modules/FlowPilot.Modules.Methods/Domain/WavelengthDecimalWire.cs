using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class WavelengthDecimalWire
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // Preserve the historic numeric contract and stored receipts. Browser-facing discrete method details
    // additionally carry the exact decimal string, which JSON.parse cannot retain as a number.
    public static WavelengthScanMethodDetail Project(WavelengthScanMethodDetail detail) =>
        GetRows(detail.Configuration) is { } rows && rows.All(row => row is not null)
            ? detail with
            {
                WavelengthDecimalText = rows
                    .Select(row => new MethodWavelengthDecimalText(row.Id, Format(row.WavelengthNm))).ToArray(),
            }
            : detail;

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) Read(
        MethodConfiguration configuration, IReadOnlyList<MethodWavelengthDecimalText>? decimalText)
    {
        if (decimalText is null or { Count: 0 }) return (configuration, null);
        if (GetRows(configuration) is not { Count: > 0 and <= 1000 } source || decimalText.Count > source.Count)
            return Invalid(configuration, "configuration.wavelengths", "精确波长文本只能引用同一离散波长方法中的行。");

        var textById = new Dictionary<Guid, string>();
        foreach (var item in decimalText)
            if (item is null || item.Id == Guid.Empty || !textById.TryAdd(item.Id, item.Text))
                return Invalid(configuration, "configuration.wavelengths", "精确波长文本必须使用不重复的有效行标识。");

        var rows = source.ToArray();
        var used = 0;
        for (var i = 0; i < rows.Length; i++)
        {
            if (rows[i] is not { } row || !textById.TryGetValue(row.Id, out var text)) continue;
            used++;
            if (text is not { Length: > 0 and <= 40 } ||
                !decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, Invariant, out var exact) ||
                Format(exact) != text || double.Parse(text, Invariant) != double.Parse(Format(row.WavelengthNm), Invariant))
                return Invalid(configuration, $"configuration.wavelengths[{i}].wavelengthNm",
                    $"第 {i + 1} 行的精确数值无效或与提交波长不符。");
            rows[i] = row with { WavelengthNm = exact };
        }

        if (used != textById.Count)
            return Invalid(configuration, "configuration.wavelengths", "精确波长文本引用了不存在的行。");

        return (configuration switch
        {
            WavelengthProgramMethodConfiguration program => program with { Wavelengths = rows },
            WavelengthQuantMethodConfiguration quant => quant with { Wavelengths = rows },
            _ => configuration,
        }, null);
    }

    private static IReadOnlyList<MethodWavelength>? GetRows(MethodConfiguration configuration) => configuration switch
    {
        WavelengthProgramMethodConfiguration program => program.Wavelengths,
        WavelengthQuantMethodConfiguration quant => quant.Wavelengths,
        _ => null,
    };

    private static string Format(decimal value) => value.ToString("G29", Invariant);

    private static (MethodConfiguration, MethodValidationIssue) Invalid(
        MethodConfiguration configuration, string path, string message) =>
        (configuration, new(path, "InvalidWavelengthDecimalText", message));
}
