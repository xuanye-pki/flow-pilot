using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class TimeDriveDecimalWire
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private const int FieldCount = 13;

    // The legacy numeric JSON and receipts stay unchanged; responses additionally project exact text.
    public static WavelengthScanMethodDetail Project(WavelengthScanMethodDetail detail)
    {
        if (detail.Configuration is not TimeDriveMethodConfiguration time) return detail;
        var text = new List<MethodTimeDriveDecimalText>(FieldCount);
        Visit(time, (field, value) =>
        {
            if (value is { } present) text.Add(new(field, Format(present)));
            return value;
        });
        return detail with { TimeDriveDecimalText = text };
    }

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) Read(
        MethodConfiguration configuration, IReadOnlyList<MethodTimeDriveDecimalText>? decimalText)
    {
        if (decimalText is null or { Count: 0 }) return (configuration, null);
        if (configuration is not TimeDriveMethodConfiguration time || decimalText.Count > FieldCount)
            return Invalid("durationSeconds");
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in decimalText)
            if (item is null || item.Field is not { Length: > 0 and <= 32 } || !entries.TryAdd(item.Field, item.Text))
                return Invalid("durationSeconds");

        string? invalid = null;
        var precise = Visit(time, (field, value) =>
        {
            if (!entries.Remove(field, out var text)) return value;
            if (value is null || text is not { Length: > 0 and <= 40 } ||
                !decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, Invariant, out var exact) ||
                Format(exact) != text || double.Parse(text, Invariant) != double.Parse(Format(value.Value), Invariant))
            {
                invalid ??= field;
                return value;
            }
            return exact;
        });
        if (invalid is not null) return Invalid(invalid);
        return entries.Count == 0 ? (precise, null) : Invalid("durationSeconds");

        (MethodConfiguration, MethodValidationIssue) Invalid(string field) =>
            (configuration, new($"configuration.{field}", "InvalidTimeDriveDecimalText", "精确时间序列数值无效或与提交值不符。"));
    }

    private static TimeDriveMethodConfiguration Visit(TimeDriveMethodConfiguration time, Func<string, decimal?, decimal?> visit) =>
        time with
        {
            WavelengthNm = visit("wavelengthNm", time.WavelengthNm)!.Value,
            DurationSeconds = visit("durationSeconds", time.DurationSeconds)!.Value,
            IntervalSeconds = visit("intervalSeconds", time.IntervalSeconds)!.Value,
            ResponseSeconds = visit("responseSeconds", time.ResponseSeconds)!.Value,
            Rate = time.Rate is { } rate ? rate with
            {
                StartSeconds = visit("rate.startSeconds", rate.StartSeconds),
                EndSeconds = visit("rate.endSeconds", rate.EndSeconds),
                EndpointSeconds = visit("rate.endpointSeconds", rate.EndpointSeconds),
                BaselineStartSeconds = visit("rate.baselineStartSeconds", rate.BaselineStartSeconds),
                BaselineEndSeconds = visit("rate.baselineEndSeconds", rate.BaselineEndSeconds),
                EnzymeFactor = visit("rate.enzymeFactor", rate.EnzymeFactor),
                SubstrateMolarMass = visit("rate.substrateMolarMass", rate.SubstrateMolarMass),
                SubstratePathLengthCm = visit("rate.substratePathLengthCm", rate.SubstratePathLengthCm),
                SubstrateExtinction = visit("rate.substrateExtinction", rate.SubstrateExtinction),
            } : null,
        };

    private static string Format(decimal value) => value.ToString("0.############################", Invariant);
}
