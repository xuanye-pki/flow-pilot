using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class WavelengthQuantRules
{
    public static void Validate(WavelengthQuantMethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        var start = Resolve(configuration.AnalyticalWavelengthId, "analyticalWavelengthId", "定量波长", true);
        if (configuration.Quant is not { } quant) return; // Historic drafts carried only the primary ID.

        QuantAnalysisRules.Validate(quant.ComponentName, quant.ConcentrationUnit, quant.OrdinateMode, quant.BaselineMode, Reject);
        var peak = QuantAnalysisRules.IsPeak(quant.OrdinateMode);
        var end = Resolve(quant.SignalEndWavelengthId, "quant.signalEndWavelengthId", "信号结束波长", peak);
        if (peak && start is { } lo && end is { } hi)
            Reject(lo.WavelengthNm < hi.WavelengthNm, "quant.signalEndWavelengthId", "峰信号的结束波长必须大于起始波长。");
        Resolve(quant.BasePoint1WavelengthId, "quant.basePoint1WavelengthId", "基线点 1", QuantAnalysisRules.UsesFirstBaseline(quant.BaselineMode));
        Resolve(quant.BasePoint2WavelengthId, "quant.basePoint2WavelengthId", "基线点 2", quant.BaselineMode == "TwoPoint");
        return;

        MethodWavelength? Resolve(Guid? id, string field, string label, bool required)
        {
            if (!required && id is null) return null;
            var row = id is { } target && target != Guid.Empty
                ? configuration.Wavelengths?.FirstOrDefault(item => item?.Id == target) : null;
            Reject(row is not null, field, $"{label}必须引用当前方法中已有的离散波长点，请重新选择。");
            return row;
        }

        void Reject(bool valid, string field, string message)
        {
            if (!valid) issues.Add(new("configuration." + field, "InvalidWavelengthQuantField", message));
        }
    }
}
