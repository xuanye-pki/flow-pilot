namespace FlowPilot.Modules.Methods.Domain;

internal static class QuantAnalysisRules
{
    public static bool IsPeak(string? mode) => mode is "PeakHeight" or "PeakArea";
    public static bool UsesFirstBaseline(string? mode) => mode is "OnePoint" or "TwoPoint";

    public static void Validate(string? componentName, string? concentrationUnit, string? ordinateMode, string? baselineMode,
        Action<bool, string, string> check)
    {
        if (componentName?.Contains('\0') == true)
            check(false, "quant.componentName", "分析物名称不能包含空字符。");
        else
            check(!string.IsNullOrWhiteSpace(componentName) && componentName.Length <= 200,
                "quant.componentName", "请输入 1–200 字的分析物名称。");
        check(concentrationUnit is "ng/µL" or "mg/mL" or "µg/mL" or "mg/L" or "mol/L" or "ppm" or "%",
            "quant.concentrationUnit", "请选择浓度单位。");
        check(ordinateMode is "Wavelength" or "PeakHeight" or "PeakArea", "quant.ordinateMode", "请选择有效信号类型。");
        check(baselineMode is "None" or "OnePoint" or "TwoPoint", "quant.baselineMode", "请选择有效基线模式。");
    }
}
