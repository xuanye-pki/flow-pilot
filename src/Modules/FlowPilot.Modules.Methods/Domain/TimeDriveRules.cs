using System.Numerics;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class TimeDriveRules
{
    internal const int MaximumPointCount = 59_990;

    internal static int? Validate(TimeDriveMethodConfiguration time, List<MethodValidationIssue> issues)
    {
        void Error(string field, string message) =>
            issues.Add(new($"configuration.{field}", "InvalidTimeDriveSetting", message));

        if (time.WavelengthNm is < 190 or > 1100) Error("wavelengthNm", "波长必须在 190 到 1100 nm 之间。");
        if (time.DurationDisplayUnit is not (null or "s" or "min" or "h")) Error("durationDisplayUnit", "选择秒、分或小时。");
        if (time.DurationSeconds <= 0) Error("durationSeconds", "时长必须大于 0 s。");

        var native = time.InstrumentModel == MethodConfigurationRules.ScanModel;
        var intervalValid = native ? time.IntervalSeconds is >= 0.05m and <= 60 : time.IntervalSeconds is >= 1 and <= 100;
        if (!intervalValid) Error("intervalSeconds", native ? "采样间隔必须在 0.05–60 s 之间。" : "采样间隔必须在 1–100 s 之间。");
        if (time.ResponseSeconds <= 0 || intervalValid && time.ResponseSeconds > time.IntervalSeconds)
            Error("responseSeconds", "响应时间必须大于 0 s 且不超过采样间隔。");

        int? count = null;
        var step = intervalValid ? ScaleSeconds(time.IntervalSeconds) : BigInteger.Zero;
        if (intervalValid && time.DurationSeconds > 0)
        {
            // Schedule starts at zero; no recorded measurements are inferred.
            var scheduled = ScaleSeconds(time.DurationSeconds) / step + 1;
            if (scheduled < 3 || scheduled > MaximumPointCount)
                Error("durationSeconds", "时间序列必须包含 3–59,990 个采样点（含 0 s）。");
            else
                count = (int)scheduled;
        }

        void Window(string startField, decimal? start, string endField, decimal? end, int minimum)
        {
            if (start is null or < 0 || time.DurationSeconds > 0 && start > time.DurationSeconds)
                Error(startField, "起点必须位于本次采集时长内。");
            else if (time.DurationSeconds > 0 && end is >= 0 && end <= start)
                Error(startField, "起点必须早于终点。");
            else if (end is null || end <= start || time.DurationSeconds > 0 && end > time.DurationSeconds)
                Error(endField, "终点必须大于起点且不超过采集时长。");
            else if (count is not null)
            {
                var first = BigInteger.DivRem(ScaleSeconds(start.Value), step, out var remainder);
                if (!remainder.IsZero) first++;
                if (ScaleSeconds(end.Value) / step - first + 1 < minimum)
                    Error(endField, minimum == 2 ? "斜率区间必须包含至少两个采样点。" : "基线区间内没有采样点。");
            }
        }

        if (time.Rate is not { } rate) return count;
        void Text(string field, string? value, int max, bool required)
        {
            if (value is not null && (value.Length > max || value.Contains('\0')))
                Error(field, $"不能包含空字符，且最多 {max} 字符。");
            else if (required && string.IsNullOrWhiteSpace(value))
                Error(field, "请输入结果名称或单位。");
        }

        var slope = rate.Mode == "Slope";
        var endpoint = rate.Mode == "Endpoint";
        var enzyme = slope && rate.CalculateEnzyme;
        var substrate = endpoint && rate.CalculateSubstrate;
        Text("rate.enzymeName", rate.EnzymeName, 120, enzyme);
        Text("rate.enzymeUnit", rate.EnzymeUnit, 40, enzyme);
        Text("rate.substrateName", rate.SubstrateName, 120, substrate);
        Text("rate.substrateUnit", rate.SubstrateUnit, 40, substrate);
        if (rate.Mode is not ("None" or "Slope" or "Endpoint")) Error("rate.mode", "选择支持的速率分析模式。");
        if (rate.EndpointMode is not (null or "Automatic" or "Manual" or "BaselineCorrected") ||
            endpoint && rate.EndpointMode is null)
            Error("rate.endpointMode", "选择支持的终点模式。");
        if (slope)
            Window("rate.startSeconds", rate.StartSeconds, "rate.endSeconds", rate.EndSeconds, 2);
        if (slope && rate.UseBaseline || endpoint && rate.EndpointMode == "BaselineCorrected")
            Window("rate.baselineStartSeconds", rate.BaselineStartSeconds, "rate.baselineEndSeconds", rate.BaselineEndSeconds, 1);
        if (endpoint && rate.EndpointMode == "Manual" &&
            (rate.EndpointSeconds is null or < 0 || time.DurationSeconds > 0 && rate.EndpointSeconds > time.DurationSeconds))
            Error("rate.endpointSeconds", "手动终点必须位于本次采集时长内。");
        if (enzyme && rate.EnzymeFactor is not (>= 0.000001m and <= 100_000))
            Error("rate.enzymeFactor", "酶活性系数必须在 0.000001–100,000 之间。");
        if (substrate)
        {
            if (rate.SubstrateMolarMass is not (>= 1 and <= 10_000_000)) Error("rate.substrateMolarMass", "摩尔质量必须在 1–10,000,000 g/mol 之间。");
            if (rate.SubstratePathLengthCm is not (>= 0.1m and <= 100)) Error("rate.substratePathLengthCm", "光程必须在 0.1–100 cm 之间。");
            if (rate.SubstrateExtinction is not (> 0 and <= 1_000_000)) Error("rate.substrateExtinction", "消光系数必须大于 0 且不超过 1,000,000。");
        }
        return count;
    }

    // Decimal products can round near an exact sample boundary; integer arithmetic matches the editor.
    private static BigInteger ScaleSeconds(decimal seconds)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(seconds, bits);
        BigInteger coefficient = ((BigInteger)(uint)bits[2] << 64)
            | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        return (bits[3] < 0 ? -coefficient : coefficient) * BigInteger.Pow(10, 28 - ((bits[3] >> 16) & 0xff));
    }
}
