using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodThermalRampRules
{
    private const string Path = "configuration.ramp";

    public static bool SupportsOfflineConfiguration(string model) =>
        model is "Lambda 365+" or "Lambda 365" or "Lambda 45";

    public static void Validate(IReadOnlyList<MethodThermalRampStage>? ramp, List<MethodValidationIssue> issues)
    {
        if (ramp is not { Count: > 0 and <= 100 })
        {
            issues.Add(new(Path, "InvalidThermalRampCount", "温度程序需要 1 到 100 个阶段。"));
            return;
        }

        var ids = new HashSet<Guid>();
        for (var i = 0; i < ramp.Count; i++)
        {
            var row = ramp[i];
            void Check(bool condition, string field, string message)
            {
                if (!condition)
                    issues.Add(new($"{Path}[{i}].{field}", "InvalidThermalRampField", $"阶段 {i + 1}：{message}"));
            }

            Check(row is not null && row.Id != Guid.Empty && ids.Add(row.Id), "id", "需要唯一阶段标识。");
            if (row is null) continue;
            Check(row.TargetTemperatureC is >= -5m and <= 100m, "targetTemperatureC", "终止温度须为 -5 到 100 °C。");
            Check(row.RampRateCPerMin is > 0m and <= 100m, "rampRateCPerMin", "速率须大于 0 且不超过 100 °C/min。");

            // Pre-editor records had only end/rate/hold. Do not manufacture missing fields for history or readback.
            if (row is { StartTemperatureC: null, IntervalTemperatureC: null, ToleranceTemperatureC: null, WaitSeconds: null, Cycles: null })
            {
                Check(row.HoldSeconds is null or (>= 0m and <= 3600m), "holdSeconds", "保温须为 0 到 60 分钟。");
                continue;
            }

            Check(row.StartTemperatureC is >= -5m and <= 100m, "startTemperatureC", "起始温度须为 -5 到 100 °C。");
            Check(row.IntervalTemperatureC is > 0m, "intervalTemperatureC", "采点间隔须大于 0 °C。");
            if (row is { StartTemperatureC: >= -5m and <= 100m, TargetTemperatureC: >= -5m and <= 100m, IntervalTemperatureC: > 0m })
                Check(row.IntervalTemperatureC <= Math.Abs(row.TargetTemperatureC - row.StartTemperatureC.Value),
                    "intervalTemperatureC", "采点间隔不能超过升降温范围。");
            Check(row.ToleranceTemperatureC is >= .1m and <= 2m, "toleranceTemperatureC", "容差须为 0.1 到 2 °C。");
            if (row is { ToleranceTemperatureC: >= .1m and <= 2m, IntervalTemperatureC: > 0m })
                Check(row.ToleranceTemperatureC < row.IntervalTemperatureC, "toleranceTemperatureC", "容差须小于采点间隔。");
            Check(row.WaitSeconds is >= 0m and <= 3600m, "waitSeconds", "等待须为 0 到 60 分钟。");
            Check(row.HoldSeconds is >= 0m and <= 3600m, "holdSeconds", "保温须为 0 到 60 分钟。");
            Check(row.Cycles is >= 1 and <= 100, "cycles", "循环次数须为 1 到 100 的整数。");
        }
    }
}
