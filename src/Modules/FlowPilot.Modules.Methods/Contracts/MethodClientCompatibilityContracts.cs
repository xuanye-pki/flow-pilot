namespace FlowPilot.Modules.Methods.Contracts;

public static class MethodClientCompatibility
{
    public const string QuantPreparationHeader = "X-FlowPilot-Quant-Preparation";
    public const string QuantDilutionHeader = "X-FlowPilot-Quant-Dilution";
    public const string PreparedSampleSaveAsHeader = "X-FlowPilot-Prepared-Sample-Save-As";
    public const string ManualDormantCopyHeader = "X-FlowPilot-Manual-Dormant-Copy";

    public static MethodPreparationSupport ParsePreparationSupport(string? preparationVersion, string? dilutionVersion) =>
        preparationVersion != "1"
            ? MethodPreparationSupport.None
            : dilutionVersion == "1"
                ? MethodPreparationSupport.DissolvedAndDilution
                : MethodPreparationSupport.DissolvedSolid;

    public static int ParsePreparedSampleSaveAsVersion(string? version) => version switch
    {
        "1" => 1,
        "2" => 2,
        "3" => 3,
        "4" => 4,
        "5" => 5,
        "6" => 6,
        _ => 0,
    };

    public static bool IsPreparationSupported(MethodPreparationSupport required, MethodPreparationSupport clientSupport) =>
        required == MethodPreparationSupport.None || required <= clientSupport;
}
