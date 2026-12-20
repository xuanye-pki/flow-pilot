using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Domain;

internal static class NumericEquationCatalog
{
    // Pinned Spectrum UV 95cca4f, src/utils/equationEngine.ts. A catalogue row is not a claim of support.
    public static readonly IReadOnlyList<EquationFunctionCapability> Functions = Array.AsReadOnly<EquationFunctionCapability>(
    [
        new("Area", "Spectroscopy", 3, 5, null),
        new("Yval", "Spectroscopy", 2, 2, 2, "Numeric series, unitless scalar position"),
        new("PeakX", "Spectroscopy", 1, 7, null),
        new("Ymax", "Spectroscopy", 1, 3, null),
        new("Ymin", "Spectroscopy", 1, 3, null),
        new("XYmax", "Spectroscopy", 1, 3, null),
        new("XYmin", "Spectroscopy", 1, 3, null),
        new("Height", "Spectroscopy", 2, 4, null),
        new("MaxHt", "Spectroscopy", 3, 5, null),
        new("Xval", "Spectroscopy", 2, 6, null),
        new("YShift", "Spectroscopy", 2, 3, null),
        new("Interval", "Spectroscopy", 1, 1, null),
        new("Npts", "Spectroscopy", 1, 1, null),
        new("Start", "Spectroscopy", 1, 1, null),
        new("End", "Spectroscopy", 1, 1, null),
        new("Tcalc", "Spectroscopy", 5, 8, null),
        new("Ri", "Spectroscopy", 5, 8, null),
        new("RCoeff", "Spectroscopy", 1, 3, null),
        new("Index", "Spectroscopy", 2, 2, 2, "Numeric series, unitless scalar position"),
        new("MetaD", "Spectroscopy", 2, 2, null),
        new("Mean", "Statistics", 1, 3, 1),
        new("SD", "Statistics", 1, 1, 1),
        new("RMS", "Statistics", 1, 1, 1),
        new("Trend", "Statistics", 1, 3, null),
        new("Correl", "Statistics", 2, 2, 2, "Two unitless numeric series"),
        new("Gradient", "Statistics", 2, 2, 2, "Unitless numeric series x, unitless numeric series y"),
        new("Exp", "Math & Trig", 1, 1, 1),
        new("Log", "Math & Trig", 1, 2, 2),
        new("Ln", "Math & Trig", 1, 1, 1),
        new("Sqr", "Math & Trig", 1, 1, 1),
        new("Sqrt", "Math & Trig", 1, 1, 1),
        new("Sin", "Math & Trig", 1, 1, 1),
        new("Sinh", "Math & Trig", 1, 1, 1),
        new("Asin", "Math & Trig", 1, 1, 1),
        new("Asinh", "Math & Trig", 1, 1, 1),
        new("Cos", "Math & Trig", 1, 1, 1),
        new("Cosh", "Math & Trig", 1, 1, 1),
        new("Acos", "Math & Trig", 1, 1, 1),
        new("Acosh", "Math & Trig", 1, 1, 1),
        new("Tan", "Math & Trig", 1, 1, 1),
        new("Tanh", "Math & Trig", 1, 1, 1),
        new("Atan", "Math & Trig", 1, 1, 1),
        new("Atanh", "Math & Trig", 1, 1, 1),
        new("Atan2", "Math & Trig", 2, 2, 2),
        new("Pi", "Math & Trig", 0, 0, 0),
        new("Max", "Math & Trig", 2, 16, 16),
        new("Min", "Math & Trig", 2, 16, 16),
    ]);

    public static readonly IReadOnlyDictionary<string, EquationFunctionCapability> ByName =
        Functions.ToDictionary(function => function.Name, StringComparer.OrdinalIgnoreCase);
}
