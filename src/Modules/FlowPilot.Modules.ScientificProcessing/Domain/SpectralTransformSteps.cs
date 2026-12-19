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
        CheckKeys(p, "start", "end", "threshold", "peaks", "bases", "refinePosition", "topCount", "xDecimals", "yDecimals");
        var top = p.ContainsKey("topCount") ? WholeNumber("topCount", 1, 199, 10) : (int?)null;
        var xDecimals = WholeNumber("xDecimals", 0, 9, 1);
        var yDecimals = WholeNumber("yDecimals", 0, 9, 4);
        var (table, issue) = SpectralTransforms.PeakTable(trace, step.Id, new(
            Number(p, "start", double.NaN), Number(p, "end", double.NaN), Number(p, "threshold", double.NaN),
            Choice(p, "peaks", "true", "false") == "true", Choice(p, "bases", "false", "true") == "true",
            Choice(p, "refinePosition", "true", "false") == "true", top));
        return table is null ? (null, issue) : (new(table.StepId, TransformInfo(trace),
            table.Rows.Select(row => new SpectralPreviewPeakRow(row.X, row.Y, row.Kind.ToString(), row.Position.ToString())).ToArray(),
            true, xDecimals, yDecimals), null);

        int WholeNumber(string key, int low, int high, int fallback)
        {
            var number = Number(p, key, fallback);
            return number >= low && number <= high && number == Math.Truncate(number) ? (int)number
                : throw Invalid($"{key} must be an integer from {low} to {high}.");
        }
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
