import { i18n } from '../../../shared/i18n';
import { parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import { fieldsFromWavelengthQuant, parseWavelengthQuant, type WavelengthQuantConfiguration } from '../domain/wavelengthQuantDraft';
import { parseCalibration } from '../domain/calibrationDraft';
import { fieldsFromQuant, parseScanningQuant, type ScanningQuantDecimalText } from '../domain/scanningQuantDraft';
import { readThermalDraft, readThermalWavelength, type ThermalDecimalText } from '../domain/thermalRamp';
import { parseCycleDraft } from '../domain/scanCycleDraft';
import { readTimeDriveDraft, timeDriveFieldsFromConfiguration, type TimeDriveDecimalText } from '../domain/timeDriveDraft';
import { normalizeWavelengthDecimal, readWavelengthDraft, type WavelengthDecimalText, type WavelengthProgramConfiguration } from '../domain/wavelengthProgram';
import { peltierTextForSettings, temperatureDraftIssues } from '../domain/methodTemperature';
import { samplerDraftIssues, samplerTextForSettings } from '../domain/methodAutoSampler';
import { sipperDraftIssues, sipperTextForSettings } from '../domain/methodFluidics';
import type { EffectiveSampleConcentrations } from '../domain/methodSampleTemplate';
import type {
  MethodOpticsSettings,
  MethodValidationIssue,
  MethodValidationResult,
} from '../api/methodContractTypes';
import {
  isEnergyMode,
  isUnsavedMethod,
  nativeScanModel,
  type EditableMethodConfiguration,
  type EditableMethodDetail,
  type MethodFormFields,
} from './methodEditorTypes';
import { fieldsFromDetail, LEGACY_THERMAL_WAVELENGTH_ID, normalizeSop } from './methodEditorDraft';

function parseStrictFiniteNumber(raw: string): number | null {
  return parseNumberDraft(raw, { allowScientificNotation: true }).status === 'valid' ? Number(raw) : null;
}

function parseScanDecimalNumber(raw: string): number | null {
  return parseNumberDraft(raw, { allowScientificNotation: false }).status === 'valid' ? Number(raw) : null;
}

function parseStrictInteger(raw: string): number | null {
  if (parseNumberDraft(raw, { integer: true }).status !== 'valid') return null;
  const parsed = Number(raw);
  return Number.isSafeInteger(parsed) ? parsed : null;
}

function parseOpticsDraft(
  fields: MethodFormFields,
  instrumentModel: string,
  previewOnly: boolean,
): { optics?: MethodOpticsSettings; issues: MethodValidationIssue[] } {
  if (!fields.opticsActive) return { issues: [] };
  const issues: MethodValidationIssue[] = [];
  const isNative = instrumentModel === nativeScanModel;
  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  if (!previewOnly && !fields.uvLampEnabled && !fields.visibleLampEnabled) {
    issues.push({
      severity: 'error',
      field: 'configuration.optics.uvLampEnabled',
      code: 'NoLampEnabled',
      message: i18n.t('methods:dataCollection.lampOff'),
    });
  }

  let lampSwitchWavelengthNm: number | null = null;
  if (fields.lampSwitchWavelengthInput.trim() !== '') {
    const parsedSwitch = isNative
      ? parseStrictInteger(fields.lampSwitchWavelengthInput)
      : parseScanDecimalNumber(fields.lampSwitchWavelengthInput);
    if (parsedSwitch === null) {
      if (dualLamp && !previewOnly) {
        issues.push({
          severity: 'error',
          field: 'configuration.optics.lampSwitchWavelengthNm',
          code: 'InvalidLampSwitchWavelength',
          message: i18n.t(isNative ? 'methods:store.lampSwitchIntInvalid' : 'methods:store.lampSwitchNumberInvalid'),
        });
      }
    } else if (dualLamp && !previewOnly) {
      const min = isNative ? 280 : 290;
      const max = isNative ? 450 : 370;
      if (parsedSwitch < min || parsedSwitch > max || (!isNative && Math.round(parsedSwitch * 10) !== parsedSwitch * 10)) {
        issues.push({
          severity: 'error',
          field: 'configuration.optics.lampSwitchWavelengthNm',
          code: 'InvalidLampSwitchWavelength',
          message: `${min}–${max} nm`,
        });
      } else {
        lampSwitchWavelengthNm = parsedSwitch;
      }
    } else {
      lampSwitchWavelengthNm = parsedSwitch;
    }
  } else if (dualLamp && !previewOnly && !isNative) {
    issues.push({
      severity: 'error',
      field: 'configuration.optics.lampSwitchWavelengthNm',
      code: 'InvalidLampSwitchWavelength',
      message: '290–370 nm',
    });
  }

  if (issues.length > 0) return { issues };
  return {
    issues: [],
    optics: {
      measurementMode: fields.measurementMode,
      slitBandwidthNm: fields.slitBandwidthNm,
      uvLampEnabled: fields.uvLampEnabled,
      visibleLampEnabled: fields.visibleLampEnabled,
      lampSwitchWavelengthNm,
    },
  };
}

function parseDraftInputs(fields: MethodFormFields, base: EditableMethodConfiguration, previewOnly = false,
  effective?: EffectiveSampleConcentrations, options?: { preserveSavedNullResponses: boolean }): {
  name: string;
  description: string | null;
  configuration: EditableMethodConfiguration | null;
  wavelengthDecimalText?: WavelengthDecimalText[];
  timeDriveDecimalText?: TimeDriveDecimalText[];
  scanningQuantDecimalText?: ScanningQuantDecimalText;
  thermalDecimalText?: ThermalDecimalText;
  issues: MethodValidationIssue[];
} {
  const issues: MethodValidationIssue[] = [];
  const trimmedName = fields.name.trim();
  const cycleDraft = parseCycleDraft(fields);
  const supportsCycles =
    base.methodType === 'Scan' ||
    base.methodType === 'ScanningQuant' ||
    base.methodType === 'WavelengthProgram' ||
    base.methodType === 'WavelengthQuant';
  if (!previewOnly) {
    if (supportsCycles) issues.push(...cycleDraft.issues);
    issues.push(...temperatureDraftIssues(fields.accessories?.peltier, fields.temperatureDraftInputs),
      ...sipperDraftIssues(fields.accessories?.sipper, fields.sipperDrafts),
      ...samplerDraftIssues(fields.accessories?.legacyAutoSampler, fields.samplerDraftInputs));
  }
  if (!previewOnly && !trimmedName) {
    issues.push({ severity: 'error', field: 'name', code: 'InvalidMethodName', message: i18n.t('methods:store.nameRequired') });
  }

  if (!previewOnly && !isEnergyMode(fields.measurementMode) && !fields.baselineCorrection?.neverExpire) {
    const expire = fields.baselineCorrection?.expireTime;
    if (
      fields.baselineExpirationDraft !== undefined ||
      (fields.baselineCorrection != null && (expire == null || !Number.isSafeInteger(expire) || expire < 1))
    ) {
      issues.push({
        severity: 'error',
        field: 'configuration.baselineCorrection.expireTime',
        code: 'InvalidBaselineExpireTime',
        message: i18n.t('methods:corrections.positiveIntegerError'),
      });
    }
  }

  const opticsDraft = base.methodType === 'Scan'
    ? { optics: undefined, issues: [] as MethodValidationIssue[] }
    : parseOpticsDraft(fields, base.instrumentModel, previewOnly);
  issues.push(...opticsDraft.issues);

  const commonMetadata = {
    ...(fields.outputOptions === undefined ? {} : { outputOptions: fields.outputOptions }),
    ...(fields.sop === undefined ? {} : { sop: normalizeSop(fields.sop) }),
    ...(fields.baselineCorrection === undefined ? {} : { baselineCorrection: fields.baselineCorrection }),
    ...(fields.use100Baseline ? { use100Baseline: true } : {}),
    ...(fields.use0Baseline ? { use0Baseline: true } : {}),
  };

  if (base.methodType === 'ScanningQuant') {
    const parsed = parseScanningQuant(base, fields, fields.scanningQuant ?? fieldsFromQuant(base));
    const calibration = fields.calibration ? parseCalibration(fields.calibration, fields.sampleTemplate, base.calibration ?? undefined,
      { preview: previewOnly, effective, ...options }) : null;
    issues.push(...parsed.issues, ...(calibration?.issues ?? []));
    return { name: trimmedName, description: fields.description.trim() || null, issues,
      scanningQuantDecimalText: parsed.decimalText,
      configuration: !parsed.configuration || issues.length ? null : {
        ...parsed.configuration,
        ...commonMetadata,
        ...(opticsDraft.optics ? { optics: opticsDraft.optics } : {}),
        ...(cycleDraft.settings ? { cycles: cycleDraft.settings } : {}),
        ...(calibration?.settings ? { calibration: calibration.settings } : {}),
        ...(fields.sampleTemplate === undefined ? {} : { sampleTemplate: fields.sampleTemplate }),
        ...(fields.processing === undefined ? {} : { processing: fields.processing }),
        ...(fields.accessories === undefined ? {} : { accessories: fields.accessories }),
      } };
  }

  if (base.methodType === 'ThermalDenaturation') {
    const rows = fields.wavelengthRows ?? (fields.thermalWavelengthInput !== undefined
      ? [{ id: LEGACY_THERMAL_WAVELENGTH_ID, input: fields.thermalWavelengthInput }]
      : []);
    const useMulti = Boolean(fields.thermalWavelengthsActive) || rows.length > 1;
    const wave = useMulti
      ? readWavelengthDraft(rows)
      : (() => {
          const single = readThermalWavelength(rows[0]?.input ?? fields.thermalWavelengthInput ?? '');
          return {
            values: single.value === null ? [] : [{ id: rows[0]?.id ?? LEGACY_THERMAL_WAVELENGTH_ID, wavelengthNm: single.value }],
            issues: single.issues,
            decimalText: single.text === null ? [] : [{ id: rows[0]?.id ?? LEGACY_THERMAL_WAVELENGTH_ID, text: single.text }],
          };
        })();
    const ramp = readThermalDraft(fields.thermalRows ?? []);
    issues.push(...wave.issues, ...ramp.issues);
    const primaryRow = wave.values[0];
    const primaryText = primaryRow
      ? wave.decimalText.find(item => item.id === primaryRow.id)?.text ?? normalizeWavelengthDecimal(rows[0]?.input ?? '') ?? String(primaryRow.wavelengthNm)
      : null;
    const multiDecimalText = useMulti && wave.issues.length === 0
      ? wave.values.map((row, idx) => ({
          id: row.id,
          text: wave.decimalText.find(item => item.id === row.id)?.text ?? normalizeWavelengthDecimal(rows[idx]?.input ?? '') ?? String(row.wavelengthNm),
        }))
      : undefined;
    return {
      name: trimmedName, description: fields.description.trim() || null, issues,
      thermalDecimalText: primaryText === null || issues.length ? undefined : {
        wavelengthNm: primaryText,
        ramp: ramp.decimalText,
        ...(multiDecimalText ? { wavelengths: multiDecimalText } : {}),
      },
      configuration: issues.length || !primaryRow ? null : {
        ...base, ...commonMetadata, wavelengthNm: primaryRow.wavelengthNm, ramp: ramp.stages,
        ...(useMulti ? { wavelengths: wave.values } : {}),
        ...(opticsDraft.optics ? { optics: opticsDraft.optics } : {}),
        ...(fields.accessories === undefined ? {} : { accessories: fields.accessories }),
        ...(fields.sampleTemplate === undefined ? {} : { sampleTemplate: fields.sampleTemplate }),
        ...(fields.processing === undefined ? {} : { processing: fields.processing }),
      },
    };
  }
  if (base.methodType === 'WavelengthProgram' || base.methodType === 'WavelengthQuant') {
    const rows = fields.wavelengthRows ?? [];
    const { values, issues: wavelengthIssues, decimalText } = readWavelengthDraft(rows);
    issues.push(...wavelengthIssues);
    const shared = { wavelengths: values,
      ...commonMetadata,
      ...(opticsDraft.optics ? { optics: opticsDraft.optics } : {}),
      ...(cycleDraft.settings ? { cycles: cycleDraft.settings } : {}),
      ...(fields.accessories === undefined ? {} : { accessories: fields.accessories }),
      ...(fields.sampleTemplate === undefined ? {} : { sampleTemplate: fields.sampleTemplate }),
      ...(fields.processing === undefined ? {} : { processing: fields.processing }),
    };
    let configuration: WavelengthProgramConfiguration | WavelengthQuantConfiguration | null = null;
    if (base.methodType === 'WavelengthQuant') {
      const bound = parseWavelengthQuant(fields.wavelengthQuant ?? fieldsFromWavelengthQuant(base), rows);
      const calibration = fields.calibration ? parseCalibration(fields.calibration, fields.sampleTemplate, base.calibration ?? undefined,
        { preview: previewOnly, effective, ...options }) : null;
      issues.push(...bound.issues, ...(calibration?.issues ?? []));
      if (!issues.length && bound.analyticalWavelengthId) configuration = { ...base, ...shared,
        analyticalWavelengthId: bound.analyticalWavelengthId, quant: bound.quant ?? undefined,
        ...(calibration?.settings ? { calibration: calibration.settings } : {}),
      };
    } else if (!issues.length) configuration = { ...base, ...shared };
    return { name: trimmedName, description: fields.description.trim() || null, issues, configuration,
      ...(decimalText.length ? { wavelengthDecimalText: decimalText } : {}) };
  }

  if (base.methodType === 'TimeDrive') {
    const draft = readTimeDriveDraft(fields.timeDrive ?? timeDriveFieldsFromConfiguration(base), base);
    issues.push(...draft.issues);
    return { name: trimmedName, description: fields.description.trim() || null, issues,
      timeDriveDecimalText: draft.decimalText,
      configuration: issues.length ? null : {
        ...draft.configuration,
        ...commonMetadata,
        ...(opticsDraft.optics ? { optics: opticsDraft.optics } : {}),
        ...(fields.accessories === undefined ? {} : { accessories: fields.accessories }),
        ...(fields.sampleTemplate === undefined ? {} : { sampleTemplate: fields.sampleTemplate }),
        ...(fields.processing === undefined ? {} : { processing: fields.processing }),
      },
    };
  }

  const start = parseScanDecimalNumber(fields.startWavelengthInput);
  if (start === null) {
    issues.push({ severity: 'error', field: 'startWavelengthNm', code: 'InvalidNumber', message: i18n.t('methods:store.startWavelengthInvalid') });
  }

  const end = parseScanDecimalNumber(fields.endWavelengthInput);
  if (end === null) {
    issues.push({ severity: 'error', field: 'endWavelengthNm', code: 'InvalidNumber', message: i18n.t('methods:store.endWavelengthInvalid') });
  }

  const interval = parseScanDecimalNumber(fields.intervalInput);
  if (interval === null) {
    issues.push({ severity: 'error', field: 'intervalNm', code: 'InvalidNumber', message: i18n.t('methods:store.intervalInvalid') });
  }

  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  let lampSwitch: number | null = null;
  if (fields.lampSwitchWavelengthInput !== '') {
    const parsedSwitch = base.referenceAcquisition
      ? parseScanDecimalNumber(fields.lampSwitchWavelengthInput)
      : parseStrictInteger(fields.lampSwitchWavelengthInput);
    if (parsedSwitch === null) {
      if (dualLamp && !previewOnly) {
        issues.push({ severity: 'error', field: 'lampSwitchWavelengthNm', code: 'InvalidLampSwitchWavelength', message: i18n.t(base.referenceAcquisition ? 'methods:store.lampSwitchNumberInvalid' : 'methods:store.lampSwitchIntInvalid') });
      }
    } else {
      lampSwitch = parsedSwitch;
    }
  }

  if (issues.length > 0 || start === null || end === null || interval === null) {
    return {
      name: trimmedName,
      description: fields.description.trim() || null,
      configuration: null,
      issues,
    };
  }

  const parameters = {
    startWavelengthNm: start,
    endWavelengthNm: end,
    intervalNm: interval,
    measurementMode: fields.measurementMode,
    slitBandwidthNm: fields.slitBandwidthNm,
    uvLampEnabled: fields.uvLampEnabled,
    visibleLampEnabled: fields.visibleLampEnabled,
    lampSwitchWavelengthNm: lampSwitch,
  };
  return {
    name: trimmedName,
    description: fields.description.trim() || null,
    configuration: {
      ...base,
      ...commonMetadata,
      ...(fields.accessories === undefined ? {} : { accessories: fields.accessories }),
      ...(fields.sampleTemplate === undefined ? {} : { sampleTemplate: fields.sampleTemplate }),
      ...(fields.processing === undefined ? {} : { processing: fields.processing }),
      ...(base.referenceAcquisition
        ? { referenceAcquisition: { ...base.referenceAcquisition, ...parameters, speedNmPerMin: fields.scanSpeedCode } }
        : { acquisition: { ...base.acquisition, ...parameters, scanSpeedCode: fields.scanSpeedCode } }),
      cycles: cycleDraft.settings,
    },
    issues: [],
  };
}

export function isMethodDirty(detail: EditableMethodDetail | null, fields: MethodFormFields, effective?: EffectiveSampleConcentrations): boolean {
  if (!detail) return false;
  // A new method exists only locally until its first save.
  if (isUnsavedMethod(detail)) return true;
  const savedFields = fieldsFromDetail(detail);
  const sipper = sipperTextForSettings(fields.accessories?.sipper, fields.sipperDecimalText);
  const savedSipper = sipperTextForSettings(savedFields.accessories?.sipper, savedFields.sipperDecimalText);
  if (JSON.stringify(sipper) !== JSON.stringify(savedSipper)) return true;
  const sampler = samplerTextForSettings(fields.accessories?.legacyAutoSampler, fields.autoSamplerDecimalText);
  const savedSampler = samplerTextForSettings(savedFields.accessories?.legacyAutoSampler, savedFields.autoSamplerDecimalText);
  if (JSON.stringify(sampler) !== JSON.stringify(savedSampler)) return true;
  const peltier = peltierTextForSettings(fields.accessories?.peltier, fields.temperatureDecimalInputs);
  const savedPeltier = peltierTextForSettings(savedFields.accessories?.peltier, savedFields.temperatureDecimalInputs);
  if (JSON.stringify(peltier) !== JSON.stringify(savedPeltier)) return true;
  if (detail.configuration.methodType === 'ScanningQuant' || detail.configuration.methodType === 'WavelengthQuant') {
    const candidate = parseDraftInputs(fields, detail.configuration, false, effective);
    const saved = parseDraftInputs(savedFields, detail.configuration);
    return !candidate.configuration || candidate.name !== saved.name || candidate.description !== saved.description ||
      JSON.stringify(candidate.configuration) !== JSON.stringify(saved.configuration) ||
      JSON.stringify(candidate.scanningQuantDecimalText) !== JSON.stringify(saved.scanningQuantDecimalText) ||
      JSON.stringify(candidate.wavelengthDecimalText) !== JSON.stringify(saved.wavelengthDecimalText);
  }
  const candidateCycles = parseCycleDraft(fields);

  return (
    candidateCycles.issues.length > 0
    || JSON.stringify(candidateCycles.settings) !== JSON.stringify(parseCycleDraft(savedFields).settings)
    || fields.thermalWavelengthInput !== savedFields.thermalWavelengthInput
    || Boolean(fields.thermalWavelengthsActive) !== Boolean(savedFields.thermalWavelengthsActive)
    || Boolean(fields.opticsActive) !== Boolean(savedFields.opticsActive)
    || JSON.stringify(fields.thermalRows ?? null) !== JSON.stringify(savedFields.thermalRows ?? null)
    || JSON.stringify(fields.wavelengthRows ?? null) !== JSON.stringify(savedFields.wavelengthRows ?? null)
    || JSON.stringify(fields.timeDrive ?? null) !== JSON.stringify(savedFields.timeDrive ?? null)
    || JSON.stringify(fields.processing ?? null) !== JSON.stringify(savedFields.processing ?? null)
    || JSON.stringify(fields.baselineCorrection ?? null) !== JSON.stringify(savedFields.baselineCorrection ?? null)
    || fields.baselineExpirationDraft !== undefined
    || JSON.stringify(fields.outputOptions ?? null) !== JSON.stringify(savedFields.outputOptions ?? null)
    || JSON.stringify(normalizeSop(fields.sop)) !== JSON.stringify(normalizeSop(savedFields.sop))
    || fields.name.trim() !== savedFields.name.trim()
    || fields.description.trim() !== savedFields.description.trim()
    || sipperDraftIssues(fields.accessories?.sipper, fields.sipperDrafts).length > 0
    || samplerDraftIssues(fields.accessories?.legacyAutoSampler, fields.samplerDraftInputs).length > 0
    || temperatureDraftIssues(fields.accessories?.peltier, fields.temperatureDraftInputs).length > 0
    || fields.accessories !== savedFields.accessories
    || fields.sampleTemplate !== savedFields.sampleTemplate
    || (parseStrictFiniteNumber(fields.startWavelengthInput) ?? fields.startWavelengthInput) !== Number(savedFields.startWavelengthInput)
    || (parseStrictFiniteNumber(fields.endWavelengthInput) ?? fields.endWavelengthInput) !== Number(savedFields.endWavelengthInput)
    || (parseStrictFiniteNumber(fields.intervalInput) ?? fields.intervalInput) !== Number(savedFields.intervalInput)
    || fields.scanSpeedCode !== savedFields.scanSpeedCode
    || fields.measurementMode !== savedFields.measurementMode
    || fields.slitBandwidthNm !== savedFields.slitBandwidthNm
    || fields.uvLampEnabled !== savedFields.uvLampEnabled
    || fields.visibleLampEnabled !== savedFields.visibleLampEnabled
    || fields.use100Baseline !== savedFields.use100Baseline
    || fields.use0Baseline !== savedFields.use0Baseline
    || (((detail.configuration.methodType === 'Scan' && detail.configuration.referenceAcquisition) ||
        (detail.configuration.methodType !== 'Scan' && detail.configuration.instrumentModel !== nativeScanModel)
        ? parseStrictFiniteNumber : parseStrictInteger)(fields.lampSwitchWavelengthInput)
      ?? fields.lampSwitchWavelengthInput)
      !== (savedFields.lampSwitchWavelengthInput === '' ? '' : Number(savedFields.lampSwitchWavelengthInput))
  );
}

function toFieldErrorMap(issues: readonly MethodValidationIssue[]): Record<string, string> {
  const map: Record<string, string> = {};
  for (const issue of issues) {
    if (issue.severity !== 'warning' && issue.severity !== 'info' && !map[issue.field]) {
      map[issue.field] = issue.message;
    }
  }
  return map;
}

function diagnostics(issues: MethodValidationIssue[]): MethodValidationResult {
  return {
    isValid: !issues.some((issue) => issue.severity !== 'warning' && issue.severity !== 'info'),
    expectedPointCount: null,
    effectiveLampSwitchWavelengthNm: null,
    issues,
  };
}

export function getMethodDraftIssues(
  fields: MethodFormFields,
  validation: MethodValidationResult | null,
  base: EditableMethodConfiguration,
  effective?: EffectiveSampleConcentrations,
): readonly MethodValidationIssue[] {
  // Parsing detects half-typed values immediately; domain rules remain on Server.
  return validation?.issues ?? parseDraftInputs(fields, base, false, effective).issues;
}

function buildCopyDraftName(baseName: string): string {
  const trimmed = baseName.trim() || i18n.t('methods:store.copyNameFallback');
  const suffix = i18n.t('methods:store.copyNameSuffix');
  if (trimmed.endsWith(suffix)) {
    return trimmed.slice(0, 200);
  }
  const maxBaseLength = 200 - suffix.length;
  return `${trimmed.slice(0, maxBaseLength)}${suffix}`;
}


export { parseDraftInputs, toFieldErrorMap, diagnostics, buildCopyDraftName };
