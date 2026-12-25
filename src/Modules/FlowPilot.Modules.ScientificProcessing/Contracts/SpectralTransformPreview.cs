namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public enum SpectralTransformXUnit { Nm, Wavenumber, Micrometre, Angstrom }
public enum SpectralTransformYUnit { Absorbance, PercentTransmittance, PercentReflectance, KubelkaMunk, LogInverseReflectance }
public enum SpectralPeakKind { Peak, Base }
public enum SpectralPeakPosition { CurrentGridPoint, QuadraticEstimate }

// Computational coordinates and signal values; never replace these with display rounding.
public sealed record SpectralTransformTrace(
    IReadOnlyList<SpectralPreviewPoint> Points, SpectralTransformXUnit XUnit, SpectralTransformYUnit YUnit,
    bool DerivedGrid = false, bool DerivedSignal = false);

public sealed record SpectralPeakOptions(
    double Start, double End, double Threshold, bool Peaks, bool Bases, bool RefinePosition, int? TopCount = null);

// The exact current-grid point or a fitted position. Formatting is a presentation concern.
public sealed record SpectralPeakRow(double X, double Y, SpectralPeakKind Kind, SpectralPeakPosition Position);

public sealed record SpectralPeakTable(
    Guid StepId, SpectralTransformXUnit XUnit, SpectralTransformYUnit YUnit,
    bool DerivedGrid, bool DerivedSignal, IReadOnlyList<SpectralPeakRow> Rows);
