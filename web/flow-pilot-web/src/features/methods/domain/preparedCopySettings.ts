import { i18n } from '../../../shared/i18n';
import { compareNumberDrafts } from '../../../shared/ui/inputs/numberDraft';
import type {
  MethodPreparedCalibrationSettingsEdits,
  MethodPreparedScanSettingsEdits,
  MethodPreparedWaveAnalysisEdits,
} from '../api/methodContractTypes';
import { exactCalibrationNumber, validCalibrationLimit, type CalibrationFields, type CalibrationSettings } from './calibrationDraft';
import { activeQuantWavelengths, type ScanningQuantConfiguration, type ScanningQuantDecimalText, type ScanningQuantFields } from './scanningQuantDraft';
import { firstBaseline, type WavelengthQuantSettings } from './wavelengthQuantDraft';

export function preparedCalibrationSettingsPatch(saved: CalibrationSettings, working: CalibrationFields):
    { settings: CalibrationSettings; intent?: MethodPreparedCalibrationSettingsEdits } | { reason: string } {
  const editType = working.type !== saved.type;
  const editR2Limit = working.r2Limit !== saved.r2Limit;
  const editStandardTolerance = working.standardTolerance !== saved.standardTolerance;
  const editControlTolerance = working.controlTolerance !== saved.controlTolerance;
  if (editType && !['MultiStandard', 'SingleStandard', 'Factor', 'SlopeIntercept'].includes(working.type))
    return { reason: i18n.t('methods:preparedCopy.unsupportedCalibrationType') };
  if (editType && working.type === 'SingleStandard') {
    const level = exactCalibrationNumber(working.standardLevel);
    if (!level || compareNumberDrafts(level, '0') !== 1)
      return { reason: i18n.t('methods:preparedCopy.singleStandardPositiveLevel') };
  }
  if ((editR2Limit && (!saved.checkR2 || !validCalibrationLimit('r2Limit', working.r2Limit))) ||
      (editStandardTolerance && (!saved.checkStandardTolerance || !validCalibrationLimit('standardTolerance', working.standardTolerance))) ||
      (editControlTolerance && (!saved.checkControlTolerance || !validCalibrationLimit('controlTolerance', working.controlTolerance))))
    return { reason: i18n.t('methods:preparedCopy.enabledLimitsOnly') };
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
      intent?: MethodPreparedScanSettingsEdits } | { reason: string } {
  if (!base.quant || !parsed.quant) return { reason: i18n.t('methods:preparedCopy.scanConfigUnavailable') };
  const active = activeQuantWavelengths(working);
  const wavelengthKeys = ['signalEndNm', 'basePoint1Nm', 'basePoint2Nm'] as const;
  if (wavelengthKeys.some(key => !active[key] && saved[key] !== working[key]))
    return { reason: i18n.t('methods:preparedCopy.inactiveWavelengthChanged') };
  const editInterval = exact.intervalNm !== original.intervalNm;
  const editSpeed = exact.speedNmPerMin !== original.speedNmPerMin;
  const editOrdinateMode = parsed.quant.ordinateMode !== base.quant.ordinateMode;
  const editBaselineMode = parsed.quant.baselineMode !== base.quant.baselineMode;
  const editSignalStart = exact.analyticalWavelengthNm !== original.analyticalWavelengthNm;
  if (!editSignalStart && parsed.quant.signalStartNm !== base.quant.signalStartNm && saved.signalStartNm !== working.signalStartNm)
    return { reason: i18n.t('methods:preparedCopy.signalStartMustChange') };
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

export function preparedWaveAnalysisPatch(saved: WavelengthQuantSettings, working: WavelengthQuantSettings, allowTransitions: boolean):
    { settings: WavelengthQuantSettings; intent?: MethodPreparedWaveAnalysisEdits } | { reason: string } {
  const editBaselineMode = saved.baselineMode !== working.baselineMode;
  const editBasePoint1 = saved.basePoint1WavelengthId !== working.basePoint1WavelengthId;
  const editBasePoint2 = saved.basePoint2WavelengthId !== working.basePoint2WavelengthId;
  const editOrdinateMode = saved.ordinateMode !== working.ordinateMode;
  const editSignalEnd = saved.signalEndWavelengthId !== working.signalEndWavelengthId;
  const peak = working.ordinateMode === 'PeakHeight' || (allowTransitions && working.ordinateMode === 'PeakArea');
  if ((editBaselineMode && !firstBaseline(working.baselineMode) && !(allowTransitions && working.baselineMode === 'None')) ||
      (editBasePoint1 && !firstBaseline(working.baselineMode)) ||
      (editBasePoint2 && working.baselineMode !== 'TwoPoint') ||
      (editOrdinateMode && !peak && !(allowTransitions && working.ordinateMode === 'Wavelength')) ||
      (editSignalEnd && !peak))
    return { reason: allowTransitions
      ? i18n.t('methods:preparedCopy.waveAnalysisWithTransitions')
      : i18n.t('methods:preparedCopy.waveAnalysisLimited') };
  const intent = { editBaselineMode, editBasePoint1, editBasePoint2, editOrdinateMode, editSignalEnd };
  if (!Object.values(intent).some(Boolean)) return { settings: saved };
  return { settings: { ...saved,
    ...(editBaselineMode ? { baselineMode: working.baselineMode } : {}),
    ...(editBasePoint1 ? { basePoint1WavelengthId: working.basePoint1WavelengthId } : {}),
    ...(editBasePoint2 ? { basePoint2WavelengthId: working.basePoint2WavelengthId } : {}),
    ...(editOrdinateMode ? { ordinateMode: working.ordinateMode } : {}),
    ...(editSignalEnd ? { signalEndWavelengthId: working.signalEndWavelengthId } : {}),
  }, intent };
}
