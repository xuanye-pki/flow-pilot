using System.Globalization;
using System.Numerics;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Domain;

internal static partial class SpectralFilters
{
    private static (SpectralTransformTrace? Output, SpectralPreviewIssue? Issue) Transform(
        SpectralTransformTrace trace, SpectralPreviewStep step)
    {
        var p = step.Parameters;
        switch (step.Type)
        {
            case "ConvertX":
                CheckKeys(p, "unit", "delta");
                var x = p.GetValueOrDefault("unit") switch
                {
                    "nm" => SpectralTransformXUnit.Nm, "cm-1" => SpectralTransformXUnit.Wavenumber,
                    "um" => SpectralTransformXUnit.Micrometre, "A" => SpectralTransformXUnit.Angstrom,
                    _ => throw Invalid("Choose a wavelength output unit: nm, cm⁻¹, µm or Å."),
                };
                return SpectralTransforms.ConvertX(trace, x, Number(p, "delta", double.NaN));
            case "ConvertY":
                CheckKeys(p, "unit");
                var y = p.GetValueOrDefault("unit") switch
                {
                    "A" => SpectralTransformYUnit.Absorbance, "%T" => SpectralTransformYUnit.PercentTransmittance,
                    _ => throw Invalid("Choose Absorbance (A) or Transmittance (%T)."),
                };
                return SpectralTransforms.ConvertY(trace, y);
            case "Interpolate":
                CheckKeys(p, "start", "end", "delta");
                return SpectralTransforms.Interpolate(trace, Number(p, "start", double.NaN),
                    Number(p, "end", double.NaN), Number(p, "delta", double.NaN));
            default:
                throw Invalid("Unsupported transform.");
        }
    }

    private static (SpectralPreviewPeakTable? Output, SpectralPreviewIssue? Issue) PreviewPeakTable(
        SpectralTransformTrace trace, SpectralPreviewStep step)
    {
        var p = step.Parameters;
        CheckKeys(p, "start", "end", "threshold", "peaks", "bases", "refinePosition", "topCount", "xDecimals", "yDecimals",
            "xPrecisionMode", "yPrecisionMode", "xSignificantFigures", "ySignificantFigures");
        var top = p.ContainsKey("topCount") ? WholeNumber("topCount", 1, 199, 10) : (int?)null;
        var xDecimals = DecimalPlaces("xDecimals", 1);
        var yDecimals = DecimalPlaces("yDecimals", 4);
        var xSignificantFigures = SignificantFigures("xPrecisionMode", "xSignificantFigures");
        var ySignificantFigures = SignificantFigures("yPrecisionMode", "ySignificantFigures");
        var (table, issue) = SpectralTransforms.PeakTable(trace, step.Id, new(
            Number(p, "start", double.NaN), Number(p, "end", double.NaN), Number(p, "threshold", double.NaN),
            Choice(p, "peaks", "true", "false") == "true", Choice(p, "bases", "false", "true") == "true",
            Choice(p, "refinePosition", "true", "false") == "true", top));
        return table is null ? (null, issue) : (new(table.StepId, TransformInfo(trace),
            table.Rows.Select(row => new SpectralPreviewPeakRow(row.X, row.Y, row.Kind.ToString(), row.Position.ToString())).ToArray(),
            true, xDecimals, yDecimals, xSignificantFigures, ySignificantFigures), null);

        int DecimalPlaces(string key, int fallback)
        {
            if (!p.TryGetValue(key, out var text)) return fallback;
            return TryPeakTableDecimalPlaces(text, out var number) ? number
                : throw Invalid($"{key} must be an integer from 0 to 15.");
        }

        int? SignificantFigures(string modeKey, string countKey)
        {
            var significant = Choice(p, modeKey, "DecimalPlace", "SignificantFigure") == "SignificantFigure";
            var count = 4;
            if (p.TryGetValue(countKey, out var text) &&
                (text.Contains('\0') || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > 15))
                throw Invalid($"{countKey} must be an integer from 1 to 15.");
            return significant ? count : null;
        }

        int WholeNumber(string key, int low, int high, int fallback)
        {
            var number = Number(p, key, fallback);
            return number >= low && number <= high && number == Math.Truncate(number) ? (int)number
                : throw Invalid($"{key} must be an integer from {low} to {high}.");
        }
    }


    // Preserve exact integral legacy aliases without letting CLR decimal round away fractions.
    private static bool TryPeakTableDecimalPlaces(string text, out int number)
    {
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        number = default;
        if (text.Length is < 1 or > 100 || text.Contains('\0')) return false;
        var exponentAt = text.AsSpan().IndexOfAny('e', 'E');
        if (exponentAt >= 0 &&
            (!int.TryParse(text.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent)
                || exponent is < -100 or > 100)) return false;
        if (!BigInteger.TryParse(text, styles, CultureInfo.InvariantCulture, out var exact) || exact < 0 || exact > 15)
            return false;
        number = (int)exact;
        return true;
    }

    private static SpectralPreviewOutputInfo TransformInfo(SpectralTransformTrace trace) => new(
        trace.XUnit switch
        {
            SpectralTransformXUnit.Wavenumber => "cm-1", SpectralTransformXUnit.Micrometre => "um",
            SpectralTransformXUnit.Angstrom => "Å", _ => "nm",
        },
        trace.YUnit == SpectralTransformYUnit.Absorbance ? "A" : "%T",
        trace.DerivedGrid, trace.DerivedSignal);
}
