import { compareNumberDrafts } from '../../shared/ui/inputs/numberDraft';
import type { components } from '../../infrastructure/http/generated/schema';
import { exactCalibrationNumber, validCalibrationLimit, type CalibrationFields, type CalibrationSettings } from './calibrationDraft';
import { activeQuantWavelengths, type ScanningQuantConfiguration, type ScanningQuantDecimalText, type ScanningQuantFields } from './scanningQuantDraft';

export function preparedCalibrationSettingsPatch(saved: CalibrationSettings, working: CalibrationFields):
    { settings: CalibrationSettings; intent?: components['schemas']['MethodPreparedCalibrationSettingsEdits'] } | { reason: string } {
  const editType = working.type !== saved.type;
  const editR2Limit = working.r2Limit !== saved.r2Limit;
  const editStandardTolerance = working.standardTolerance !== saved.standardTolerance;
  const editControlTolerance = working.controlTolerance !== saved.controlTolerance;
  if (editType && !['MultiStandard', 'SingleStandard', 'Factor', 'SlopeIntercept'].includes(working.type))
    return { reason: '请选择受支持的校准类型。' };
  if (editType && working.type === 'SingleStandard') {
    const level = exactCalibrationNumber(working.standardLevel);
    if (!level || compareNumberDrafts(level, '0') !== 1)
      return { reason: '切换为单标准后，请在校准页选择一个非零正浓度标准水平，再另存。' };
  }
  if ((editR2Limit && (!saved.checkR2 || !validCalibrationLimit('r2Limit', working.r2Limit))) ||
      (editStandardTolerance && (!saved.checkStandardTolerance || !validCalibrationLimit('standardTolerance', working.standardTolerance))) ||
      (editControlTolerance && (!saved.checkControlTolerance || !validCalibrationLimit('controlTolerance', working.controlTolerance))))
    return { reason: '另存只接受已启用且有效的校准接受阈值；校准开关不在此范围。' };
  if (!editType && !editR2Limit && !editStandardTolerance && !editControlTolerance) return { settings: saved };
  return {
    settings: { ...saved, type: working.type, r2Limit: working.r2Limit,
      standardTolerance: working.standardTolerance, controlTolerance: working.controlTolerance },
    intent: { editType, editR2Limit, editStandardTolerance, editControlTolerance },
  };
}

export function preparedScanSettingsPatch(base: ScanningQuantConfiguration, parsed: ScanningQuantConfiguration,
  original: ScanningQuantDecimalText, exact: ScanningQuantDecimalText, saved: ScanningQuantFields, working: ScanningQuantFields):
    { configuration: ScanningQuantConfiguration; decimalText: ScanningQuantDecimalText;
      intent?: components['schemas']['MethodPreparedScanSettingsEdits'] } | { reason: string } {
  if (!base.quant || !parsed.quant) return { reason: '当前扫描定量配置不可另存这些设置。' };
  const active = activeQuantWavelengths(working);
  const wavelengthKeys = ['signalEndNm', 'basePoint1Nm', 'basePoint2Nm'] as const;
  if (wavelengthKeys.some(key => !active[key] && saved[key] !== working[key]))
    return { reason: '不能随另存更改未启用的信号结束波长或基线点。' };
  const editInterval = exact.intervalNm !== original.intervalNm;
  const editSpeed = exact.speedNmPerMin !== original.speedNmPerMin;
  const editOrdinateMode = parsed.quant.ordinateMode !== base.quant.ordinateMode;
  const editBaselineMode = parsed.quant.baselineMode !== base.quant.baselineMode;
  const editSignalStart = exact.analyticalWavelengthNm !== original.analyticalWavelengthNm;
  if (!editSignalStart && parsed.quant.signalStartNm !== base.quant.signalStartNm && saved.signalStartNm !== working.signalStartNm)
    return { reason: '信号起点须明确更改精确定量波长，而不仅是数值写法。' };
  const editSignalEnd = active.signalEndNm && saved.signalEndNm !== working.signalEndNm && base.quant.signalEndNm !== parsed.quant.signalEndNm;
  const editBasePoint1 = active.basePoint1Nm && saved.basePoint1Nm !== working.basePoint1Nm && base.quant.basePoint1Nm !== parsed.quant.basePoint1Nm;
  const editBasePoint2 = active.basePoint2Nm && saved.basePoint2Nm !== working.basePoint2Nm && base.quant.basePoint2Nm !== parsed.quant.basePoint2Nm;
  const intent = { editInterval, editSpeed, editOrdinateMode, editSignalStart, editSignalEnd, editBaselineMode, editBasePoint1, editBasePoint2 };
  if (!Object.values(intent).some(Boolean)) return { configuration: base, decimalText: original };
  return {
    configuration: { ...base,
      acquisition: { ...base.acquisition,
        ...(editInterval ? { intervalNm: parsed.acquisition.intervalNm } : {}),
        ...(editSpeed ? { speedNmPerMin: parsed.acquisition.speedNmPerMin } : {}) },
      ...(editSignalStart ? { analyticalWavelengthNm: parsed.analyticalWavelengthNm } : {}),
      quant: { ...base.quant,
        ...(editOrdinateMode ? { ordinateMode: parsed.quant.ordinateMode } : {}),
        ...(editSignalStart ? { signalStartNm: parsed.quant.signalStartNm } : {}),
        ...(editSignalEnd ? { signalEndNm: parsed.quant.signalEndNm } : {}),
        ...(editBaselineMode ? { baselineMode: parsed.quant.baselineMode } : {}),
        ...(editBasePoint1 ? { basePoint1Nm: parsed.quant.basePoint1Nm } : {}),
        ...(editBasePoint2 ? { basePoint2Nm: parsed.quant.basePoint2Nm } : {}) },
    },
    decimalText: { ...original,
      ...(editInterval ? { intervalNm: exact.intervalNm } : {}),
      ...(editSpeed ? { speedNmPerMin: exact.speedNmPerMin } : {}),
      ...(editSignalStart ? { analyticalWavelengthNm: exact.analyticalWavelengthNm } : {}) },
    intent,
  };
}
