using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScanningQuantDecimalText(
    [property: JsonRequired] string StartWavelengthNm,
    [property: JsonRequired] string EndWavelengthNm,
    [property: JsonRequired] string IntervalNm,
    [property: JsonRequired] string SpeedNmPerMin,
    [property: JsonRequired] string AnalyticalWavelengthNm);
