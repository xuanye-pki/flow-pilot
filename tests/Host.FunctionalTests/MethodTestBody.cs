namespace FlowPilot.Tests.Host;

internal static class MethodTestBody
{
    public static object Scan(object? acquisition = null) => new
    {
        methodType = "Scan",
        schemaVersion = 1,
        instrumentModel = "Lambda 35 Peak",
        acquisition = acquisition ?? new
        {
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            measurementMode = "Absorbance",
            slitBandwidthNm = 2.0,
            uvLampEnabled = true,
            visibleLampEnabled = true,
            lampSwitchWavelengthNm = 340,
        },
    };
}
