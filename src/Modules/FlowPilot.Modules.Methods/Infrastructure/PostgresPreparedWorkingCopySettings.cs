using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    private static MethodConfiguration? ApplyPreparedWorkingCopySettings(MethodConfiguration exact, MethodConfiguration submitted,
        MethodPreparedWorkingCopySettingsEdits edits)
    {
        if (edits is { Calibration: null, Scan: null, Wavelength: null })
            return null;
        if (edits.Calibration is { } options)
        {
            if (CalibrationOf(exact) is not { } baseline || CalibrationOf(submitted) is not { } working ||
                (!options.EditType && !options.EditR2Limit && !options.EditStandardTolerance && !options.EditControlTolerance) ||
                (options.EditType && baseline.Type == working.Type) ||
                (options.EditR2Limit && (!baseline.CheckR2 || baseline.R2Limit == working.R2Limit)) ||
                (options.EditStandardTolerance && (!baseline.CheckStandardTolerance || baseline.StandardTolerance == working.StandardTolerance)) ||
                (options.EditControlTolerance && (!baseline.CheckControlTolerance || baseline.ControlTolerance == working.ControlTolerance)))
                return null;
            var withCalibration = WithCalibration(exact, baseline with
            {
                Type = options.EditType ? working.Type : baseline.Type,
                R2Limit = options.EditR2Limit ? working.R2Limit : baseline.R2Limit,
                StandardTolerance = options.EditStandardTolerance ? working.StandardTolerance : baseline.StandardTolerance,
                ControlTolerance = options.EditControlTolerance ? working.ControlTolerance : baseline.ControlTolerance,
            });
            if (withCalibration is null) return null;
            exact = withCalibration;
        }
        if (edits.Scan is { } scan)
        {
            if (exact is not ScanningQuantMethodConfiguration { Acquisition: { } a, Quant: { } q } baseline ||
                submitted is not ScanningQuantMethodConfiguration { Acquisition: { } b, Quant: { } p } working)
                return null;
            if (!scan.EditInterval && !scan.EditSpeed && !scan.EditOrdinateMode && !scan.EditSignalStart && !scan.EditSignalEnd &&
                !scan.EditBaselineMode && !scan.EditBasePoint1 && !scan.EditBasePoint2)
                return null;
            var ordinate = scan.EditOrdinateMode ? p.OrdinateMode : q.OrdinateMode;
            var baselineMode = scan.EditBaselineMode ? p.BaselineMode : q.BaselineMode;
            if ((scan.EditInterval && a.IntervalNm == b.IntervalNm) || (scan.EditSpeed && a.SpeedNmPerMin == b.SpeedNmPerMin) ||
                (scan.EditOrdinateMode && q.OrdinateMode == p.OrdinateMode) ||
                (scan.EditBaselineMode && q.BaselineMode == p.BaselineMode) ||
                (scan.EditSignalStart && (baseline.AnalyticalWavelengthNm == working.AnalyticalWavelengthNm ||
                 !ScanningQuantDecimalWire.TryDecimal(p.SignalStartNm, out var signal) || signal != working.AnalyticalWavelengthNm)) ||
                (scan.EditSignalEnd && (!QuantAnalysisRules.IsPeak(ordinate) || q.SignalEndNm == p.SignalEndNm)) ||
                (scan.EditBasePoint1 && (!QuantAnalysisRules.UsesFirstBaseline(baselineMode) || q.BasePoint1Nm == p.BasePoint1Nm)) ||
                (scan.EditBasePoint2 && (baselineMode != "TwoPoint" || q.BasePoint2Nm == p.BasePoint2Nm)))
                return null;
            exact = baseline with
            {
                Acquisition = a with { IntervalNm = scan.EditInterval ? b.IntervalNm : a.IntervalNm,
                    SpeedNmPerMin = scan.EditSpeed ? b.SpeedNmPerMin : a.SpeedNmPerMin },
                AnalyticalWavelengthNm = scan.EditSignalStart ? working.AnalyticalWavelengthNm : baseline.AnalyticalWavelengthNm,
                Quant = q with
                {
                    OrdinateMode = ordinate, BaselineMode = baselineMode,
                    SignalStartNm = scan.EditSignalStart ? p.SignalStartNm : q.SignalStartNm,
                    SignalEndNm = scan.EditSignalEnd ? p.SignalEndNm : q.SignalEndNm,
                    BasePoint1Nm = scan.EditBasePoint1 ? p.BasePoint1Nm : q.BasePoint1Nm,
                    BasePoint2Nm = scan.EditBasePoint2 ? p.BasePoint2Nm : q.BasePoint2Nm,
                },
            };
        }
        if (edits.Wavelength is { } wave)
        {
            if (!wave.EditAnalyticalWavelengthId || exact is not WavelengthQuantMethodConfiguration baseline ||
                submitted is not WavelengthQuantMethodConfiguration working ||
                baseline.AnalyticalWavelengthId == working.AnalyticalWavelengthId ||
                !baseline.Wavelengths.Any(row => row.Id == working.AnalyticalWavelengthId))
                return null;
            exact = baseline with { AnalyticalWavelengthId = working.AnalyticalWavelengthId };
        }
        return exact;
    }
}
