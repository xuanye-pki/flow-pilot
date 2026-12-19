using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodPeltierRules
{
    public static ReferenceTemperatureCapability? GetCapability(string model) => model switch
    {
        "Lambda 365+" or "Lambda 365" => new("PTCK", [1, 6]),
        "Lambda 45" => new("Routine", []),
        _ => null,
    };

    public static bool HasActiveTemperature(MethodConfiguration configuration) =>
        configuration.Accessories?.Peltier?.Enabled == true;

    public static void Validate(MethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        var peltier = configuration.Accessories?.Peltier;
        var capability = GetCapability(configuration.InstrumentModel);
        const string path = "configuration.accessories.peltier";
        void Check(bool valid, string field, string message, string code = "InvalidPeltierSetting")
        {
            if (!valid) issues.Add(new($"{path}.{field}", code, message));
        }

        // JSONB rejects NUL in dormant text too; only active modes impose semantic choices.
        if (peltier is not null)
        {
            Check(SafeText(peltier.Kind, 32), "kind", "温控类型不可含空字符。");
            Check(SafeText(peltier.Description, 1000), "description", "温控说明不可含空字符且最多 1000 字符。");
            Check(SafeText(peltier.Ptck?.Monitor, 100), "ptck.monitor", "温控通道不可含空字符。");
            Check(SafeText(peltier.Ptck?.Correction?.Probe, 100), "ptck.correction.probe", "温控探头不可含空字符。");
        }

        var routineControl = peltier is { Enabled: true, Kind: "Routine", Routine.TemperatureControl: true }
            && capability?.ControllerKind == "Routine";
        var rows = configuration.SampleTemplate?.Rows;
        for (var i = 0; i < (rows?.Count ?? 0); i++)
        {
            if (rows![i]?.TargetTemperatureCOverride is not { } temperature) continue;
            var rowPath = $"configuration.sampleTemplate.rows[{i}].targetTemperatureCOverride";
            if (!SafeText(temperature, 64))
                issues.Add(new(rowPath, "InvalidSampleTargetTemperature", "样品目标温度不可含空字符且最多 64 字符。"));
            else if (routineControl &&
                (!decimal.TryParse(temperature, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !Target(value)))
                issues.Add(new(rowPath, "InvalidSampleTargetTemperature", "样品目标温度应为默认值，或 −5 至 100 °C 的有效数字。"));
        }

        if (peltier?.Enabled != true) return;
        if (capability is null || peltier.Kind != capability.ControllerKind)
        {
            Check(false, "enabled", "此型号不提供所选温控附件的离线配置。", "UnsupportedTemperatureController");
            return;
        }

        if (peltier.Kind == "Routine")
        {
            Check(peltier.Routine is not null && peltier.Ptck is null, "routine", "必须使用 Routine 温控配置。");
            if (routineControl) Check(Target(peltier.TargetTemperatureC), "targetTemperatureC", "目标温度须为 −5 至 100 °C。");
            return;
        }

        Check(configuration.Accessories?.LinearCellChanger?.Enabled == true, "enabled",
            "PTCK 需要启用 1+1 或 6+1 线性池架。", "PtckRequiresCellChanger");
        Check(Target(peltier.TargetTemperatureC), "targetTemperatureC", "目标温度须为 −5 至 100 °C。");
        if (peltier.Ptck is not { } ptck || peltier.Routine is not null)
        {
            Check(false, "ptck", "必须使用 PTCK 温控配置。");
            return;
        }

        Check(ptck.ErrorRangeC is > 0 and <= 2, "ptck.errorRangeC", "允许误差须大于 0 且不超过 2 °C。");
        if (!ptck.Predicted)
        {
            Check(ptck.Monitor is "Block" or "Probe 1" or "Probe 2", "ptck.monitor", "请选择有效的监控通道。");
            return;
        }
        if (ptck.Correction is not { } correction)
        {
            Check(false, "ptck.correction", "预测模式需要配置温度校正。");
            return;
        }
        var bothBounds = Target(correction.StartC) && Target(correction.EndC);
        Check(Target(correction.StartC), "ptck.correction.startC", "校正起始温度须为 −5 至 100 °C。");
        Check(Target(correction.EndC) && (!bothBounds || correction.EndC > correction.StartC),
            "ptck.correction.endC", "校正结束温度须为 −5 至 100 °C 且高于起始温度。");
        Check(correction.IntervalC is > 0 and <= 105 &&
            (!bothBounds || correction.EndC <= correction.StartC || correction.IntervalC <= correction.EndC - correction.StartC),
            "ptck.correction.intervalC", "校正间隔须大于 0，且不能超过温度跨度。");
        Check(correction.ErrorRangeC is > 0 and <= 2, "ptck.correction.errorRangeC", "校正误差须大于 0 且不超过 2 °C。");
        Check(correction.Probe is "Probe 1" or "Probe 2", "ptck.correction.probe", "请选择有效的校正探头。");
        if (!correction.Precise) return;
        Check(correction.RateCPerMin is >= 0, "ptck.correction.rateCPerMin", "温度变化速率不能小于 0 °C/min。");
        Check(correction.HoldMinutes is >= 0 and <= 1000, "ptck.correction.holdMinutes", "保温时间须为 0 至 1000 min。");
        Check(correction.WaitMinutes is >= 0 and <= 1000, "ptck.correction.waitMinutes", "等待时间须为 0 至 1000 min。");
    }

    private static bool SafeText(string? text, int max) => text is null || (text.Length <= max && !text.Contains('\0'));
    private static bool Target(decimal? temperature) => temperature is >= -5 and <= 100;
}
