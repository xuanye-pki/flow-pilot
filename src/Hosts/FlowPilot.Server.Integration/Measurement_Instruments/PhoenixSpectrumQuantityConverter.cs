namespace FlowPilot.Server.Integration;

/// <summary>
/// Pure converter transforming raw Phoenix ADC pairs (SampleAdc, ReferenceAdc) into physical spectrum quantities.
/// </summary>
internal static class PhoenixSpectrumQuantityConverter
{
    public const string AbsorbanceMode = "Absorbance";
    public const string PercentTransmittanceMode = "PercentTransmittance";

    public static double ConvertAdcPair(int sampleAdc, int referenceAdc, string? measurementMode)
    {
        var mode = string.IsNullOrWhiteSpace(measurementMode) ? AbsorbanceMode : measurementMode;
        return mode switch
        {
            AbsorbanceMode => sampleAdc > 0 && referenceAdc > 0
                ? -Math.Log10((double)sampleAdc / referenceAdc)
                : double.NaN,
            PercentTransmittanceMode => sampleAdc >= 0 && referenceAdc > 0
                ? 100.0 * ((double)sampleAdc / referenceAdc)
                : double.NaN,
            _ => throw new ArgumentOutOfRangeException(
                nameof(measurementMode),
                measurementMode,
                $"Unsupported measurement mode '{measurementMode}'."),
        };
    }
}
