using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class ThermalDecimalWire
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // Project persisted decimals without changing the stored numeric configuration or old receipt bytes.
    public static WavelengthScanMethodDetail Project(WavelengthScanMethodDetail detail) =>
        detail.Configuration is ThermalDenaturationMethodConfiguration { Ramp: { } ramp } thermal
            && ramp.All(row => row is not null)
            ? detail with
            {
                ThermalDecimalText = new(
                    Format(thermal.WavelengthNm),
                    ramp.Select(row =>
                        new MethodThermalRampDecimalText(row.Id, Format(row.TargetTemperatureC), Format(row.RampRateCPerMin),
                            FormatOptional(row.HoldSeconds), FormatOptional(row.StartTemperatureC), FormatOptional(row.IntervalTemperatureC),
                            FormatOptional(row.ToleranceTemperatureC), FormatOptional(row.WaitSeconds))).ToArray(),
                    thermal.Wavelengths is { } wavelengths && wavelengths.All(row => row is not null)
                        ? wavelengths.Select(row => new MethodWavelengthDecimalText(row.Id, Format(row.WavelengthNm))).ToArray()
                        : null),
            }
            : detail;

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) Read(
        MethodConfiguration configuration, ThermalDecimalText? text)
    {
        if (text is null) return (configuration, null); // Existing numeric clients continue to work.
        if (configuration is not ThermalDenaturationMethodConfiguration { Ramp: { Count: > 0 and <= 100 } source } thermal
            || text.Ramp is not { } projected || projected.Count != source.Count)
            return Invalid("configuration.ramp");
        if (!ReadValue(text.WavelengthNm, thermal.WavelengthNm, out var wavelength))
            return Invalid("configuration.wavelengthNm");

        MethodWavelength[]? exactWavelengths = null;
        if (thermal.Wavelengths is null)
        {
            if (text.Wavelengths is not null)
                return Invalid("configuration.wavelengths");
        }
        else if (text.Wavelengths is { } projectedWaves)
        {
            if (thermal.Wavelengths.Count is < 1 or > 1000 || projectedWaves.Count != thermal.Wavelengths.Count)
                return Invalid("configuration.wavelengths");

            var waveById = new Dictionary<Guid, string>();
            foreach (var item in projectedWaves)
                if (item is null || item.Id == Guid.Empty || !waveById.TryAdd(item.Id, item.Text))
                    return Invalid("configuration.wavelengths");

            exactWavelengths = new MethodWavelength[thermal.Wavelengths.Count];
            for (var i = 0; i < exactWavelengths.Length; i++)
            {
                if (thermal.Wavelengths[i] is not { } wave || !waveById.Remove(wave.Id, out var waveText))
                    return Invalid($"configuration.wavelengths[{i}].id");
                if (!ReadValue(waveText, wave.WavelengthNm, out var exactWave))
                    return Invalid($"configuration.wavelengths[{i}].wavelengthNm");
                exactWavelengths[i] = wave with { WavelengthNm = exactWave!.Value };
            }

            if (wavelength!.Value != exactWavelengths[0].WavelengthNm)
                return Invalid("configuration.wavelengthNm");
        }

        var byId = new Dictionary<Guid, MethodThermalRampDecimalText>();
        foreach (var row in projected)
            if (row is null || row.Id == Guid.Empty || !byId.TryAdd(row.Id, row))
                return Invalid("configuration.ramp");

        var rows = new MethodThermalRampStage[source.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            var path = $"configuration.ramp[{i}]";
            if (source[i] is not { } row || !byId.Remove(row.Id, out var exact))
                return Invalid(path + ".id");
            if (!ReadValue(exact.TargetTemperatureC, row.TargetTemperatureC, out var target)) return Invalid(path + ".targetTemperatureC");
            if (!ReadValue(exact.RampRateCPerMin, row.RampRateCPerMin, out var rate)) return Invalid(path + ".rampRateCPerMin");
            if (!ReadValue(exact.HoldSeconds, row.HoldSeconds, out var hold)) return Invalid(path + ".holdSeconds");
            if (!ReadValue(exact.StartTemperatureC, row.StartTemperatureC, out var start)) return Invalid(path + ".startTemperatureC");
            if (!ReadValue(exact.IntervalTemperatureC, row.IntervalTemperatureC, out var interval)) return Invalid(path + ".intervalTemperatureC");
            if (!ReadValue(exact.ToleranceTemperatureC, row.ToleranceTemperatureC, out var tolerance)) return Invalid(path + ".toleranceTemperatureC");
            if (!ReadValue(exact.WaitSeconds, row.WaitSeconds, out var wait)) return Invalid(path + ".waitSeconds");

            rows[i] = row with
            {
                TargetTemperatureC = target!.Value, RampRateCPerMin = rate!.Value, HoldSeconds = hold,
                StartTemperatureC = start, IntervalTemperatureC = interval, ToleranceTemperatureC = tolerance, WaitSeconds = wait,
            };
        }
        return (thermal with
        {
            WavelengthNm = wavelength!.Value,
            Wavelengths = exactWavelengths ?? thermal.Wavelengths,
            Ramp = rows,
        }, null);

        (MethodConfiguration, MethodValidationIssue) Invalid(string path) =>
            (configuration, new(path, "InvalidThermalDecimalText", "热变性的精确数值无效、缺失或与提交值不符。"));
    }

    private static bool ReadValue(string? text, decimal? alias, out decimal? exact)
    {
        exact = null;
        if (alias is null) return text is null;
        if (text is not { Length: > 0 and <= 40 } ||
            !decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, Invariant, out var number) ||
            Format(number) != text || !ScanningQuantDecimalWire.AgreesWith(text, alias.Value))
            return false;
        exact = number;
        return true;
    }

    private static string Format(decimal value) => value.ToString("0.############################", Invariant);
    private static string? FormatOptional(decimal? value) => value is { } present ? Format(present) : null;
}
