import { i18n } from '../../../shared/i18n';
import { shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import { consistentTimeDriveProjection, defaultTimeDrive, timeDriveFieldsFromConfiguration } from '../domain/timeDriveDraft';
import { defaultWavelengthQuant, fieldsFromWavelengthQuant } from '../domain/wavelengthQuantDraft';
import { calibrationFields } from '../domain/calibrationDraft';
import { defaultScanningQuant, fieldsFromQuant, hasConsistentQuantProjection } from '../domain/scanningQuantDraft';
import { consistentThermalProjection, defaultThermalStage, supportsOfflineThermal, thermalDraftFrom } from '../domain/thermalRamp';
import { cycleFieldsFromSettings, defaultCycleFields } from '../domain/scanCycleDraft';
import { defaultWavelengthProgramRows, normalizeWavelengthDecimal } from '../domain/wavelengthProgram';
import { consistentPeltierProjection, peltierProjectionInputs } from '../domain/methodTemperature';
import { consistentAutoSamplerProjection } from '../domain/methodAutoSampler';
import { consistentSipperProjection } from '../domain/methodFluidics';
import type {
  Lambda35PeakCapabilities,
  MethodOpticsSettings,
  MethodSopSettings,
  MpWavelengthScanParameters,
  ReferenceScanProfile,
  WavelengthScanMethodDetail,
} from '../api/methodContractTypes';
import {
  nativeScanModel,
  newMethodModels,
  scanConfiguration,
  scanModels,
  UnsupportedMethodEditorError,
  type EditableMethodConfiguration,
  type EditableMethodDetail,
  type EquationTextDraft,
  type MethodFormFields,
  type NewMethodDraft,
} from './methodEditorTypes';

const getPeltierPrecisionUnavailable = () => i18n.t('methods:store.peltierPrecisionUnavailable');
const getSamplerPrecisionUnavailable = () => i18n.t('methods:store.samplerPrecisionUnavailable');
const getSipperPrecisionUnavailable = () => i18n.t('methods:store.sipperPrecisionUnavailable');

function hasSipperPrecision(detail: WavelengthScanMethodDetail) {
  return consistentSipperProjection(detail.configuration.accessories?.sipper, detail.sipperDecimalText);
}

function accessoryPrecisionIssue(detail: WavelengthScanMethodDetail) {
  if (!hasSipperPrecision(detail)) return getSipperPrecisionUnavailable();
  if (!consistentAutoSamplerProjection(detail.configuration.accessories?.legacyAutoSampler, detail.autoSamplerDecimalText))
    return getSamplerPrecisionUnavailable();
  if (!consistentPeltierProjection(detail.configuration.accessories?.peltier, detail.peltierDecimalText))
    return getPeltierPrecisionUnavailable();
}

function readEditableDetail(detail: WavelengthScanMethodDetail, requirePrecision = Boolean(detail.methodId)): EditableMethodDetail {
  const config = detail.configuration;
  const precisionIssue = requirePrecision ? accessoryPrecisionIssue(detail) : undefined;
  if (precisionIssue) throw new UnsupportedMethodEditorError(precisionIssue);
  if (config.methodType === 'ScanningQuant' && config.acquisition && scanModels.some(model => model === config.instrumentModel)) {
    if (requirePrecision && !hasConsistentQuantProjection(config, detail.scanningQuantDecimalText))
      throw new UnsupportedMethodEditorError(i18n.t('methods:store.quantPrecisionUnavailable'));
    return { ...detail, configuration: config };
  }
  if (config.methodType === 'ThermalDenaturation' && supportsOfflineThermal(config.instrumentModel) && Array.isArray(config.ramp)) {
    if (requirePrecision && !consistentThermalProjection(config, detail.thermalDecimalText))
      throw new UnsupportedMethodEditorError(i18n.t('methods:store.thermalPrecisionUnavailable'));
    return { ...detail, configuration: config };
  }
  if ((config.methodType === 'WavelengthProgram' || config.methodType === 'WavelengthQuant') && scanModels.some(model => model === config.instrumentModel) && Array.isArray(config.wavelengths)) {
    const projection = detail.wavelengthDecimalText ?? [];
    const exact = new Map(projection.map(row => [row.id, row.text]));
    if (requirePrecision && (projection.length !== config.wavelengths.length || exact.size !== projection.length ||
        config.wavelengths.some(row => {
          const text = exact.get(row.id);
          return typeof text !== 'string' || normalizeWavelengthDecimal(text) !== text || Number(text) !== row.wavelengthNm;
        })))
      throw new UnsupportedMethodEditorError(i18n.t('methods:store.wavelengthPrecisionUnavailable'));
    return { ...detail, configuration: config };
  }
  if (config.methodType === 'TimeDrive' && scanModels.some(model => model === config.instrumentModel)) {
    if (requirePrecision && !consistentTimeDriveProjection(config, detail.timeDriveDecimalText))
      throw new UnsupportedMethodEditorError(i18n.t('methods:store.timeDrivePrecisionUnavailable'));
    return { ...detail, configuration: config };
  }
  if (config.methodType === 'Scan' && scanModels.some((model) => model === config.instrumentModel)
      && (config.instrumentModel === nativeScanModel
        ? config.acquisition && !config.referenceAcquisition
        : config.referenceAcquisition && !config.acquisition))
    return { ...detail, configuration: config };
  throw new UnsupportedMethodEditorError();
}

function firstEquationNameIssue(draft: EquationTextDraft, nameChanged: boolean, variableChanged: boolean): EquationTextDraft['nameIssue'] {
  const { name, variableName, configuration, step } = draft;
  // Wire constraints match MethodProcessingRules; UV-Touch also compares enabled Equation names in both chains.
  const siblings = step.enabled ? [...configuration.preProcessChain, ...configuration.postProcessChain].filter(other =>
    other !== step && other.enabled && other.type === 'Equation') : [];
  const folded = (value: string) => value.trim().toLowerCase();
  if (nameChanged) {
    if (name.length > 100 || name.includes('\0') || !/\P{White_Space}/u.test(name))
      return { field: 'name', message: 'Enter an Equation name of 1–100 characters, without NUL.' };
    if (siblings.some(other => folded(other.name ?? '') === folded(name)))
      return { field: 'name', message: 'This Equation name is already used by an enabled step.' };
  }
  if (variableChanged) {
    if (variableName.length > 100 || !/^[A-Za-z_]/u.test(variableName) || /[^A-Za-z0-9_]/u.test(variableName))
      return { field: 'variableName', message: 'Use 1–100 letters, digits or underscores, starting with a letter or underscore.' };
    if (siblings.some(other => folded(other.parameters.variableName ?? '') === folded(variableName)))
      return { field: 'variableName', message: 'This output variable is already used by an enabled Equation.' };
  }
}

const defaultReferenceScanAcquisition = {
  startWavelengthNm: 200,
  endWavelengthNm: 400,
  intervalNm: 1,
  speedNmPerMin: 480,
  measurementMode: 'Absorbance',
  slitBandwidthNm: 1,
  uvLampEnabled: true,
  visibleLampEnabled: true,
  lampSwitchWavelengthNm: 319.2,
};

export function adaptConfigurationForModel(
  configuration: WavelengthScanMethodDetail['configuration'],
  targetModel: (typeof newMethodModels)[number],
): { configuration: EditableMethodConfiguration; droppedItems: string[] } {
  if (configuration.instrumentModel === targetModel) {
    return { configuration: configuration as EditableMethodConfiguration, droppedItems: [] };
  }
  const droppedItems: string[] = [];
  let next = { ...configuration, instrumentModel: targetModel } as EditableMethodConfiguration;

  if (next.methodType === 'Scan') {
    const switchingToNative = targetModel === nativeScanModel && Boolean(next.referenceAcquisition);
    const switchingToReference = targetModel !== nativeScanModel && Boolean(next.acquisition);
    if (switchingToNative) {
      droppedItems.push('Reference scan profile (reset to Lambda 35 Peak defaults)');
      const { referenceAcquisition: _ref, ...rest } = next;
      next = { ...rest, acquisition: { ...defaultParameters } } as EditableMethodConfiguration;
    } else if (switchingToReference) {
      droppedItems.push('Native scan profile (reset to reference scan defaults)');
      const { acquisition: _acq, ...rest } = next;
      next = { ...rest, referenceAcquisition: { ...defaultReferenceScanAcquisition } } as EditableMethodConfiguration;
    }
  } else if (next.optics) {
    const isNativeTarget = targetModel === nativeScanModel;
    const allowedSlits = isNativeTarget ? [0.5, 1, 2, 4] : [0.5, 1, 2, 5, 20];
    const defaultSlit = isNativeTarget ? 2 : 1;
    let optics = { ...next.optics };
    let changed = false;
    if (!allowedSlits.includes(optics.slitBandwidthNm)) {
      droppedItems.push(`Slit bandwidth ${optics.slitBandwidthNm} nm (reset to ${defaultSlit} nm)`);
      optics = { ...optics, slitBandwidthNm: defaultSlit };
      changed = true;
    }
    if (optics.uvLampEnabled && optics.visibleLampEnabled && optics.lampSwitchWavelengthNm != null) {
      const nm = optics.lampSwitchWavelengthNm;
      if (isNativeTarget && (!Number.isInteger(nm) || nm < 280 || nm > 450)) {
        droppedItems.push(`Lamp switch wavelength ${nm} nm (reset to 340 nm)`);
        optics = { ...optics, lampSwitchWavelengthNm: 340 };
        changed = true;
      } else if (!isNativeTarget && (nm < 290 || nm > 370 || Math.round(nm * 10) !== nm * 10)) {
        droppedItems.push(`Lamp switch wavelength ${nm} nm (reset to 319.2 nm)`);
        optics = { ...optics, lampSwitchWavelengthNm: 319.2 };
        changed = true;
      }
    }
    if (changed) next = { ...next, optics } as EditableMethodConfiguration;
  }

  if (next.methodType === 'TimeDrive') {
    if (targetModel !== nativeScanModel && next.intervalSeconds < 1) {
      droppedItems.push(`TimeDrive interval ${next.intervalSeconds} s (adjusted to 1 s)`);
      next = {
        ...next,
        intervalSeconds: 1,
        responseSeconds: Math.min(next.responseSeconds, 1),
      };
    } else if (targetModel === nativeScanModel && next.intervalSeconds > 60) {
      droppedItems.push(`TimeDrive interval ${next.intervalSeconds} s (adjusted to 60 s)`);
      next = { ...next, intervalSeconds: 60 };
    }
  }

  if (next.accessories) {
    const nextAccessories = { ...next.accessories };
    if (nextAccessories.peltier) {
      droppedItems.push('Peltier temperature control');
      delete nextAccessories.peltier;
    }
    if (nextAccessories.legacyAutoSampler) {
      droppedItems.push('Legacy AutoSampler');
      delete nextAccessories.legacyAutoSampler;
    }
    if (nextAccessories.sipper) {
      droppedItems.push('Sipper');
      delete nextAccessories.sipper;
    }
    if (nextAccessories.stirrer) {
      droppedItems.push('Stirrer');
      delete nextAccessories.stirrer;
    }
    if (nextAccessories.linearCellChanger) {
      droppedItems.push('Linear Cell Changer');
      delete nextAccessories.linearCellChanger;
    }
    next = {
      ...next,
      accessories: Object.keys(nextAccessories).length > 0 ? nextAccessories : undefined,
    } as EditableMethodConfiguration;
  }

  return { configuration: next, droppedItems };
}

// Mirrors the server's MpWavelengthScanMethodRules.DefaultParameters for drafts not yet persisted.
const defaultParameters: MpWavelengthScanParameters = {
  startWavelengthNm: 600,
  endWavelengthNm: 400,
  intervalNm: 1,
  scanSpeedCode: 7,
  measurementMode: 'Absorbance',
  slitBandwidthNm: 2,
  uvLampEnabled: true,
  visibleLampEnabled: true,
  lampSwitchWavelengthNm: 340,
};

function unsavedDetail(draft: NewMethodDraft, capabilities: Lambda35PeakCapabilities, profile: ReferenceScanProfile | null): EditableMethodDetail {
  const program = draft.methodType === 'WavelengthProgram';
  const quant = draft.methodType === 'ScanningQuant';
  const thermal = draft.methodType === 'ThermalDenaturation';
  const thermalModel = draft.configuration?.instrumentModel ?? draft.instrumentModel;
  if (thermal && (!thermalModel || !supportsOfflineThermal(thermalModel)))
    throw new UnsupportedMethodEditorError(i18n.t('methods:store.thermalModelUnsupported'));
  if (draft.configuration?.methodType === 'ThermalDenaturation' &&
      !consistentThermalProjection(draft.configuration, draft.thermalDecimalText))
    throw new UnsupportedMethodEditorError(i18n.t('methods:store.thermalSourcePrecisionMissing'));
  const discreteQuant = draft.methodType === 'WavelengthQuant';
  return {
    methodId: '',
    methodCode: '',
    name: draft.name,
    description: draft.description ?? null,
    acquisitionType: draft.methodType !== 'Scan' || profile ? null : capabilities.acquisitionType,
    methodType: draft.methodType,
    draftVersion: 0,
    configuration: draft.configuration ? structuredClone(draft.configuration) : thermal ? {
      methodType: 'ThermalDenaturation', schemaVersion: 1, instrumentModel: thermalModel!,
      wavelengthNm: 260, ramp: [defaultThermalStage()],
    } : program ? {
      methodType: 'WavelengthProgram', schemaVersion: 1, instrumentModel: draft.instrumentModel ?? nativeScanModel,
      wavelengths: defaultWavelengthProgramRows(),
    } : draft.methodType === 'TimeDrive' ? defaultTimeDrive(draft.instrumentModel ?? nativeScanModel) : quant ? defaultScanningQuant(draft.instrumentModel ?? nativeScanModel) : discreteQuant ? defaultWavelengthQuant(draft.instrumentModel ?? nativeScanModel) : profile ? {
      methodType: 'Scan',
      schemaVersion: 1,
      instrumentModel: profile.targetModel,
      referenceAcquisition: profile.defaults,
      use100Baseline: true,
    } : scanConfiguration(defaultParameters),
    effectiveLampSwitchWavelengthNm: null,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    createdAtUtc: '',
    updatedAtUtc: '',
    folderId: draft.folderId,
    origin: draft.origin,
    ...(draft.scanningQuantDecimalText ? { scanningQuantDecimalText: { ...draft.scanningQuantDecimalText } } : {}),
    ...(draft.wavelengthDecimalText ? { wavelengthDecimalText: draft.wavelengthDecimalText.map(row => ({ ...row })) } : {}),
    ...(draft.timeDriveDecimalText ? { timeDriveDecimalText: draft.timeDriveDecimalText.map(row => ({ ...row })) } : {}),
    ...(draft.thermalDecimalText ? { thermalDecimalText: structuredClone(draft.thermalDecimalText) } : {}),
    ...(draft.sipperDecimalText ? { sipperDecimalText: structuredClone(draft.sipperDecimalText) } : {}),
    ...(draft.autoSamplerDecimalText ? { autoSamplerDecimalText: structuredClone(draft.autoSamplerDecimalText) } : {}),
    ...(draft.peltierDecimalText ? { peltierDecimalText: structuredClone(draft.peltierDecimalText) } : {}),
  };
}

const emptyFields: MethodFormFields = {
  ...defaultCycleFields,
  name: '',
  description: '',
  startWavelengthInput: '600',
  endWavelengthInput: '400',
  intervalInput: '1',
  scanSpeedCode: 7,
  measurementMode: 'Absorbance',
  use100Baseline: false,
  use0Baseline: false,
  slitBandwidthNm: 2,
  uvLampEnabled: true,
  visibleLampEnabled: true,
  lampSwitchWavelengthInput: '340',
};

export function fieldsFromDetail(detail: EditableMethodDetail): MethodFormFields {
  return { ...regularFieldsFromDetail(detail), sipperDecimalText: detail.sipperDecimalText,
    autoSamplerDecimalText: detail.autoSamplerDecimalText, temperatureDecimalInputs: peltierProjectionInputs(detail.peltierDecimalText) };
}

const LEGACY_THERMAL_WAVELENGTH_ID = '00000000-0000-0000-0000-000000000001';

export function defaultOpticsForModel(model: string): MethodOpticsSettings {
  return model === nativeScanModel
    ? { measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true, visibleLampEnabled: true, lampSwitchWavelengthNm: 340 }
    : { measurementMode: 'Absorbance', slitBandwidthNm: 1, uvLampEnabled: true, visibleLampEnabled: true, lampSwitchWavelengthNm: 319.2 };
}

function opticsFieldsFrom(config: EditableMethodConfiguration) {
  const defaults = defaultOpticsForModel(config.instrumentModel);
  const optics = config.methodType === 'Scan' ? undefined : config.optics;
  const source = optics ?? defaults;
  return {
    measurementMode: source.measurementMode,
    slitBandwidthNm: source.slitBandwidthNm,
    uvLampEnabled: source.uvLampEnabled,
    visibleLampEnabled: source.visibleLampEnabled,
    lampSwitchWavelengthInput: source.lampSwitchWavelengthNm == null ? '' : String(source.lampSwitchWavelengthNm),
    opticsActive: Boolean(optics),
  };
}

function regularFieldsFromDetail(detail: EditableMethodDetail): MethodFormFields {
  const metadata = {
    ...(detail.configuration.outputOptions !== undefined ? { outputOptions: detail.configuration.outputOptions } : {}),
    ...(detail.configuration.sop !== undefined ? { sop: detail.configuration.sop } : {}),
    ...(detail.configuration.baselineCorrection !== undefined ? { baselineCorrection: detail.configuration.baselineCorrection } : {}),
    use100Baseline: detail.configuration.use100Baseline ?? false,
    use0Baseline: detail.configuration.use0Baseline ?? false,
  };
  if (detail.configuration.methodType === 'TimeDrive') return {
    ...emptyFields, name: detail.name, description: detail.description ?? '', ...metadata,
    ...opticsFieldsFrom(detail.configuration),
    accessories: detail.configuration.accessories, sampleTemplate: detail.configuration.sampleTemplate,
    processing: detail.configuration.processing,
    timeDrive: timeDriveFieldsFromConfiguration(detail.configuration, detail.timeDriveDecimalText),
  };
  if (detail.configuration.methodType === 'ScanningQuant') {
    const a = detail.configuration.acquisition;
    const exact = detail.scanningQuantDecimalText;
    return { ...emptyFields, ...cycleFieldsFromSettings(detail.configuration.cycles),
      name: detail.name, description: detail.description ?? '', ...metadata,
      ...opticsFieldsFrom(detail.configuration),
      sampleTemplate: detail.configuration.sampleTemplate, processing: detail.configuration.processing, accessories: detail.configuration.accessories,
      startWavelengthInput: exact?.startWavelengthNm ?? String(a.startWavelengthNm),
      endWavelengthInput: exact?.endWavelengthNm ?? String(a.endWavelengthNm),
      intervalInput: exact?.intervalNm ?? (shiftDecimal(String(a.intervalNm), 0) ?? String(a.intervalNm)),
      scanningQuant: fieldsFromQuant(detail.configuration, exact),
      calibration: detail.configuration.calibration ? calibrationFields(detail.configuration.calibration) : undefined };
  }
  if (detail.configuration.methodType === 'ThermalDenaturation') {
    const config = detail.configuration;
    const exact = detail.thermalDecimalText;
    const byId = new Map(exact?.ramp.map(row => [row.id, row]));
    const waveExact = new Map(exact?.wavelengths?.map(row => [row.id, row.text]));
    const wavelengthRows = config.wavelengths && config.wavelengths.length > 0
      ? config.wavelengths.map(({ id, wavelengthNm }) => ({ id, input: waveExact.get(id) ?? String(wavelengthNm) }))
      : [{ id: LEGACY_THERMAL_WAVELENGTH_ID, input: exact?.wavelengthNm ?? String(config.wavelengthNm) }];
    return {
      ...emptyFields, name: detail.name, description: detail.description ?? '', ...metadata,
      ...opticsFieldsFrom(config),
      sampleTemplate: config.sampleTemplate, processing: config.processing, accessories: config.accessories,
      thermalWavelengthInput: exact?.wavelengthNm ?? String(config.wavelengthNm),
      thermalWavelengthsActive: Boolean(config.wavelengths),
      wavelengthRows,
      thermalRows: config.ramp.map(row => thermalDraftFrom(row, byId.get(row.id))),
    };
  }
  if (detail.configuration.methodType === 'WavelengthProgram' || detail.configuration.methodType === 'WavelengthQuant') {
    const exact = new Map(detail.wavelengthDecimalText?.map(row => [row.id, row.text]));
    return {
      ...emptyFields, ...cycleFieldsFromSettings(detail.configuration.cycles),
      name: detail.name, description: detail.description ?? '', ...metadata,
      ...opticsFieldsFrom(detail.configuration),
      sampleTemplate: detail.configuration.sampleTemplate, processing: detail.configuration.processing, accessories: detail.configuration.accessories,
      wavelengthRows: detail.configuration.wavelengths.map(({ id, wavelengthNm }) => ({ id, input: exact.get(id) ?? String(wavelengthNm) })),
      ...(detail.configuration.methodType === 'WavelengthQuant' ? {
        wavelengthQuant: fieldsFromWavelengthQuant(detail.configuration),
        calibration: detail.configuration.calibration ? calibrationFields(detail.configuration.calibration) : undefined,
      } : {}),
    };
  }
  const { acquisition, referenceAcquisition } = detail.configuration;
  const p = referenceAcquisition ?? acquisition;
  if (!p) throw new UnsupportedMethodEditorError();
  return {
    ...cycleFieldsFromSettings(detail.configuration.cycles),
    ...metadata,
    processing: detail.configuration.processing,
    name: detail.name,
    description: detail.description ?? '',
    sampleTemplate: detail.configuration.sampleTemplate,
    accessories: detail.configuration.accessories,
    startWavelengthInput: String(p.startWavelengthNm),
    endWavelengthInput: String(p.endWavelengthNm),
    intervalInput: String(p.intervalNm),
    scanSpeedCode: 'speedNmPerMin' in p ? p.speedNmPerMin : p.scanSpeedCode,
    measurementMode: p.measurementMode,
    slitBandwidthNm: p.slitBandwidthNm,
    uvLampEnabled: p.uvLampEnabled,
    visibleLampEnabled: p.visibleLampEnabled,
    lampSwitchWavelengthInput: p.lampSwitchWavelengthNm === null || p.lampSwitchWavelengthNm === undefined
      ? ''
      : String(p.lampSwitchWavelengthNm),
  };
}

// A copy of untouched manual inputs retains the recorded level and ordered response entries.
function preserveManualCopyCalibration(configuration: EditableMethodConfiguration,
  base: EditableMethodConfiguration, fields: MethodFormFields): EditableMethodConfiguration {
  if ((base.methodType === 'ScanningQuant' || base.methodType === 'WavelengthQuant') && base.calibration &&
      (configuration.methodType === 'ScanningQuant' || configuration.methodType === 'WavelengthQuant') &&
      fields.sampleTemplate === base.sampleTemplate &&
      JSON.stringify(fields.calibration) === JSON.stringify(calibrationFields(base.calibration)))
    return { ...configuration, calibration: base.calibration };
  return configuration;
}

function normalizeSop(sop: MethodSopSettings | null | undefined): MethodSopSettings | null {
  if (!sop) return null;
  const title = sop.title?.trim() || null;
  const content = sop.content?.trim() || null;
  return title || content ? { title, content } : null;
}

export {
  hasSipperPrecision,
  accessoryPrecisionIssue,
  readEditableDetail,
  firstEquationNameIssue,
  unsavedDetail,
  emptyFields,
  regularFieldsFromDetail,
  preserveManualCopyCalibration,
  normalizeSop,
  LEGACY_THERMAL_WAVELENGTH_ID,
};
