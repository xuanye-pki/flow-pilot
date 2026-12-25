import { isControlledMethod } from './methodLifecycle';
import { i18n } from '../../shared/i18n';
import { consistentTimeDriveProjection, defaultTimeDrive, readTimeDriveDraft, timeDriveFieldsFromConfiguration, type TimeDriveConfiguration, type TimeDriveDecimalText, type TimeDriveFields } from './timeDriveDraft';
import { defaultWavelengthQuant, fieldsFromWavelengthQuant, parseWavelengthQuant, type WavelengthQuantConfiguration, type WavelengthQuantFields } from './wavelengthQuantDraft';
import { calibrationFields, copyEditedCalibrationStandards, copyPreparedCalibrationModel, defaultCalibration, exactCalibrationNumber, parseCalibration, preparedInactiveResponsePaths, preserveInactiveCalibration, type CalibrationFields } from './calibrationDraft';
import { preparedCalibrationSettingsPatch, preparedScanSettingsPatch, preparedWaveAnalysisPatch } from './preparedCopySettings';
import { defaultScanningQuant, fieldsFromQuant, hasConsistentQuantProjection, parseScanningQuant, quantAfterSave, type ScanningQuantConfiguration, type ScanningQuantDecimalText, type ScanningQuantFields } from './scanningQuantDraft';
import { consistentThermalProjection, defaultThermalStage, readThermalDraft, readThermalWavelength, supportsOfflineThermal, thermalDraftFrom, type ThermalConfiguration, type ThermalDecimalText, type ThermalDraftRow } from './thermalRamp';
import { cycleFieldsFromSettings, defaultCycleFields, parseCycleDraft, type ScanCycleDraftFields } from './scanCycleDraft';
import type { ChainKey, ProcessingConfiguration, ProcessingStep } from './processing/processingChains';
import { sameEquationCondition, sameEquationResult, type EquationCondition, type EquationResultColumn } from './processing/equationFormatting';
import { processingHasPeakThresholdPair } from './processing/peakThresholdPair';
import {
  emptyEquationOperands, firstEquationOperandIssue, maxMethodEquationOperands, maxMethodFormulaLength, sameEquationOperands,
  type EquationOperand, type EquationOperandIssue,
} from './processing/equationOperandCompletion';
import { rememberFolder } from './methodFolderPreferences';
import { defaultWavelengthProgramRows, normalizeWavelengthDecimal, readWavelengthDraft, type WavelengthDecimalText, type WavelengthDraftRow, type WavelengthProgramConfiguration } from './wavelengthProgram';
import { consistentPeltierProjection, peltierProjectionInputs, peltierTextForSettings, temperatureDraftIssues, type PeltierDecimalText, type TemperatureDraftInputs } from './methodTemperature';
import { changeSamplerRows, consistentAutoSamplerProjection, samplerDraftIssues, samplerLayout, samplerTextForSettings, type AutoSamplerDecimalText, type SamplerDraftInputs } from './methodAutoSampler';
import { consistentSipperProjection, sipperDraftIssues, sipperTextForSettings, type SipperDecimalText, type SipperDrafts } from './methodFluidics';
import { assignSampleCells, type MethodAccessories } from './methodAccessories';
import { dissolvedSolidUnit, EMPTY_SAMPLE_TEMPLATE, hasSamplePreparation, isCleanManualConcentration, isDerivedPreparation, isManualDormantConcentration, isQuant, sampleConcentrationVisible, sampleFactorVisible, planSampleReplicates, requiresDilutionPreparation, samplePreparationCopyUnavailable, supportsDilutionPreparation, type EffectiveSampleConcentrations, type SampleColumn, type SamplePreparationMode, type SampleRow, type SampleTableFormatSettings, type SampleTemplate } from './methodSampleTemplate';
import { reconcileSampleTableDisplay, type SampleTableDisplay } from './sampleTableDisplay';
import { createStore } from 'zustand/vanilla';
import { ApiError } from '../../infrastructure/http/apiError';
import { parseNumberDraft, shiftDecimal } from '../../shared/ui/inputs/numberDraft';
import type { DocumentSession } from '../../workbench/sessions/useDocumentSessions';
import {
  MethodCommandError,
  type CreateMethodPayload,
  type Lambda35PeakCapabilities,
  type MethodApiClient,
  type MethodBaselineCorrectionSettings,
  type MethodLifecycleAction,
  type MethodLifecycleTransitionResponse,
  type MethodOpticsSettings,
  type MethodOutputOptionsSettings,
  type MethodSopSettings,
  type MethodValidationIssue,
  type MethodValidationResult,
  type MethodScanPreview,
  type MpWavelengthScanParameters,
  type ReferenceScanProfile,
  type ScanConfiguration,
  type WavelengthScanMethodDetail,
  type WavelengthScanMethodRevision,
} from './methodApi';

export const nativeScanModel = 'Lambda 35 Peak';
export const newMethodModels = [nativeScanModel, 'Lambda 365+', 'Lambda 365'] as const;
export const isNewMethodModel = (model: string) => newMethodModels.some(candidate => candidate === model);
const scanModels = newMethodModels;
export const isEnergyMode = (mode: string) => mode === 'E1' || mode === 'E2';

export type ScanMethodDetail = WavelengthScanMethodDetail & { configuration: ScanConfiguration };
export type EditableMethodConfiguration = ScanConfiguration | WavelengthProgramConfiguration | TimeDriveConfiguration | ScanningQuantConfiguration | ThermalConfiguration | WavelengthQuantConfiguration;
export type EditableMethodDetail = WavelengthScanMethodDetail & { configuration: EditableMethodConfiguration };

export function scanConfiguration(acquisition: MpWavelengthScanParameters): ScanConfiguration {
  return { methodType: 'Scan', schemaVersion: 1, instrumentModel: nativeScanModel, acquisition };
}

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

class UnsupportedMethodEditorError extends Error {
  constructor(message = i18n.t('methods:store.editorUnavailable')) { super(message); }
}

const isDirectCommandIdentityError = (error: MethodCommandError | ApiError) =>
  error.status === 401 && error.code === 'MethodCommandRequiresVerifiedIdentity';

export interface MethodFormFields extends ScanCycleDraftFields {
  name: string;
  description: string;
  sampleTemplate?: SampleTemplate | null;
  wavelengthRows?: readonly WavelengthDraftRow[];
  timeDrive?: TimeDriveFields;
  sipperDrafts?: SipperDrafts;
  sipperDecimalText?: SipperDecimalText | null;
  samplerDraftInputs?: SamplerDraftInputs;
  autoSamplerDecimalText?: AutoSamplerDecimalText | null;
  temperatureDraftInputs?: TemperatureDraftInputs;
  temperatureDecimalInputs?: TemperatureDraftInputs;
  scanningQuant?: ScanningQuantFields;
  thermalWavelengthInput?: string;
  thermalWavelengthsActive?: boolean;
  thermalRows?: readonly ThermalDraftRow[];
  wavelengthQuant?: WavelengthQuantFields;
  calibration?: CalibrationFields;
  accessories?: MethodAccessories | null;
  startWavelengthInput: string;
  endWavelengthInput: string;
  intervalInput: string;
  scanSpeedCode: number;
  measurementMode: string;
  opticsActive?: boolean;
  use100Baseline: boolean;
  use0Baseline: boolean;
  baselineCorrection?: MethodBaselineCorrectionSettings | null;
  baselineExpirationDraft?: string;
  outputOptions?: MethodOutputOptionsSettings | null;
  sop?: MethodSopSettings | null;
  slitBandwidthNm: number;
  uvLampEnabled: boolean;
  visibleLampEnabled: boolean;
  lampSwitchWavelengthInput: string;
  processing?: ProcessingConfiguration | null;
}

export interface MethodVersionConflict {
  operation: 'save' | 'publish';
  methodId: string;
  submittedDraftVersion: number;
  localBase: EditableMethodDetail;
  serverDraft: EditableMethodDetail;
}

export type EquationTextChange = Partial<Pick<EquationTextDraft, 'name' | 'variableName' | 'text' | 'operands' | 'equationResult' | 'condition'>>;

export interface EquationTextDraft {
  readonly chain: ChainKey;
  readonly step: ProcessingStep;
  readonly configuration: ProcessingConfiguration;
  readonly methodId: string;
  readonly editSeq: number;
  readonly draftVersion: number;
  readonly processingRevision: string | null | undefined;
  readonly name: string;
  readonly variableName: string;
  readonly nameIssue?: { field: 'name' | 'variableName'; message: string };
  readonly originalText: string;
  readonly text: string;
  readonly operands: EquationOperand[];
  readonly equationResult?: EquationResultColumn | null;
  readonly condition?: EquationCondition | null;
  readonly operandIssue?: EquationOperandIssue;
  readonly visible: boolean;
  readonly stale?: boolean;
  readonly notice?: string;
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

type CalibrationProjection = Pick<MethodValidationResult, 'calibrationPreview' | 'effectiveSampleConcentrations'>;
type CalibrationSnapshot = { methodId: string; editSeq: number; draftVersion: number; result: CalibrationProjection | null };

export function currentCalibrationSnapshot(state: MethodEditorState) {
  const snapshot = state.calibrationSnapshot;
  return state.loadState === 'ready' && snapshot && snapshot.methodId === state.methodId &&
    snapshot.editSeq === state.editSeq && snapshot.draftVersion === state.detail?.draftVersion ? snapshot : null;
}

export interface MethodEditorState {
  methodId: string;
  loadState: 'idle' | 'loading' | 'ready' | 'error';
  loadError: string;
  detail: EditableMethodDetail | null;
  capabilities: Lambda35PeakCapabilities | null;
  referenceProfile: ReferenceScanProfile | null;
  fields: MethodFormFields;
  editSeq: number;
  equationText: EquationTextDraft | null;
  formatTable: { base: SampleTemplate | null | undefined; dirty: boolean; notice?: string; initialColumnId?: string } | null;
  undoStack: readonly MethodFormFields[];
  redoStack: readonly MethodFormFields[];
  busy: 'save' | 'validate' | 'publish' | 'reload' | 'saveAsNew' | 'lifecycle' | null;
  actionError: string;
  actionNotice: string;
  currentValidation: MethodValidationResult | null;
  scanPreview: MethodScanPreview | null;
  calibrationSnapshot: CalibrationSnapshot | null;
  fieldErrors: Record<string, string>;
  conflict: MethodVersionConflict | null;
  conflictDialogOpen: boolean;
  conflictActionError: string;
  firstSaveDestination: DraftDestination;
  firstSaveRecovery: { kind: 'destination' | 'clone-source'; message: string } | null;
}

export type DraftDestination = Pick<CreateMethodPayload, 'folderId' | 'newFolder'>;

export interface NewMethodDraft extends DraftDestination {
  methodType: EditableMethodConfiguration['methodType'];
  instrumentModel?: typeof newMethodModels[number];
  name: string;
  description?: string;
  configuration?: EditableMethodConfiguration;
  scanningQuantDecimalText?: ScanningQuantDecimalText | null;
  wavelengthDecimalText?: readonly WavelengthDecimalText[] | null;
  timeDriveDecimalText?: readonly TimeDriveDecimalText[] | null;
  thermalDecimalText?: ThermalDecimalText | null;
  sipperDecimalText?: SipperDecimalText | null;
  autoSamplerDecimalText?: AutoSamplerDecimalText | null;
  peltierDecimalText?: PeltierDecimalText | null;
  origin?: CreateMethodPayload['origin'];
}

function manualConcentrationCopyTemplate(configuration: EditableMethodConfiguration) {
  const { sampleTemplate, processing, accessories } = configuration;
  return (configuration.methodType === 'ScanningQuant' || configuration.methodType === 'WavelengthQuant') &&
    configuration.instrumentModel === 'Lambda 365+' && sampleTemplate?.preparationMode === 'Concentration' &&
    accessories == null && (processing == null || (Array.isArray(processing.preProcessChain) &&
      !processing.preProcessChain.length && Array.isArray(processing.postProcessChain) && !processing.postProcessChain.length)) &&
    Array.isArray(sampleTemplate.rows) &&
    sampleTemplate.rows.every(row => row != null && row.cell == null && row.targetTemperatureCOverride == null &&
      row.autoSampler == null && row.sipper == null) ? sampleTemplate : undefined;
}

function canCopyManualConcentration(configuration: EditableMethodConfiguration, capabilities: Lambda35PeakCapabilities | null | undefined) {
  return capabilities?.quantManualConcentrationCopyVersion === 1 && capabilities.quantDissolvedSolidPreparationVersion === 1 &&
    isCleanManualConcentration(manualConcentrationCopyTemplate(configuration));
}

function canCopyManualDormantConcentration(configuration: EditableMethodConfiguration, capabilities: Lambda35PeakCapabilities | null | undefined) {
  const template = manualConcentrationCopyTemplate(configuration);
  return capabilities?.quantManualDormantCopyVersion === 1 && capabilities.quantDissolvedSolidPreparationVersion === 1 &&
    isManualDormantConcentration(template) && (!requiresDilutionPreparation(template) || supportsDilutionPreparation(capabilities));
}

function canCloneStagedQuant(configuration: EditableMethodConfiguration, capabilities: Lambda35PeakCapabilities | null | undefined) {
  return canClonePreparedQuant(configuration, capabilities) || canCopyManualDormantConcentration(configuration, capabilities);
}

function canClonePreparedQuant(configuration: EditableMethodConfiguration, capabilities: Lambda35PeakCapabilities | null | undefined) {
  const { sampleTemplate, processing, accessories } = configuration;
  if ((configuration.methodType !== 'ScanningQuant' && configuration.methodType !== 'WavelengthQuant') ||
      configuration.instrumentModel !== 'Lambda 365+' || configuration.quant?.concentrationUnit !== dissolvedSolidUnit ||
      !sampleTemplate || !Array.isArray(sampleTemplate.rows) || accessories != null || (processing != null && (
        !Array.isArray(processing.preProcessChain) || processing.preProcessChain.length !== 0 ||
        !Array.isArray(processing.postProcessChain) || processing.postProcessChain.length !== 0))) return false;
  if (sampleTemplate.preparationMode === 'DissolvedAndDilution')
    return supportsDilutionPreparation(capabilities) && capabilities?.quantDissolvedAndDilutionCloneVersion === 1;
  return sampleTemplate.preparationMode === 'DissolvedSolid' && !requiresDilutionPreparation(sampleTemplate) &&
    capabilities?.quantDissolvedSolidPreparationVersion === 1 && capabilities.quantDissolvedSolidCloneVersion === 1;
}

export const preparedSampleSaveAsRetryNotice = i18n.t('methods:store.preparedSaveAsRetryNotice');

const getPreparedSampleSaveAsScope = () => i18n.t('methods:store.preparedSaveAsScope');

type PreparedSampleSaveAs = Pick<CreateMethodPayload, 'configuration' | 'scanningQuantDecimalText' | 'wavelengthDecimalText' |
  'preparedCalibrationEdits' | 'preparedQuantEdits' | 'preparedCalibrationModelEdits' | 'preparedWorkingCopySettingsEdits' | 'preparedCalibrationAppends' | 'preparedSampleTextEditsVersion' | 'preparedSampleDisplayEditsVersion' | 'preparedWaveDormantBaselineEditsVersion' | 'preparedWaveDormantAnalyticalEditsVersion'>
  & { preparedCopyVersion?: 4 | 5 | 6 };
const sampleText = ({ sampleId, description, comments }: SampleRow) => ({ sampleId, description, comments });
const sameSampleText = (left: SampleRow, right: SampleRow) =>
  left.sampleId === right.sampleId && left.description === right.description && left.comments === right.comments;
const matchesOrdinarySample = (saved: SampleRow, edited: SampleRow | undefined): edited is SampleRow =>
  saved.type === 'Sample' && edited?.type === 'Sample' && saved.id === edited.id;
type PreparedQuantPatch = Pick<PreparedSampleSaveAs, 'configuration' | 'scanningQuantDecimalText' | 'wavelengthDecimalText' |
  'preparedQuantEdits' | 'preparedWorkingCopySettingsEdits'>;

function preparedQuantPatch(base: ScanningQuantConfiguration | WavelengthQuantConfiguration, detail: EditableMethodDetail,
  fields: MethodFormFields, saved: MethodFormFields, canCopySettings: boolean, canCopyWaveAnalysis: boolean,
  canCopyWaveTransitions: boolean): PreparedQuantPatch | { reason: string } {
  if (base.methodType === 'ScanningQuant') {
    const input = fields.scanningQuant, exact = detail.scanningQuantDecimalText;
    if (!input || !exact || !base.quant) return { reason: getPreparedSampleSaveAsScope() };
    const parsed = parseScanningQuant(base, fields, input);
    const { configuration, decimalText } = parsed;
    if (!configuration?.quant || !decimalText) return { reason: parsed.issues[0]?.message ?? getPreparedSampleSaveAsScope() };
    const editComponentName = input.componentName !== saved.scanningQuant?.componentName &&
      configuration.quant.componentName !== base.quant.componentName;
    const editScanStart = decimalText.startWavelengthNm !== exact.startWavelengthNm;
    const editScanEnd = decimalText.endWavelengthNm !== exact.endWavelengthNm;
    const baseline = { ...base, acquisition: { ...base.acquisition,
      ...(editScanStart ? { startWavelengthNm: configuration.acquisition.startWavelengthNm } : {}),
      ...(editScanEnd ? { endWavelengthNm: configuration.acquisition.endWavelengthNm } : {}) },
    quant: editComponentName ? { ...base.quant, componentName: configuration.quant.componentName } : base.quant };
    const optical = { ...exact, ...(editScanStart ? { startWavelengthNm: decimalText.startWavelengthNm } : {}),
      ...(editScanEnd ? { endWavelengthNm: decimalText.endWavelengthNm } : {}) };
    const extra = canCopySettings && saved.scanningQuant
      ? preparedScanSettingsPatch(baseline, configuration, optical, decimalText, saved.scanningQuant, input) : undefined;
    if (extra && 'reason' in extra) return extra;
    return {
      configuration: extra?.configuration ?? baseline,
      scanningQuantDecimalText: extra?.decimalText ?? optical,
      ...(extra?.intent ? { preparedWorkingCopySettingsEdits: { scan: extra.intent } } : {}),
      ...(editComponentName || editScanStart || editScanEnd
        ? { preparedQuantEdits: { editComponentName, editScanStart, editScanEnd, wavelengthIds: [] } } : {}),
    };
  }

  const rows = fields.wavelengthRows, quant = fields.wavelengthQuant;
  const projected = new Map(detail.wavelengthDecimalText?.map(row => [row.id, row.text]));
  if (!rows || !quant || !base.quant || rows.length !== base.wavelengths.length ||
      rows.some((row, index) => row.id !== base.wavelengths[index]?.id || !projected.has(row.id)))
    return { reason: i18n.t('methods:store.preparedWaveEditScope') };
  const wavelengths = readWavelengthDraft(rows);
  const bound = parseWavelengthQuant(quant, rows);
  if (wavelengths.issues.length || bound.issues.length || !bound.quant)
    return { reason: wavelengths.issues[0]?.message ?? bound.issues[0]?.message ?? getPreparedSampleSaveAsScope() };
  const editComponentName = quant.quant?.componentName !== saved.wavelengthQuant?.quant?.componentName &&
    bound.quant.componentName !== base.quant.componentName;
  const wavelengthIds: string[] = [];
  const wavelengthDecimalText = rows.map(({ id, input }) => {
    const text = normalizeWavelengthDecimal(input)!; // readWavelengthDraft validated every row above.
    if (text !== projected.get(id)) wavelengthIds.push(id);
    return { id, text };
  });
  const editAnalyticalWavelengthId = canCopySettings && bound.analyticalWavelengthId !== base.analyticalWavelengthId;
  const extra = canCopyWaveAnalysis ? preparedWaveAnalysisPatch(base.quant, bound.quant, canCopyWaveTransitions) : undefined;
  if (extra && 'reason' in extra) return extra;
  const settings = extra?.settings ?? base.quant;
  return {
    configuration: { ...base, wavelengths: wavelengths.values,
      ...(editAnalyticalWavelengthId ? { analyticalWavelengthId: bound.analyticalWavelengthId! } : {}),
      quant: editComponentName ? { ...settings, componentName: bound.quant.componentName } : settings },
    wavelengthDecimalText,
    ...(editAnalyticalWavelengthId || extra?.intent ? { preparedWorkingCopySettingsEdits: {
      wavelength: { editAnalyticalWavelengthId, ...(extra?.intent ? { analysis: extra.intent } : {}) },
    } } : {}),
    ...(editComponentName || wavelengthIds.length
      ? { preparedQuantEdits: { editComponentName, editScanStart: false, editScanEnd: false, wavelengthIds } } : {}),
  };
}

function preparedSampleSaveAs(state: MethodEditorState): PreparedSampleSaveAs | { reason: string } | undefined {
  const { detail, fields, capabilities } = state;
  const base = detail?.configuration;
  const template = base?.sampleTemplate;
  const working = fields.sampleTemplate;
  if (!hasSamplePreparation(template) && !hasSamplePreparation(working)) return;
  if (isManualDormantConcentration(template) || isManualDormantConcentration(working)) {
    if (!detail?.methodId || !base || detail.draftVersion < 1 || detail.archivedAtUtc || detail.latestPublishedRevision ||
        detail.revisions.length || state.conflict ||
        !canCopyManualDormantConcentration(base, capabilities))
      return { reason: i18n.t('methods:store.manualDormantOnlyDraft') };
    if (base.methodType !== 'ScanningQuant' && base.methodType !== 'WavelengthQuant') return { reason: samplePreparationCopyUnavailable };
    if (base.methodType === 'ScanningQuant' ? !detail.scanningQuantDecimalText
      : detail.wavelengthDecimalText?.length !== base.wavelengths.length)
      return { reason: i18n.t('methods:store.preparedNeedExactOptics') };

    const savedFields = fieldsFromDetail(detail);
    const { name: _, description: __, calibration: oldCalibration, ...saved } = savedFields;
    const { name: ___, description: ____, calibration: newCalibration, ...current } = fields;
    const unchanged = (left: unknown, right: unknown) => JSON.stringify(left) === JSON.stringify(right);
    const canEditAnalyte = base.methodType === 'WavelengthQuant' && capabilities?.quantManualDormantAnalyteSaveAsVersion === 1;
    const canEditSampleOptics = canEditAnalyte && capabilities?.quantManualDormantSampleOpticsSaveAsVersion === 1;
    const canEditScanSample = base.methodType === 'ScanningQuant' && capabilities?.quantManualDormantScanSampleSaveAsVersion === 1;
    const canEditSampleText = capabilities?.quantPreparedSampleTextEditsVersion === 1;
    const savedWave = saved.wavelengthQuant?.quant;
    const currentWave = current.wavelengthQuant?.quant;
    const sameBaselineMode = base.methodType === 'WavelengthQuant' && savedWave &&
      savedWave.baselineMode === currentWave?.baselineMode;
    const editPoint1 = sameBaselineMode && (savedWave.baselineMode === 'OnePoint' || savedWave.baselineMode === 'TwoPoint') &&
      savedWave.basePoint1WavelengthId !== currentWave?.basePoint1WavelengthId;
    const editPoint2 = sameBaselineMode && savedWave.baselineMode === 'TwoPoint' &&
      savedWave.basePoint2WavelengthId !== currentWave?.basePoint2WavelengthId;
    const changedBaseline = editPoint1 || editPoint2;
    const changedAnalytical = base.methodType === 'WavelengthQuant' &&
      saved.wavelengthQuant?.analyticalWavelengthId !== current.wavelengthQuant?.analyticalWavelengthId;
    if (changedAnalytical && capabilities?.waveDormantAnalyticalEditsVersion !== 1)
      return { reason: i18n.t('methods:store.waveDormantAnalyticalUnsupported') };
    if (changedBaseline && capabilities?.waveDormantBaselineEditsVersion !== 1)
      return { reason: i18n.t('methods:store.waveDormantBaselineUnsupported') };
    const changedDisplay = !unchanged(template?.display ?? null, working?.display ?? null);
    if (changedDisplay && capabilities?.quantPreparedSampleDisplayEditsVersion !== 1)
      return { reason: i18n.t('methods:store.preparedSampleDisplayUnsupported') };
    const copyScope = canEditSampleOptics
      ? i18n.t('methods:store.dormantScopeOptics')
      : canEditAnalyte
      ? i18n.t('methods:store.dormantScopeAnalyte')
      : canEditScanSample
      ? i18n.t('methods:store.dormantScopeScan')
      : i18n.t('methods:store.dormantScopeDefault');
    function maskTemplate(raw: SampleTemplate | null | undefined) {
      if (!raw) return raw;
      const { display: _display, ...withoutDisplay } = raw;
      return { ...(changedDisplay ? withoutDisplay : raw), rows: raw.rows.map(row =>
        row.type === 'Sample' ? { ...row,
          ...(canEditSampleOptics || canEditScanSample ? { concentration: null } : {}),
          ...(canEditSampleText ? { sampleId: '', description: null, comments: null } : {}),
        } : row) };
    }
    const withoutCopyFields = (raw: typeof saved) => ({
      ...raw,
      ...((canEditAnalyte || changedBaseline || changedAnalytical) && raw.wavelengthQuant?.quant ? {
        wavelengthQuant: { ...raw.wavelengthQuant,
          ...(changedAnalytical ? { analyticalWavelengthId: '' } : {}),
          quant: { ...raw.wavelengthQuant.quant,
          ...(canEditAnalyte ? { componentName: '' } : {}),
          ...(editPoint1 ? { basePoint1WavelengthId: null } : {}),
          ...(editPoint2 ? { basePoint2WavelengthId: null } : {}),
        } },
      } : {}),
      ...(canEditSampleOptics ? {
        wavelengthRows: raw.wavelengthRows?.map(row => ({ ...row, input: '' })),
      } : {}),
      ...(canEditSampleOptics || canEditScanSample || canEditSampleText || changedDisplay ? {
        sampleTemplate: maskTemplate(raw.sampleTemplate),
      } : {}),
    });
    if (!unchanged(withoutCopyFields(saved), withoutCopyFields(current))) return { reason: copyScope };
    let configuration = base;
    let wavelengthDecimalText = detail.wavelengthDecimalText;
    if (canEditSampleOptics && base.methodType === 'WavelengthQuant' && template && working &&
        (!unchanged(template, working) || !unchanged(saved.wavelengthRows, current.wavelengthRows))) {
      const patch = preparedQuantPatch(base, detail, fields, savedFields, false, false, false);
      if ('reason' in patch) return patch;
      if (patch.configuration.methodType !== 'WavelengthQuant') return { reason: copyScope };
      configuration = { ...patch.configuration, sampleTemplate: { ...template, rows: template.rows.map((row, index) =>
        row.type === 'Sample' && row.id === working.rows[index]?.id && row.concentration !== working.rows[index].concentration
          ? { ...row, concentration: working.rows[index].concentration } : row) } };
      wavelengthDecimalText = patch.wavelengthDecimalText;
    }
    const editAnalyte = canEditAnalyte && currentWave && currentWave.componentName !== savedWave?.componentName;
    if ((editAnalyte || changedBaseline || changedAnalytical) && configuration.methodType === 'WavelengthQuant' &&
        configuration.quant && current.wavelengthQuant) {
      const parsed = parseWavelengthQuant(current.wavelengthQuant, current.wavelengthRows ?? []);
      if (!parsed.quant || parsed.issues.length) return { reason: parsed.issues[0]?.message ?? copyScope };
      const analyticalWavelengthId = parsed.analyticalWavelengthId;
      if (changedAnalytical && (!analyticalWavelengthId || !configuration.wavelengths.some(row => row.id === analyticalWavelengthId)))
        return { reason: copyScope };
      configuration = { ...configuration,
        ...(changedAnalytical && analyticalWavelengthId ? { analyticalWavelengthId } : {}),
        quant: { ...configuration.quant,
        ...(editAnalyte ? { componentName: parsed.quant.componentName } : {}),
        ...(editPoint1 ? { basePoint1WavelengthId: parsed.quant.basePoint1WavelengthId } : {}),
        ...(editPoint2 ? { basePoint2WavelengthId: parsed.quant.basePoint2WavelengthId } : {}),
      } };
    }
    if (canEditScanSample && configuration.methodType === 'ScanningQuant' && template && working && !unchanged(template, working)) {
      configuration = { ...configuration, sampleTemplate: { ...template, rows: template.rows.map((row, index) =>
        row.type === 'Sample' && row.id === working.rows[index]?.id && row.concentration !== working.rows[index].concentration
          ? { ...row, concentration: working.rows[index].concentration } : row) } };
    }
    let changedSampleText = false;
    if (canEditSampleText && configuration.sampleTemplate && working) {
      const copy = configuration.sampleTemplate;
      const rows = copy.rows.map((row, index) => {
        const edited = working.rows[index];
        if (!matchesOrdinarySample(row, edited) || sameSampleText(row, edited)) return row;
        changedSampleText = true;
        return { ...row, ...sampleText(edited) };
      });
      if (changedSampleText) configuration = { ...configuration, sampleTemplate: { ...copy, rows } };
    }
    if (changedDisplay && configuration.sampleTemplate)
      configuration = { ...configuration, sampleTemplate: { ...configuration.sampleTemplate, display: working?.display } };
    if (!unchanged(oldCalibration, newCalibration)) {
      if (!base.calibration || !oldCalibration || !newCalibration ||
          !unchanged(oldCalibration.standards, newCalibration.standards) ||
          (base.calibration.type !== 'Factor' && base.calibration.type !== 'SlopeIntercept'))
        return { reason: copyScope };
      const edited = copyPreparedCalibrationModel(base.calibration, newCalibration);
      if (!edited?.edits) return { reason: copyScope };
      configuration = { ...configuration, calibration: edited.settings };
    }
    return { configuration, scanningQuantDecimalText: detail.scanningQuantDecimalText,
      wavelengthDecimalText, ...(changedSampleText ? { preparedSampleTextEditsVersion: 1 } : {}),
      ...(changedDisplay ? { preparedSampleDisplayEditsVersion: 1 } : {}),
      ...(changedBaseline ? { preparedWaveDormantBaselineEditsVersion: 1 } : {}),
      ...(changedAnalytical ? { preparedWaveDormantAnalyticalEditsVersion: 1 } : {}) };
  }
  if (template?.preparationMode === 'Concentration' || working?.preparationMode === 'Concentration') {
    if (detail?.methodId && base && detail.draftVersion >= 1 && !detail.archivedAtUtc && !state.conflict &&
        canCopyManualConcentration(base, capabilities) && canCopyManualConcentration({ ...base, sampleTemplate: working,
          accessories: fields.accessories, processing: fields.processing }, capabilities)) return;
    return { reason: i18n.t('methods:store.manualCopyScope') };
  }
  if (!detail?.methodId || !base || detail.draftVersion < 1 || detail.archivedAtUtc || detail.latestPublishedRevision ||
      detail.revisions.length || state.conflict)
    return { reason: i18n.t('methods:store.preparedOnlyDraft') };
  if (capabilities?.quantPreparedSampleSaveAsVersion !== 1)
    return { reason: i18n.t('methods:store.preparedSaveAsServerUnsupported') };
  const canCopyWorking = capabilities.quantPreparedWorkingCopySaveAsVersion === 6;
  const canCopySettings = canCopyWorking && capabilities.quantPreparedWorkingCopySettingsVersion === 1;
  const canCopyWaveAnalysis = canCopySettings && capabilities.quantPreparedWaveAnalysisVersion === 1;
  const canCopyWaveTransitions = canCopyWaveAnalysis && capabilities.quantPreparedWaveAnalysisTransitionsVersion === 1;
  const canAppendResponses = canCopyWorking && capabilities.quantPreparedCalibrationAppendVersion === 1;
  const scope = canCopyWorking ? i18n.t('methods:store.preparedWorkingScope')
    : capabilities.quantPreparedCalibrationSaveAsVersion === 2
    ? i18n.t('methods:store.preparedCalibrationScope')
    : getPreparedSampleSaveAsScope();
  if ((base.methodType !== 'ScanningQuant' && base.methodType !== 'WavelengthQuant') ||
      base.instrumentModel !== 'Lambda 365+' || base.quant?.concentrationUnit !== dissolvedSolidUnit ||
      !template || !working || base.accessories != null ||
      (base.processing != null && (base.processing.preProcessChain.length !== 0 || base.processing.postProcessChain.length !== 0)) ||
      !isDerivedPreparation(template.preparationMode) || template.preparationMode !== working.preparationMode ||
      capabilities.quantDissolvedSolidPreparationVersion !== 1 ||
      (template.preparationMode === 'DissolvedAndDilution' ? !supportsDilutionPreparation(capabilities) : requiresDilutionPreparation(template)) ||
      template.rows.some(row => row.cell != null || row.targetTemperatureCOverride != null || row.autoSampler != null || row.sipper != null))
    return { reason: i18n.t('methods:store.preparedModelUnsupported') };
  if (base.methodType === 'ScanningQuant' ? !detail.scanningQuantDecimalText
    : detail.wavelengthDecimalText?.length !== base.wavelengths.length)
    return { reason: i18n.t('methods:store.preparedNeedExactOpticsRetry') };

  const rawConfigFields = ({ sampleTemplate: _, name: __, description: ___, calibration: ____, ...raw }: MethodFormFields) => raw;
  const unchanged = (left: unknown, right: unknown) => JSON.stringify(left) === JSON.stringify(right);
  const { rows: savedRows, display: savedDisplay, ...savedTable } = template;
  const { rows: workingRows, display: workingDisplay, ...workingTable } = working;
  const changedDisplay = !unchanged(savedDisplay ?? null, workingDisplay ?? null);
  if (changedDisplay && (!canCopyWorking || capabilities.quantPreparedSampleDisplayEditsVersion !== 1))
    return { reason: i18n.t('methods:store.preparedSampleDisplayUnsupported') };
  const savedFields = fieldsFromDetail(detail);
  if (!unchanged(savedTable, workingTable) || savedRows.length !== workingRows.length)
    return { reason: scope };
  let quantPatch: PreparedQuantPatch | undefined;
  if (!unchanged(rawConfigFields(fields), rawConfigFields(savedFields))) {
    if (!canCopyWorking && capabilities.quantPreparedQuantFieldsSaveAsVersion !== 3) return { reason: scope };
    const otherFields = (raw: ReturnType<typeof rawConfigFields>) => {
      if (base.methodType === 'ScanningQuant') {
        const { startWavelengthInput: _, endWavelengthInput: __, intervalInput, scanningQuant, ...rest } = raw;
        return { ...rest, ...(canCopySettings ? {} : { intervalInput }),
          scanningQuant: scanningQuant && { ...scanningQuant, componentName: '',
            ...(canCopySettings ? { speedInput: '', ordinateMode: '', baselineMode: '', signalStartNm: '',
              signalEndNm: '', basePoint1Nm: '', basePoint2Nm: '' } : {}) } };
      }
      const { wavelengthRows, wavelengthQuant, ...rest } = raw;
      return { ...rest, wavelengthRows: wavelengthRows?.map(row => ({ ...row, input: '' })),
        wavelengthQuant: wavelengthQuant && { ...wavelengthQuant, ...(canCopySettings ? { analyticalWavelengthId: '' } : {}),
        quant: wavelengthQuant.quant && { ...wavelengthQuant.quant, componentName: '', ...(canCopyWaveAnalysis ? {
          baselineMode: '', basePoint1WavelengthId: null, basePoint2WavelengthId: null, ordinateMode: '', signalEndWavelengthId: null,
        } : {}) } } };
    };
    if (!unchanged(otherFields(rawConfigFields(fields)), otherFields(rawConfigFields(savedFields))))
      return { reason: canCopySettings ? (base.methodType === 'WavelengthQuant'
        ? i18n.t(canCopyWaveTransitions ? 'methods:store.preparedWaveTransitionsScope'
          : canCopyWaveAnalysis ? 'methods:store.preparedWaveAnalysisScope'
          : 'methods:store.preparedWaveOpticsScope')
        : i18n.t('methods:store.preparedScanSettingsScope'))
        : i18n.t(canCopyWorking ? 'methods:store.preparedQuantWorkingScope' : 'methods:store.preparedQuantSeparateScope') };
    const patch = preparedQuantPatch(base, detail, fields, savedFields, canCopySettings, canCopyWaveAnalysis, canCopyWaveTransitions);
    if ('reason' in patch) return patch;
    quantPatch = patch;
  }

  const baseCalibration = base.calibration;
  let calibration = baseCalibration;
  let calibrationEdits: NonNullable<CreateMethodPayload['preparedCalibrationEdits']> | undefined;
  let calibrationAppends: NonNullable<CreateMethodPayload['preparedCalibrationAppends']> | undefined;
  let calibrationModelEdits: NonNullable<CreateMethodPayload['preparedCalibrationModelEdits']> | undefined;
  let preparationCalibrationSettings: NonNullable<CreateMethodPayload['preparedWorkingCopySettingsEdits']>['calibration'];
  if (!unchanged(savedFields.calibration, fields.calibration)) {
    if ((!canCopyWorking && capabilities.quantPreparedCalibrationSaveAsVersion !== 2) || !baseCalibration || !fields.calibration)
      return { reason: scope };
    const extra = canCopySettings ? preparedCalibrationSettingsPatch(baseCalibration, fields.calibration) : undefined;
    if (extra && 'reason' in extra) return extra;
    preparationCalibrationSettings = extra?.intent;
    const model = canCopyWorking ? copyPreparedCalibrationModel(extra?.settings ?? baseCalibration, fields.calibration) : undefined;
    if (model === null)
      return { reason: i18n.t(canCopySettings ? 'methods:store.preparedCalibrationSettingsInvalid' : 'methods:store.preparedCalibrationModelInvalid') };
    // Existing IDs retain their saved order even when the editor moves one to
    // the end on edit. Only newly authored records produce the append intent.
    const responseFields = model ? { ...calibrationFields(baseCalibration), standards: fields.calibration.standards } : fields.calibration;
    const savedResponseIds = new Set(baseCalibration.standards.map(entry => entry.rowId));
    const additions = responseFields.standards.filter(entry => !savedResponseIds.has(entry.rowId));
    if (additions.length) {
      if (!canAppendResponses)
        return { reason: i18n.t('methods:store.preparedAppendUnsupported') };
      const available = new Set(savedRows.filter(row => row.type === 'Standard').map(row => row.id));
      calibrationAppends = [];
      for (const { rowId, response: raw, excluded } of additions) {
        const response = raw === '' ? null : raw;
        if (!available.delete(rowId) || typeof excluded !== 'boolean' || (response === null ? !excluded :
          typeof response !== 'string' || exactCalibrationNumber(response) === null))
          return { reason: i18n.t('methods:store.preparedAppendInvalid') };
        calibrationAppends.push({ rowId, response, excluded });
      }
    }
    const edited = copyEditedCalibrationStandards(baseCalibration, additions.length
      ? { ...responseFields, standards: responseFields.standards.filter(entry => savedResponseIds.has(entry.rowId)) }
      : responseFields);
    if (!edited) return { reason: i18n.t(canAppendResponses ? 'methods:store.preparedStandardsInvalidAppend'
      : canCopySettings ? 'methods:store.preparedStandardsInvalidSettings' : 'methods:store.preparedStandardsInvalidBasic') };
    if (edited !== baseCalibration) {
      calibrationEdits = edited.standards.filter((entry, index) => entry !== baseCalibration.standards[index])
        .map(({ rowId, response, excluded }) => ({ rowId, response, excluded }));
    }
    calibrationModelEdits = model?.edits;
    calibration = model ? { ...model.settings, standards: edited.standards } : edited;
    if (calibrationAppends) calibration = { ...calibration, standards: [...calibration.standards, ...calibrationAppends] };
  }

  const rows = savedRows.slice();
  const canEditSampleText = canCopyWorking && capabilities.quantPreparedSampleTextEditsVersion === 1;
  let changedSampleText = false;
  let changedSample = false;
  let changedStandardControl = false;
  for (let index = 0; index < rows.length; index++) {
    const saved = rows[index]!;
    const edited = workingRows[index]!;
    const { dissolvedSolid: oldPrep, ...savedFields } = saved;
    const { dissolvedSolid: newPrep, ...editedFields } = edited;
    const withText = canEditSampleText && matchesOrdinarySample(saved, edited) && !sameSampleText(saved, edited);
    if (!unchanged(withText ? { ...savedFields, ...sampleText(edited) } : savedFields, editedFields)) return { reason: scope };
    if (withText) {
      rows[index] = { ...saved, ...sampleText(edited) };
      changedSampleText = true;
    }
    if (unchanged(oldPrep, newPrep)) continue;
    const standardControl = saved.type === 'Standard' || saved.type === 'Control';
    if ((!standardControl && saved.type !== 'Sample') || (template.preparationMode === 'DissolvedSolid' && newPrep?.dilution != null))
      return { reason: scope };
    if (standardControl && !canCopyWorking && capabilities.quantPreparedStandardControlSaveAsVersion !== 5)
      return { reason: i18n.t('methods:store.preparedStdCtrlUnsupported') };
    if (!newPrep?.weightMg?.trim() || !newPrep.preparationVolumeMl?.trim() ||
        (template.preparationMode === 'DissolvedAndDilution' &&
         (!newPrep.dilution?.aliquotVolumeMl?.trim() || !newPrep.dilution.finalVolumeMl?.trim())))
      return { reason: i18n.t(standardControl ? 'methods:store.preparedStdCtrlIncomplete' : 'methods:store.preparedSampleIncomplete') };
    rows[index] = { ...rows[index]!, dissolvedSolid: newPrep };
    if (standardControl) changedStandardControl = true;
    else changedSample = true;
  }
  if (!canCopyWorking && changedStandardControl && (quantPatch?.preparedQuantEdits || calibrationEdits !== undefined))
    return { reason: i18n.t('methods:store.preparedStdCtrlConflict') };
  const composition = !!quantPatch?.preparedQuantEdits && (changedSample || calibrationEdits !== undefined);
  if (!canCopyWorking && composition && capabilities.quantPreparedCompositionSaveAsVersion !== 4)
    return { reason: i18n.t('methods:store.preparedCompositionUnsupported') };
  const settingsEdits = preparationCalibrationSettings
    ? { ...quantPatch?.preparedWorkingCopySettingsEdits, calibration: preparationCalibrationSettings }
    : quantPatch?.preparedWorkingCopySettingsEdits;
  const useWorkingVersion = canCopyWorking && (changedDisplay || changedSampleText || changedSample || changedStandardControl ||
    quantPatch?.preparedQuantEdits || calibrationEdits || calibrationModelEdits || settingsEdits || calibrationAppends);
  return { ...quantPatch, configuration: { ...(quantPatch?.configuration ?? base), sampleTemplate: { ...template, rows, ...(changedDisplay ? { display: workingDisplay } : {}) },
    ...(calibrationEdits || calibrationModelEdits || preparationCalibrationSettings || calibrationAppends ? { calibration } : {}) },
    ...(calibrationEdits ? { preparedCalibrationEdits: calibrationEdits } : {}),
    ...(calibrationAppends ? { preparedCalibrationAppends: calibrationAppends } : {}),
    ...(calibrationModelEdits ? { preparedCalibrationModelEdits: calibrationModelEdits } : {}),
    ...(settingsEdits ? { preparedWorkingCopySettingsEdits: settingsEdits } : {}),
    ...(changedSampleText ? { preparedSampleTextEditsVersion: 1 } : {}),
    ...(changedDisplay ? { preparedSampleDisplayEditsVersion: 1 } : {}),
    ...(useWorkingVersion ? { preparedCopyVersion: 6 as const } : changedStandardControl ? { preparedCopyVersion: 5 as const }
      : composition ? { preparedCopyVersion: 4 as const } : {}),
    ...(quantPatch ? {} : base.methodType === 'ScanningQuant' ? { scanningQuantDecimalText: detail.scanningQuantDecimalText }
      : { wavelengthDecimalText: detail.wavelengthDecimalText }) };
}

export function ordinaryPreparedSaveAsUnavailableReason(state: MethodEditorState) {
  const candidate = preparedSampleSaveAs(state);
  return candidate && 'reason' in candidate ? candidate.reason : undefined;
}

export function isStagedPreparedClone(detail: WavelengthScanMethodDetail | null) {
  const template = detail?.configuration.sampleTemplate;
  return !!detail && !detail.methodId && detail.origin?.operation === 'Clone' &&
    hasSamplePreparation(template) && !isCleanManualConcentration(template);
}

export function methodLibraryCloneUnavailableReason(type?: string, detail?: WavelengthScanMethodDetail, capabilities?: Lambda35PeakCapabilities) {
  if (detail && !isNewMethodModel(detail.configuration.instrumentModel)) return i18n.t('methods:store.cloneTypeUnsupported');
  if (detail && isManualDormantConcentration(detail.configuration.sampleTemplate) &&
      (detail.latestPublishedRevision || detail.revisions.length))
    return i18n.t('methods:store.cloneManualOnlyDraft');
  if (detail && hasSamplePreparation(detail.configuration.sampleTemplate) &&
      !canCopyManualConcentration(detail.configuration, capabilities) &&
      !canCloneStagedQuant(detail.configuration, capabilities)) return samplePreparationCopyUnavailable;
  if (type === 'Scan') return undefined;
  if (type !== 'ScanningQuant' && type !== 'WavelengthProgram' && type !== 'WavelengthQuant' &&
      type !== 'TimeDrive' && type !== 'ThermalDenaturation')
    return i18n.t('methods:store.cloneTypeUnsupported');

  const configuration = detail?.configuration;
  const accessories = configuration?.accessories;
  const { legacyAutoSampler: sampler, peltier, sipper, linearCellChanger, stirrer } = accessories ?? {};
  const correction = peltier?.ptck?.correction;
  // This verified copy path excludes processing chains and the resources they may reference.
  const processing = configuration?.processing;
  const noProcessing = processing == null ||
    (Array.isArray(processing.preProcessChain) && processing.preProcessChain.length === 0 &&
      Array.isArray(processing.postProcessChain) && processing.postProcessChain.length === 0);
  const sipperTimings = [sipper?.fillSeconds, sipper?.purgeSeconds, sipper?.delaySeconds];
  const withPump = configuration?.instrumentModel === 'Lambda 365+';
  const activeProgramSipper = type === 'WavelengthProgram' && sipper?.enabled === true;
  const programStirrer = stirrer == null || (Object.keys(stirrer).every(key =>
    key === 'enabled' || key === 'speed' || key === 'description') &&
    (stirrer.enabled === false ? stirrer.speed == null && stirrer.description == null
      : stirrer.enabled === true && ['Stop', 'Low', 'Medium', 'High'].includes(stirrer.speed ?? '')));
  const exactProgramSipperShape = type === 'WavelengthProgram' && sipper != null
    && typeof sipper.enabled === 'boolean' && configuration?.methodType === 'WavelengthProgram'
    && withPump
    && configuration.schemaVersion === 1 && detail?.acquisitionType === null
    && sipperTimings.every(value => value != null) && sipper.pumpSpeedRpm != null
    && Object.keys(accessories ?? {}).every(key => key === 'sipper' || key === 'stirrer')
    && Object.keys(sipper).every(key => ['enabled', 'flush', 'promptBeforeFlushing', 'description',
      'fillSeconds', 'purgeSeconds', 'delaySeconds', 'pumpSpeedRpm'].includes(key))
    && programStirrer
    && (configuration.sampleTemplate?.rows.every(row => row.autoSampler == null &&
      row.targetTemperatureCOverride == null && row.cell == null) ?? true);
  const exactSipperClone = detail && ((type === 'ScanningQuant' && withPump) || exactProgramSipperShape)
    && noProcessing && hasSipperPrecision(detail);
  const samplerDefaults = [sampler?.probeDepthMm, sampler?.fillSeconds, sampler?.purgeSeconds, sampler?.delaySeconds];
  const s23CloneLane = type === 'WavelengthProgram' && detail?.configuration.instrumentModel === 'Lambda 365+'
    && sampler?.enabled === true && sampler.model === 'S23';
  const exactSamplerClone = s23CloneLane && noProcessing
    && sipper == null && peltier == null && linearCellChanger == null && stirrer == null
    && samplerDefaults.every(value => value != null)
    && consistentAutoSamplerProjection(sampler, detail.autoSamplerDecimalText);
  const ptckBaseDefaults = [peltier?.targetTemperatureC, peltier?.ptck?.errorRangeC, correction?.startC, correction?.endC,
    correction?.intervalC, correction?.errorRangeC];
  const ptckPreciseDefaults = [correction?.rateCPerMin, correction?.holdMinutes, correction?.waitMinutes];
  const ptckCloneLane = type === 'WavelengthProgram' && detail?.configuration.instrumentModel === 'Lambda 365+'
    && peltier?.enabled === true && peltier.kind === 'PTCK';
  const exactPtckClone = ptckCloneLane && noProcessing
    && sampler == null && sipper == null && stirrer == null && peltier.routine == null
    && peltier.ptck?.predicted === true && typeof correction?.precise === 'boolean'
    && linearCellChanger?.enabled === true && linearCellChanger.slotCount === 6
    && ptckBaseDefaults.every(value => value != null)
    && (!correction.precise || ptckPreciseDefaults.every(value => value != null))
    && consistentPeltierProjection(peltier, detail.peltierDecimalText);
  if ((!exactSamplerClone && (s23CloneLane || samplerDefaults.some(value => value != null)))
    || (!exactPtckClone && (ptckCloneLane ||
      [...ptckBaseDefaults, ...ptckPreciseDefaults].some(value => value != null)))
    || (!exactSipperClone && (activeProgramSipper || sipper?.pumpSpeedRpm != null || sipperTimings.some(value => value != null))))
    return i18n.t('methods:store.cloneAccessoryUnsupported');
  return undefined;
}

export function readMethodLibraryClone(detail: WavelengthScanMethodDetail, capabilities?: Lambda35PeakCapabilities) {
  if (!detail.methodId || detail.archivedAtUtc ||
      methodLibraryCloneUnavailableReason(detail.configuration.methodType, detail, capabilities)) return undefined;
  try {
    const { configuration, scanningQuantDecimalText, wavelengthDecimalText, timeDriveDecimalText, thermalDecimalText, sipperDecimalText, autoSamplerDecimalText, peltierDecimalText } = readEditableDetail(detail);
    return { methodType: configuration.methodType, configuration, scanningQuantDecimalText, wavelengthDecimalText, timeDriveDecimalText, thermalDecimalText,
      ...(sipperDecimalText ? { sipperDecimalText } : {}), ...(autoSamplerDecimalText ? { autoSamplerDecimalText } : {}),
      ...(peltierDecimalText ? { peltierDecimalText } : {}) };
  } catch (error) {
    if (!(error instanceof UnsupportedMethodEditorError)) throw error;
    return undefined;
  }
}

export interface SaveMethodCopyInput extends DraftDestination {
  name: string;
  description: string;
  targetModel?: (typeof newMethodModels)[number];
  omitCalibrationResponses?: boolean;
  omitScanBaselines?: boolean;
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

export const isUnsavedMethod = (detail: WavelengthScanMethodDetail) => detail.methodId === '';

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

export const defaultBaselineCorrection: MethodBaselineCorrectionSettings = {
  collectionType: 'AlwaysTaskStart',
  neverExpire: false,
  expireUnit: 'hours',
  expireTime: 8,
};

export const defaultOutputOptions: MethodOutputOptionsSettings = {
  reportTemplate: 'Standard_Quant_Report_v2',
  printFreq: 'WhenTaskCompleted',
  saveToDb: true,
  precisionMode: 'Decimal',
  decimalPlaces: 4,
  sigFigs: 4,
  linearInterpolation: true,
};

export function formatOutputNumber(value: number, options: MethodOutputOptionsSettings): string {
  return options.precisionMode === 'Decimal'
    ? value.toFixed(Math.min(9, Math.max(0, Math.trunc(options.decimalPlaces))))
    : value.toPrecision(Math.min(9, Math.max(1, Math.trunc(options.sigFigs))));
}

function normalizeSop(sop: MethodSopSettings | null | undefined): MethodSopSettings | null {
  if (!sop) return null;
  const title = sop.title?.trim() || null;
  const content = sop.content?.trim() || null;
  return title || content ? { title, content } : null;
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

const historyLimit = 30;

function buildCopyDraftName(baseName: string): string {
  const trimmed = baseName.trim() || i18n.t('methods:store.copyNameFallback');
  const suffix = i18n.t('methods:store.copyNameSuffix');
  if (trimmed.endsWith(suffix)) {
    return trimmed.slice(0, 200);
  }
  const maxBaseLength = 200 - suffix.length;
  return `${trimmed.slice(0, maxBaseLength)}${suffix}`;
}

export function createMethodEditorController(
  target: string | NewMethodDraft,
  api: MethodApiClient,
  onMetaChange?: (meta: { title: string; dirty: boolean }) => void,
  onReleased?: () => void,
  onPersisted?: (detail: WavelengthScanMethodDetail) => void,
  onSaved?: () => void,
) {
  let methodId = typeof target === 'string' ? target : '';
  let pendingPublication: { methodId: string; draftVersion: number; requestId: string } | undefined;
  let pendingFirstSave: { payload: CreateMethodPayload; editSeq: number } | undefined;
  let pendingOrdinaryCopy: { payload: CreateMethodPayload; preparedCopyVersion?: 4 | 5 | 6 } | undefined;
  let pendingSaveAs: { payload: CreateMethodPayload; editSeq: number; base: EditableMethodDetail } | undefined;
  let inlineEdit: { commit: () => void } | undefined;
  let blockedLocalSave: MethodValidationResult | undefined;
  let saveAsAction: (() => void) | undefined;
  let equationEditorVisible = false;
  const store = createStore<MethodEditorState>()(() => ({
    methodId,
    loadState: 'idle',
    loadError: '',
    detail: null,
    capabilities: null,
    referenceProfile: null,
    fields: emptyFields,
    editSeq: 0,
    equationText: null,
    formatTable: null,
    undoStack: [],
    redoStack: [],
    busy: null,
    actionError: '',
    actionNotice: '',
    currentValidation: null,
    scanPreview: null,
    calibrationSnapshot: null,
    fieldErrors: {},
    conflict: null,
    conflictDialogOpen: false,
    conflictActionError: '',
    firstSaveDestination: typeof target === 'string' ? {} : { folderId: target.folderId, newFolder: target.newFolder },
    firstSaveRecovery: null,
  }));

  function notifyMeta() {
    const state = store.getState();
    if (!state.detail) return;
    const dirty = state.loadState === 'ready' && isMethodDirty(state.detail, state.fields, currentCalibrationSnapshot(state)?.result?.effectiveSampleConcentrations ?? undefined);
    const title = state.fields.name.trim() || state.detail.name;
    onMetaChange?.({ title, dirty });
  }

  async function load(force = false) {
    const { loadState, equationText } = store.getState();
    if (loadState === 'loading' || (!force && loadState === 'ready')) return;
    if (equationText && !guardStagedEditors()) return;
    store.setState({ loadState: 'loading', loadError: '', actionError: '' });
    try {
      const [loaded, capabilities] = await Promise.all([
        methodId ? api.getMethod(methodId) : Promise.resolve(null),
        store.getState().capabilities ? Promise.resolve(store.getState().capabilities!) : api.getCapabilities(),
      ]);
      const model = loaded?.configuration.instrumentModel ??
        (typeof target === 'string' ? undefined : target.configuration?.instrumentModel ?? target.instrumentModel) ?? nativeScanModel;
      const methodType = loaded?.configuration.methodType ?? (typeof target === 'string' ? undefined : target.methodType);
      const referenceProfile = model !== nativeScanModel
        ? await api.getReferenceScanProfile?.(model) ?? null : null;
      if (methodType === 'Scan' && model !== nativeScanModel && !referenceProfile) throw new UnsupportedMethodEditorError();
      const detail = loaded ? readEditableDetail(loaded) : unsavedDetail(target as NewMethodDraft, capabilities, referenceProfile);
      if (isStagedPreparedClone(detail)) {
        if (!canCloneStagedQuant(detail.configuration, capabilities))
          throw new UnsupportedMethodEditorError(samplePreparationCopyUnavailable);
        readEditableDetail(detail, true);
      } else if (isUnsavedMethod(detail) && detail.origin?.operation === 'Clone' &&
          isCleanManualConcentration(detail.configuration.sampleTemplate)) {
        if (!canCopyManualConcentration(detail.configuration, capabilities))
          throw new UnsupportedMethodEditorError(samplePreparationCopyUnavailable);
        readEditableDetail(detail, true);
      }
      if (isQuant(detail.configuration.methodType) && hasSamplePreparation(detail.configuration.sampleTemplate) && capabilities.quantDissolvedSolidPreparationVersion !== 1)
        throw new UnsupportedMethodEditorError(i18n.t('methods:store.serverPreparationUnsupported'));
      if (isQuant(detail.configuration.methodType) && requiresDilutionPreparation(detail.configuration.sampleTemplate) && !supportsDilutionPreparation(capabilities))
        throw new UnsupportedMethodEditorError(i18n.t('methods:store.serverDilutionUnsupported'));
      const fields = fieldsFromDetail(detail);
      store.setState((prev) => ({
        loadState: 'ready',
        loadError: '',
        detail,
        capabilities,
        referenceProfile,
        fields,
        editSeq: prev.editSeq + 1,
        undoStack: [],
        redoStack: [],
        currentValidation: null,
        scanPreview: null,
        fieldErrors: {},
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
      }));
      notifyMeta();
    } catch (error) {
      const message = error instanceof ApiError || error instanceof UnsupportedMethodEditorError ? error.message : i18n.t('methods:store.loadFailed');
      store.setState({ loadState: 'error', loadError: message });
    }
  }

  // Inline controls (such as a grid cell) may need to finish editing synchronously.
  // Separate Apply/Cancel workspaces never register here.
  function registerPendingEdit(commit: () => void) {
    const registration = { commit };
    inlineEdit = registration;
    return () => {
      if (inlineEdit === registration) inlineEdit = undefined;
    };
  }

  function registerSaveAsAction(action: () => void) {
    saveAsAction = action;
    return () => {
      if (saveAsAction === action) saveAsAction = undefined;
    };
  }

  function commitPendingEdit(): undefined {
    inlineEdit?.commit();
    return undefined;
  }

  function changeWorkingCopy(
    fields: MethodFormFields,
    undoStack: readonly MethodFormFields[],
    redoStack: readonly MethodFormFields[],
    notice = '',
    finishFormula = false,
  ) {
    store.setState((prev) => ({
      fields,
      ...(finishFormula ? { equationText: null } : {}),
      undoStack,
      redoStack,
      editSeq: prev.editSeq + 1,
      currentValidation: null,
      scanPreview: null,
      fieldErrors: {},
      actionError: '',
      actionNotice: notice,
      conflictActionError: '',
    }));
    notifyMeta();
  }

  function applyWorkingFields(patch: Partial<MethodFormFields>, notice?: string, finishFormula = false) {
    const state = store.getState();
    if (state.loadState !== 'ready' || state.busy === 'reload' || isControlledMethod(state.detail) || state.detail?.archivedAtUtc) return;
    const keys = (Object.keys(patch) as (keyof MethodFormFields)[]).filter(key => !Object.is(state.fields[key], patch[key]));
    if (keys.length === 0 || (isStagedPreparedClone(state.detail) && keys.some(key => key !== 'name' && key !== 'description'))) return;
    changeWorkingCopy({ ...state.fields, ...patch }, [...state.undoStack.slice(-(historyLimit - 1)), state.fields], [], notice, finishFormula);
  }

  function applyFields(patch: Partial<MethodFormFields>, notice?: string) {
    applyWorkingFields(patch, notice);
  }

  function setField<K extends keyof MethodFormFields>(key: K, value: MethodFormFields[K]) {
    const state = store.getState();
    if (state.loadState !== 'ready') return;
    const nextFields: MethodFormFields = { ...state.fields, [key]: value };
    if (key === 'sampleTemplate') {
      const profile = state.detail?.configuration.instrumentModel === state.capabilities?.targetModel
        ? state.capabilities : state.referenceProfile;
      nextFields.sampleTemplate = assignSampleCells(nextFields.sampleTemplate,
        nextFields.accessories?.linearCellChanger, 'added', state.fields.sampleTemplate);
      nextFields.sampleTemplate = changeSamplerRows(nextFields.sampleTemplate,
        samplerLayout(nextFields.accessories?.legacyAutoSampler, profile?.referenceAutoSampler), 'added', state.fields.sampleTemplate).template;
    }
    if (key === 'measurementMode' && isEnergyMode(nextFields.measurementMode)) {
      nextFields.use100Baseline = false;
      nextFields.use0Baseline = false;
    }
    if (
      state.detail?.configuration.methodType !== 'Scan' &&
      (key === 'measurementMode' || key === 'slitBandwidthNm' || key === 'uvLampEnabled' ||
        key === 'visibleLampEnabled' || key === 'lampSwitchWavelengthInput')
    ) {
      nextFields.opticsActive = true;
    }
    if (state.detail?.configuration.methodType === 'ThermalDenaturation' && key === 'wavelengthRows') {
      const rows = nextFields.wavelengthRows ?? [];
      nextFields.thermalWavelengthInput = rows[0]?.input ?? '';
      if (rows.length > 1 || state.fields.thermalWavelengthsActive) {
        nextFields.thermalWavelengthsActive = true;
      }
    }
    let intervalAdjustment = '';
    if (key === 'scanSpeedCode') {
      const speed = state.referenceProfile?.speeds.find((option) => option.speedNmPerMin === nextFields.scanSpeedCode);
      const interval = parseStrictFiniteNumber(nextFields.intervalInput);
      if (speed && interval !== null &&
          !(speed.intervalsNm?.includes(interval) ?? (interval >= speed.minIntervalNm && interval <= speed.maxIntervalNm))) {
        nextFields.intervalInput = String(speed.minIntervalNm);
        intervalAdjustment = i18n.t('methods:store.intervalAdjusted', { from: interval, to: speed.minIntervalNm });
      }
    }
    applyFields(nextFields, intervalAdjustment);
  }

  function openFormatTable(issue?: { columnId: string; editSeq: number }): boolean {
    commitPendingEdit();
    const state = store.getState();
    if (state.loadState !== 'ready' || state.busy !== null || state.formatTable || state.equationText ||
        isControlledMethod(state.detail) || state.detail?.archivedAtUtc || isStagedPreparedClone(state.detail) || (issue && issue.editSeq !== state.editSeq)) return false;
    store.setState({ formatTable: { base: state.fields.sampleTemplate, dirty: false, initialColumnId: issue?.columnId } });
    return true;
  }

  function setFormatTableDirty(dirty: boolean) {
    const { formatTable } = store.getState();
    if (formatTable && formatTable.dirty !== dirty)
      store.setState({ formatTable: { ...formatTable, dirty, notice: undefined } });
  }

  function finishFormatTable(
    display?: SampleTableDisplay,
    preparationMode?: SamplePreparationMode,
    replicates?: number,
    templatePatch?: {
      columns?: SampleColumn[];
      rows?: SampleRow[];
      formatSettings?: SampleTableFormatSettings;
      preparationMode?: string;
    },
  ): boolean {
    const state = store.getState();
    const applying = display !== undefined || preparationMode !== undefined || replicates !== undefined || templatePatch !== undefined;
    if (!state.formatTable || (applying && (state.busy !== null || !state.formatTable.dirty ||
        state.formatTable.base !== state.fields.sampleTemplate))) return false;
    if (preparationMode) {
      const detail = state.detail;
      const unit = state.fields.scanningQuant?.concentrationUnit ?? state.fields.wavelengthQuant?.quant?.concentrationUnit;
      if (!detail || !isQuant(detail.configuration.methodType) ||
          (isUnsavedMethod(detail) && detail.origin) || state.capabilities?.quantDissolvedSolidPreparationVersion !== 1 ||
          (isDerivedPreparation(preparationMode) && unit !== dissolvedSolidUnit) ||
          (preparationMode === 'DissolvedAndDilution' && !supportsDilutionPreparation(state.capabilities))) return false;
    }
    if (templatePatch?.preparationMode !== undefined) {
      const detail = state.detail;
      if (!detail || detail.archivedAtUtc) return false;
      const allowed = detail.configuration.methodType === 'TimeDrive'
        ? ['None', 'Dilution', 'SubstrateConcentration']
        : ['None', 'Factor', 'Dilution', 'DissolvedSolid', 'DissolvedAndDilution'];
      if (!isQuant(detail.configuration.methodType) && !allowed.includes(templatePatch.preparationMode)) return false;
    }
    const baseTemplate = state.fields.sampleTemplate ?? EMPTY_SAMPLE_TEMPLATE;
    const resizedTemplate = templatePatch?.rows !== undefined
      ? {
          ...baseTemplate,
          rows: templatePatch.rows,
          ...(replicates === undefined ? {} : { replicatesPerSample: replicates }),
        }
      : replicates === undefined ? baseTemplate : state.detail && !state.detail.archivedAtUtc && !preparationMode
        ? planSampleReplicates(baseTemplate, replicates, state.detail.configuration.methodType)?.apply() : null;
    if (!resizedTemplate) return false;
    store.setState({ formatTable: null });
    if (applying) {
      const combined: SampleTemplate = {
        ...resizedTemplate,
        ...(templatePatch?.columns === undefined ? {} : { columns: templatePatch.columns }),
        ...(templatePatch?.formatSettings === undefined ? {} : { formatSettings: templatePatch.formatSettings }),
        ...(display === undefined ? {} : { display }),
        ...(preparationMode !== undefined
          ? { preparationMode }
          : templatePatch?.preparationMode !== undefined
            ? { preparationMode: templatePatch.preparationMode }
            : {}),
      };
      const methodType = state.detail?.configuration.methodType;
      const reconcile = templatePatch?.columns !== undefined || combined.preparationMode !== baseTemplate.preparationMode;
      applyFields({ sampleTemplate: reconcile && methodType ? reconcileSampleTableDisplay(combined, {
        allowConcentration: sampleConcentrationVisible(methodType, combined.preparationMode),
        hasFactor: sampleFactorVisible(methodType, combined.preparationMode),
      }) : combined });
    }
    return true;
  }

  function beginEquationText(chain: ChainKey, stepId: string) {
    const state = store.getState();
    const configuration = state.fields.processing;
    if (!equationEditorVisible || state.loadState !== 'ready' || state.busy !== null || state.formatTable || state.equationText ||
        !state.detail || isControlledMethod(state.detail) || state.detail.archivedAtUtc || !configuration || state.conflictDialogOpen) return;
    const matches = configuration[chain].filter(({ id }) => id === stepId);
    const step = matches[0];
    if (matches.length !== 1 || step.type !== 'Equation') return;
    const originalText = step.equation?.text ?? '';
    store.setState({ equationText: {
      chain, step, configuration, methodId: state.methodId, editSeq: state.editSeq,
      draftVersion: state.detail.draftVersion, processingRevision: state.detail.processingRevision,
      name: step.name ?? '', variableName: step.parameters.variableName ?? '',
      originalText, text: originalText, operands: step.equation?.operands ?? emptyEquationOperands,
      equationResult: step.equation?.equationResult ?? undefined,
      condition: step.equation?.condition ?? undefined,
      visible: true,
    } });
  }

  function setEquationTextVisible(visible: boolean) {
    equationEditorVisible = visible;
    const { equationText } = store.getState();
    if (equationText && equationText.visible !== visible)
      store.setState({ equationText: { ...equationText, visible } });
  }

  function invalidateEquationText() {
    const { equationText } = store.getState();
    if (equationText && !equationText.stale) store.setState({ equationText: { ...equationText, stale: true } });
  }

  function stageEquationText(expected: EquationTextDraft, {
    name = expected.name,
    variableName = expected.variableName,
    text = expected.text,
    operands = expected.operands,
    equationResult = expected.equationResult,
    condition = expected.condition,
  }: EquationTextChange) {
    if (store.getState().equationText !== expected || !expected.visible || expected.stale ||
        (name === expected.name && variableName === expected.variableName && text === expected.text &&
          operands === expected.operands && equationResult === expected.equationResult && condition === expected.condition) ||
        operands.length > maxMethodEquationOperands) return;
    store.setState({ equationText: { ...expected, name, variableName, text, operands, equationResult, condition,
      nameIssue: undefined, notice: undefined, operandIssue: undefined } });
  }

  function finishEquationText(expected: EquationTextDraft, apply: boolean) {
    const state = store.getState();
    if (state.equationText !== expected || !expected.visible) return;
    if (!apply) {
      store.setState({ equationText: null });
      return;
    }
    if (expected.stale || state.loadState !== 'ready' || state.busy !== null || state.methodId !== expected.methodId ||
        !state.detail || isControlledMethod(state.detail) || state.detail.archivedAtUtc || state.detail.draftVersion !== expected.draftVersion ||
        state.detail.processingRevision !== expected.processingRevision || state.editSeq !== expected.editSeq ||
        state.fields.processing !== expected.configuration) {
      invalidateEquationText();
      return;
    }
    const { chain, step, configuration, name, variableName, text, operands, equationResult, condition } = expected;
    const originalOperands = step.equation?.operands ?? emptyEquationOperands;
    const nameChanged = name !== step.name;
    const variableChanged = variableName !== (step.parameters.variableName ?? '');
    const textChanged = text !== expected.originalText;
    const inputsChanged = !sameEquationOperands(operands, originalOperands);
    const resultChanged = !sameEquationResult(equationResult, step.equation?.equationResult);
    const conditionChanged = !sameEquationCondition(condition, step.equation?.condition);
    if (!nameChanged && !variableChanged && !textChanged && !inputsChanged && !resultChanged && !conditionChanged) {
      store.setState({ equationText: null });
      return;
    }
    // Only validate and serialize edited fields. Older names or absent formula definitions can round-trip unchanged.
    const nameIssue = nameChanged || variableChanged ? firstEquationNameIssue(expected, nameChanged, variableChanged) : undefined;
    if (nameIssue) {
      store.setState({ equationText: { ...expected, nameIssue, notice: undefined, operandIssue: undefined } });
      return;
    }
    if (textChanged && (text.length > maxMethodFormulaLength || text.includes('\0'))) {
      store.setState({ equationText: { ...expected, notice: 'Formula accepts at most 512 characters and cannot contain a NUL character.' } });
      return;
    }
    const operandIssue = inputsChanged ? firstEquationOperandIssue(operands) : undefined;
    if (operandIssue) {
      store.setState({ equationText: { ...expected, operandIssue, notice: undefined } });
      return;
    }
    const nextEquation = textChanged || inputsChanged || resultChanged || conditionChanged ? {
      kind: step.equation?.kind ?? 'Formula',
      text,
      operands: inputsChanged ? operands : originalOperands,
      ...(equationResult ? { equationResult } : {}),
      ...(condition ? { condition } : {}),
    } : step.equation;
    const nextStep = {
      ...step, name,
      ...(variableChanged ? { parameters: { ...step.parameters, variableName } } : {}),
      ...(nextEquation ? { equation: nextEquation } : {}),
    };
    const updatedProcessing: ProcessingConfiguration = {
      ...configuration,
      [chain]: configuration[chain].map((item) => item === step ? nextStep : item),
    };
    applyWorkingFields({ processing: updatedProcessing }, undefined, true);
  }

  function guardStagedEditors(): boolean {
    const { equationText } = store.getState();
    if (equationText) {
      if (equationText.notice !== 'Apply or cancel the separate Formula edit before running a method command.')
        store.setState({ equationText: { ...equationText, notice: 'Apply or cancel the separate Formula edit before running a method command.' } });
      return false;
    }

    const { formatTable } = store.getState();
    if (!formatTable) return true;
    store.setState({ formatTable: { ...formatTable, notice: i18n.t('methods:store.guardFormatTable') } });
    return false;
  }

  function undo() {
    if (!guardStagedEditors()) return;
    commitPendingEdit();
    const state = store.getState();
    if (isControlledMethod(state.detail) || state.detail?.archivedAtUtc) return;
    const previous = state.undoStack.at(-1);
    if (!previous || state.loadState !== 'ready' || state.busy === 'reload') return;
    changeWorkingCopy(previous, state.undoStack.slice(0, -1), [...state.redoStack, state.fields]);
  }

  function redo() {
    if (!guardStagedEditors()) return;
    commitPendingEdit();
    const state = store.getState();
    if (isControlledMethod(state.detail) || state.detail?.archivedAtUtc) return;
    const next = state.redoStack.at(-1);
    if (!next || state.loadState !== 'ready' || state.busy === 'reload') return;
    changeWorkingCopy(next, [...state.undoStack, state.fields], state.redoStack.slice(0, -1));
  }

  function tryReadConflictServerDraft(currentDraft: WavelengthScanMethodDetail): EditableMethodDetail | null {
    try {
      return readEditableDetail(currentDraft);
    } catch (readError) {
      if (!(readError instanceof UnsupportedMethodEditorError)) throw readError;
      store.setState({ actionError: i18n.t('methods:store.editsPreserved', { message: readError.message }) });
      notifyMeta();
      return null;
    }
  }

  function setFirstSaveDestination(destination: DraftDestination): boolean {
    const { busy, firstSaveRecovery, equationText } = store.getState();
    if (methodId || equationText || busy !== null || pendingFirstSave || firstSaveRecovery?.kind === 'clone-source') return false;
    store.setState({ firstSaveDestination: destination, firstSaveRecovery: null, actionError: '' });
    return true;
  }

  function accessoryCommandText(fields: MethodFormFields) {
    const sipperDecimalText = sipperTextForSettings(fields.accessories?.sipper, fields.sipperDecimalText);
    const autoSamplerDecimalText = samplerTextForSettings(fields.accessories?.legacyAutoSampler, fields.autoSamplerDecimalText);
    const peltierDecimalText = peltierTextForSettings(fields.accessories?.peltier, fields.temperatureDecimalInputs);
    return { ...(sipperDecimalText ? { sipperDecimalText } : {}), ...(autoSamplerDecimalText ? { autoSamplerDecimalText } : {}),
      ...(peltierDecimalText ? { peltierDecimalText } : {}) };
  }

  function sameSaveEcho(left: unknown, right: unknown): boolean {
    // JSONB can reorder object keys. Keep arrays, raw strings and omission vs null as serialized.
    function orderedKeys(_key: string, value: unknown) {
      return value !== null && typeof value === 'object' && !Array.isArray(value)
        ? Object.fromEntries(Object.entries(value).sort(([a], [b]) => a < b ? -1 : a > b ? 1 : 0))
        : value;
    }
    return JSON.stringify(left, orderedKeys) === JSON.stringify(right, orderedKeys);
  }

  function rebindSaveEcho<T>(submitted: T, working: T, saved: T): T {
    return working === submitted && working !== saved && sameSaveEcho(working, saved) ? saved : working;
  }

  async function saveDraft(): Promise<boolean> {
    if (!guardStagedEditors()) return false;
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || state.busy !== null || state.firstSaveRecovery) return false;
    if (isControlledMethod(state.detail)) return false;
    if (state.detail.archivedAtUtc) {
      store.setState({ actionError: i18n.t('methods:store.saveArchived') });
      return false;
    }
    if (isQuant(state.detail.configuration.methodType) && hasSamplePreparation(state.fields.sampleTemplate) && state.capabilities?.quantDissolvedSolidPreparationVersion !== 1) {
      store.setState({ actionError: i18n.t('methods:store.savePreparationUnsupported') });
      return false;
    }
    if (isQuant(state.detail.configuration.methodType) && requiresDilutionPreparation(state.fields.sampleTemplate) && !supportsDilutionPreparation(state.capabilities)) {
      store.setState({ actionError: i18n.t('methods:store.saveDilutionUnsupported') });
      return false;
    }
    const preparedClone = isStagedPreparedClone(state.detail);
    if (preparedClone && !pendingFirstSave && !canCloneStagedQuant(state.detail.configuration, state.capabilities)) {
      store.setState({ actionError: samplePreparationCopyUnavailable });
      return false;
    }
    const base = state.detail.configuration;
    // Only a fresh command uses the live fields. A receipt retry must replay its frozen body.
    if (!pendingFirstSave && !preparedClone && isUnsavedMethod(state.detail) && state.detail.origin?.operation === 'Clone' &&
        (base.sampleTemplate?.preparationMode === 'Concentration' || state.fields.sampleTemplate?.preparationMode === 'Concentration') &&
        (!canCopyManualConcentration(base, state.capabilities) || !canCopyManualConcentration({ ...base,
          sampleTemplate: state.fields.sampleTemplate, accessories: state.fields.accessories, processing: state.fields.processing }, state.capabilities))) {
      store.setState({ actionError: i18n.t('methods:store.cloneManualConstraint') });
      return false;
    }
    const calibrationSnapshot = currentCalibrationSnapshot(state);
    const effective = calibrationSnapshot?.result?.effectiveSampleConcentrations ?? undefined;
    const name = state.fields.name.trim();
    // First save copies the checked snapshot, not form projections that could reorder
    // calibration responses or discard an explicitly null response entry.
    const parsed: ReturnType<typeof parseDraftInputs> = preparedClone ? {
      name, description: state.fields.description.trim() || null,
      configuration: name ? state.detail.configuration : null,
      scanningQuantDecimalText: state.detail.scanningQuantDecimalText ?? undefined,
      wavelengthDecimalText: state.detail.wavelengthDecimalText ?? undefined,
      issues: name ? [] : [{ severity: 'error', field: 'name', code: 'InvalidMethodName', message: i18n.t('methods:store.nameRequired') }],
    } : parseDraftInputs(state.fields, state.detail.configuration, false, effective,
      { preserveSavedNullResponses: !isUnsavedMethod(state.detail) });
    if (!parsed.configuration && !pendingFirstSave) {
      const localValidation = diagnostics(parsed.issues);
      blockedLocalSave = localValidation;
      store.setState({
        currentValidation: localValidation,
        fieldErrors: toFieldErrorMap(parsed.issues),
        actionError: parsed.issues[0]?.message ?? i18n.t('methods:store.fixDraftBeforeSave'),
      });
      return false;
    }

    // Capture target, base version, and edit sequence at submit time for isolation across tab switches/concurrent edits.
    const submittedDetail = state.detail;
    const submittedDraftVersion = submittedDetail.draftVersion;
    const submittedEditSeq = pendingFirstSave?.editSeq ?? state.editSeq;
    const freshBlankScan = !pendingFirstSave && !methodId && isUnsavedMethod(submittedDetail) && submittedDraftVersion === 0 &&
      typeof target !== 'string' && !target.configuration && !target.origin && target.methodType === 'Scan' &&
      parsed.configuration?.methodType === 'Scan';
    let directPost: WavelengthScanMethodDetail | undefined;

    store.setState({
      busy: 'save',
      actionError: '',
      actionNotice: '',
      fieldErrors: {},
      conflictActionError: '',
    });
    try {
      // Never retry an uncertain first save with changed content. Reconcile the exact original
      // request first, keeping any subsequent input edits in the working copy.
      if (!pendingFirstSave && isUnsavedMethod(submittedDetail) && parsed.configuration) {
        const configuration = !preparedClone && submittedDetail.origin?.operation === 'Clone'
          ? preserveManualCopyCalibration(parsed.configuration, submittedDetail.configuration, state.fields) : parsed.configuration;
        pendingFirstSave = {
          editSeq: state.editSeq,
          payload: {
            requestId: crypto.randomUUID(),
            ...(state.firstSaveDestination.folderId !== undefined ? { folderId: state.firstSaveDestination.folderId } : {}),
            ...(state.firstSaveDestination.newFolder ? { newFolder: state.firstSaveDestination.newFolder } : {}),
            ...(typeof target !== 'string' && target.origin ? { origin: target.origin } : {}),
            name: parsed.name,
            description: parsed.description,
            configuration,
            ...(parsed.scanningQuantDecimalText ? { scanningQuantDecimalText: parsed.scanningQuantDecimalText } : {}),
            ...(parsed.wavelengthDecimalText ? { wavelengthDecimalText: parsed.wavelengthDecimalText } : {}),
            ...(parsed.timeDriveDecimalText ? { timeDriveDecimalText: parsed.timeDriveDecimalText } : {}),
            ...(parsed.thermalDecimalText ? { thermalDecimalText: parsed.thermalDecimalText } : {}),
            ...accessoryCommandText(state.fields),
          },
        };
      }
      const received = pendingFirstSave
        ? await api.create(pendingFirstSave.payload, ...(freshBlankScan ? [(detail: WavelengthScanMethodDetail) => { directPost = detail; }] as const : []))
        : await api.saveDraft(methodId, {
            expectedDraftVersion: submittedDraftVersion,
            expectedLibraryVersion: state.detail?.libraryVersion,
            name: parsed.name,
            description: parsed.description,
            configuration: parsed.configuration!,
            ...(parsed.scanningQuantDecimalText ? { scanningQuantDecimalText: parsed.scanningQuantDecimalText } : {}),
            ...(parsed.wavelengthDecimalText ? { wavelengthDecimalText: parsed.wavelengthDecimalText } : {}),
            ...(parsed.timeDriveDecimalText ? { timeDriveDecimalText: parsed.timeDriveDecimalText } : {}),
            ...(parsed.thermalDecimalText ? { thermalDecimalText: parsed.thermalDecimalText } : {}),
            ...accessoryCommandText(state.fields),
          }, ...(processingHasPeakThresholdPair(submittedDetail.configuration.processing) ? [true] as const : []));
      const saved = readEditableDetail(received);
      pendingFirstSave = undefined;
      if (!methodId) {
        if (state.firstSaveDestination.folderId !== undefined || state.firstSaveDestination.newFolder) rememberFolder(saved.folderId ?? null);
        methodId = saved.methodId;
        store.setState({ methodId });
        onPersisted?.(saved);
      }
      const current = store.getState();
      if (current.methodId !== methodId) return false;
      const hasNewerEdits = current.editSeq !== submittedEditSeq;
      const savedFields = fieldsFromDetail(saved);
      // A receipt lookup can also return r1. Only the direct first POST owns these submitted fields.
      const firstPostSettlement = freshBlankScan && directPost === received && current.detail === submittedDetail &&
        current.fields === state.fields && Boolean(saved.methodId) && saved.draftVersion === 1 &&
        !saved.origin && !saved.archivedAtUtc && saved.name === parsed.name &&
        sameSaveEcho(accessoryCommandText(state.fields), accessoryCommandText(savedFields));
      const ordinarySettlement = hasNewerEdits &&
        (firstPostSettlement || (!isUnsavedMethod(submittedDetail) && saved.methodId === submittedDetail.methodId)) &&
        saved.configuration.methodType === submittedDetail.configuration.methodType &&
        saved.configuration.instrumentModel === submittedDetail.configuration.instrumentModel && !isQuant(saved.configuration.methodType);
      // Undo may restore the submitted object even though the edit sequence changed.
      // Rebind only an unchanged object that the server echoed exactly.
      const workingFields = ordinarySettlement ? {
        ...current.fields,
        sampleTemplate: rebindSaveEcho(state.fields.sampleTemplate, current.fields.sampleTemplate, savedFields.sampleTemplate),
        accessories: rebindSaveEcho(state.fields.accessories, current.fields.accessories, savedFields.accessories),
        processing: rebindSaveEcho(state.fields.processing, current.fields.processing, savedFields.processing),
      } : current.fields;
      const hasUnsavedChanges = hasNewerEdits && (!ordinarySettlement || isMethodDirty(saved, workingFields));
      // A successful echo may retain the projection only if the exact submitted sample
      // basis and Quant units were saved and there is no later working edit.
      const samePreparedBasis = effective && !hasNewerEdits && parsed.configuration &&
        (parsed.configuration.methodType === 'ScanningQuant' || parsed.configuration.methodType === 'WavelengthQuant') &&
        saved.configuration.methodType === parsed.configuration.methodType &&
        saved.configuration.quant?.concentrationUnit === parsed.configuration.quant?.concentrationUnit &&
        JSON.stringify(saved.configuration.sampleTemplate) === JSON.stringify(parsed.configuration.sampleTemplate) &&
        JSON.stringify(saved.configuration.calibration) === JSON.stringify(parsed.configuration.calibration);
      store.setState((prev) => ({
        detail: saved,
        firstSaveRecovery: null,
        calibrationSnapshot: samePreparedBasis && calibrationSnapshot
          ? { ...calibrationSnapshot, methodId: saved.methodId, draftVersion: saved.draftVersion } : null,
        fields: hasNewerEdits ? workingFields : {
          ...savedFields,
          ...(savedFields.scanningQuant && prev.fields.scanningQuant
            ? { scanningQuant: quantAfterSave(savedFields.scanningQuant, prev.fields.scanningQuant) } : {}),
          ...(savedFields.calibration && prev.fields.calibration
            ? { calibration: preserveInactiveCalibration(savedFields.calibration, prev.fields.calibration,
              effective ? state.fields.sampleTemplate : savedFields.sampleTemplate, effective) } : {}),
          // A hidden, unfinished interval is a local edit, never a persisted timing value.
          ...(!parseCycleDraft(prev.fields).timed && parseNumberDraft(prev.fields.cycleIntervalInput, { min: 1 }).status !== 'valid'
            ? { cycleIntervalInput: prev.fields.cycleIntervalInput } : {}),
        },
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
        currentValidation: hasNewerEdits || prev.currentValidation?.isValid ? prev.currentValidation : null,
        fieldErrors: hasNewerEdits ? prev.fieldErrors : {},
        actionNotice: hasUnsavedChanges
          ? i18n.t(ordinarySettlement ? 'methods:store.savedWithDiff' : 'methods:store.savedWithLaterEdits', { version: saved.draftVersion })
          : i18n.t('methods:store.saved', { version: saved.draftVersion }),
      }));
      notifyMeta();
      onSaved?.();
      return true;
    } catch (error) {
      if (pendingFirstSave && (error instanceof MethodCommandError || error instanceof ApiError)) {
        const codes = [error.code, ...(error instanceof MethodCommandError ? error.issues.map(issue => issue.code) : [])];
        const recovery = codes.some(code => ['MethodCloneSourceChanged', 'MethodOriginNotFound', 'MethodCloneSourceArchived', 'MethodPreparedCloneSnapshotMismatch',
          'MethodManualDormantCopySourceUnavailable', 'MethodManualDormantCopySnapshotMismatch'].includes(code))
          ? 'clone-source'
          : codes.some(code => ['MethodDestinationFolderConflict', 'DestinationFolderNotFound', 'InvalidFolderName', 'AmbiguousMethodDestination'].includes(code))
            ? 'destination' : null;
        // Definitive rejections did not create either row. Uncertain transport still replays the same receipt.
        if (error.status === 400 || recovery || isDirectCommandIdentityError(error)) pendingFirstSave = undefined;
        if (recovery) {
          store.setState({ firstSaveRecovery: {
            kind: recovery,
            message: i18n.t(recovery === 'clone-source' ? 'methods:store.cloneSourceRecovery' : 'methods:store.destinationRecovery', { message: error.message }),
          } });
          return false;
        }
      }
      if (store.getState().methodId !== methodId) return false;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      if (error instanceof MethodCommandError && error.status === 409 && error.currentDraft) {
        const precisionIssue = accessoryPrecisionIssue(error.currentDraft);
        if (precisionIssue) {
          store.setState({ actionError: i18n.t('methods:store.editsPreserved', { message: precisionIssue }) });
          notifyMeta();
          return false;
        }
        if (submittedDetail.configuration.methodType === 'ThermalDenaturation' &&
            error.currentDraft.configuration.methodType === 'ThermalDenaturation' &&
            !consistentThermalProjection(error.currentDraft.configuration, error.currentDraft.thermalDecimalText)) {
          store.setState({ actionError: i18n.t('methods:store.conflictThermalPrecision') });
          notifyMeta();
          return false;
        }
        const serverDraft = tryReadConflictServerDraft(error.currentDraft);
        if (!serverDraft) return false;
        store.setState({
          actionError: error.message,
          conflict: {
            operation: 'save',
            methodId,
            submittedDraftVersion,
            localBase: submittedDetail,
            serverDraft,
          },
          conflictDialogOpen: true,
          conflictActionError: '',
        });
      } else if (error instanceof MethodCommandError) {
        store.setState((prev) => ({
          actionError: hasNewerEdits ? i18n.t('methods:store.saveFailedWithLaterEdits') : error.message,
          currentValidation: !hasNewerEdits && error.issues.length > 0 ? diagnostics(error.issues) : prev.currentValidation,
          fieldErrors: hasNewerEdits ? prev.fieldErrors : toFieldErrorMap(error.issues),
        }));
      } else {
        store.setState({
          actionError: error instanceof ApiError ? error.message : i18n.t(pendingFirstSave
            ? 'methods:store.firstSaveUncertain'
            : 'methods:store.saveFailed'),
        });
      }
      notifyMeta();
      return false;
    } finally {
      store.setState({ busy: null });
    }
  }

  async function requestScanPreview(signal: AbortSignal) {
    const state = store.getState();
    const methodType = state.detail?.configuration.methodType;
    if (signal.aborted || state.equationText || state.loadState !== 'ready' ||
        (methodType !== 'Scan' && methodType !== 'ScanningQuant') || !api.previewScan) return;
    const parsed = parseDraftInputs(state.fields, state.detail!.configuration, true);
    if (!parsed.configuration) {
      if (store.getState().editSeq === state.editSeq) store.setState({ scanPreview: null });
      return; // Incomplete optical text must not reach the chart.
    }
    try {
      const result = await api.previewScan({
        name: i18n.t('methods:store.scanPreviewName'), description: null,
        ...accessoryCommandText(state.fields),
        ...(parsed.scanningQuantDecimalText ? { scanningQuantDecimalText: parsed.scanningQuantDecimalText } : {}),
        configuration: { ...parsed.configuration, sampleTemplate: undefined, processing: undefined },
      }, signal);
      if (signal.aborted || store.getState().editSeq !== state.editSeq) return;
      const preview = result.scanPreview;
      store.setState({ scanPreview: preview
        ? { ...preview, ...(parseCycleDraft(state.fields).issues.length ? { totalSeconds: null, totalIsLowerBound: false } : {}) }
        : null });
    } catch {
      if (!signal.aborted && store.getState().editSeq === state.editSeq) store.setState({ scanPreview: null });
    }
  }

  async function requestCalibrationPreview(signal: AbortSignal) {
    const state = store.getState();
    const configuration = state.detail?.configuration;
    if (signal.aborted || state.equationText || isStagedPreparedClone(state.detail) || state.loadState !== 'ready' || !api.previewCalibration ||
        (configuration?.methodType !== 'ScanningQuant' && configuration?.methodType !== 'WavelengthQuant')) return null;
    if (requiresDilutionPreparation(state.fields.sampleTemplate) && !supportsDilutionPreparation(state.capabilities)) return null;
    const setProjection = (result: CalibrationProjection | null) => {
      const current = store.getState();
      if (signal.aborted || current.loadState !== 'ready' || current.methodId !== state.methodId ||
          current.editSeq !== state.editSeq || current.detail?.draftVersion !== state.detail?.draftVersion) return null;
      const inactive = state.fields.calibration && result?.effectiveSampleConcentrations
        ? new Set(preparedInactiveResponsePaths(state.fields.calibration, state.fields.sampleTemplate, result.effectiveSampleConcentrations)) : null;
      const validation = current.currentValidation;
      const remaining = inactive?.size && validation ? validation.issues.filter(issue => !inactive.has(issue.field)) : null;
      const localSaveIssue = validation === blockedLocalSave ? blockedLocalSave?.issues[0] : undefined;
      const retireSaveAlert = localSaveIssue && current.actionError === localSaveIssue.message && inactive?.has(localSaveIssue.field);
      store.setState({
        ...(retireSaveAlert ? { actionError: '' } : {}),
        calibrationSnapshot: { methodId: state.methodId, editSeq: state.editSeq, draftVersion: state.detail!.draftVersion, result },
        ...(inactive?.size ? {
          fieldErrors: Object.fromEntries(Object.entries(current.fieldErrors).filter(([field]) => !inactive.has(field))),
          // This candidate is not explicit Validate (nor even the whole configuration).
          // Retire disproved local errors without claiming a validation pass.
          currentValidation: validation && remaining && remaining.length !== validation.issues.length
            ? remaining.some(issue => issue.severity !== 'warning' && issue.severity !== 'info') ? { ...validation, issues: remaining } : null
            : validation,
        } : {}),
      });
      if (inactive?.size) notifyMeta();
      return result;
    };
    const parsed = parseDraftInputs(state.fields, configuration, true);
    if (parsed.configuration?.methodType !== 'ScanningQuant' && parsed.configuration?.methodType !== 'WavelengthQuant') return setProjection(null);
    try {
      const result = await api.previewCalibration({
        name: i18n.t('methods:store.calibrationPreviewName'), description: null, scanningQuantDecimalText: parsed.scanningQuantDecimalText,
        wavelengthDecimalText: parsed.wavelengthDecimalText,
        configuration: { ...parsed.configuration, calibration: parsed.configuration.calibration ?? defaultCalibration,
          accessories: undefined, processing: undefined },
      }, signal);
      return setProjection({
        calibrationPreview: result.calibrationPreview, effectiveSampleConcentrations: result.effectiveSampleConcentrations,
      });
    } catch {
      return setProjection(null);
    }
  }

  async function validate(): Promise<MethodValidationResult | null> {
    if (isStagedPreparedClone(store.getState().detail) || !guardStagedEditors()) return null;
    commitPendingEdit();
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || state.busy !== null) return null;
    const calibrationSnapshot = currentCalibrationSnapshot(state);
    const effective = calibrationSnapshot?.result?.effectiveSampleConcentrations ?? undefined;
    const parsed = parseDraftInputs(state.fields, state.detail.configuration, false, effective);
    if (!parsed.configuration) {
      const result = diagnostics(parsed.issues);
      store.setState({
        currentValidation: result,
        fieldErrors: toFieldErrorMap(parsed.issues),
        actionError: '',
        actionNotice: '',
      });
      return result;
    }

    const submittedEditSeq = state.editSeq;
    store.setState({ busy: 'validate', actionError: '', actionNotice: '' });
    try {
      const result = await api.validate(methodId, {
        name: parsed.name,
        description: parsed.description,
        configuration: parsed.configuration,
        ...(parsed.scanningQuantDecimalText ? { scanningQuantDecimalText: parsed.scanningQuantDecimalText } : {}),
        ...(parsed.wavelengthDecimalText ? { wavelengthDecimalText: parsed.wavelengthDecimalText } : {}),
        ...(parsed.timeDriveDecimalText ? { timeDriveDecimalText: parsed.timeDriveDecimalText } : {}),
        ...(parsed.thermalDecimalText ? { thermalDecimalText: parsed.thermalDecimalText } : {}),
        ...accessoryCommandText(state.fields),
      });
      if (store.getState().editSeq === submittedEditSeq) {
        store.setState({
          currentValidation: result,
          fieldErrors: toFieldErrorMap(result.issues),
        });
      }
      return store.getState().editSeq === submittedEditSeq ? result : null;
    } catch (error) {
      if (store.getState().editSeq === submittedEditSeq) {
        store.setState({
          actionError: error instanceof ApiError ? error.message : i18n.t('methods:store.validateFailed'),
        });
      }
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  async function publish(): Promise<WavelengthScanMethodRevision | null> {
    if (!guardStagedEditors()) return null;
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || state.busy !== null) return null;
    if (state.detail.archivedAtUtc) {
      store.setState({ actionError: i18n.t('methods:store.publishArchived') });
      return null;
    }
    if (isMethodDirty(state.detail, state.fields, currentCalibrationSnapshot(state)?.result?.effectiveSampleConcentrations ?? undefined)) {
      store.setState({ actionError: i18n.t('methods:store.publishDirty') });
      return null;
    }

    const submittedDetail = state.detail;
    const submittedDraftVersion = submittedDetail.draftVersion;
    const submittedEditSeq = state.editSeq;

    store.setState({
      busy: 'publish',
      actionError: '',
      actionNotice: '',
      fieldErrors: {},
      conflictActionError: '',
    });
    try {
      if (pendingPublication?.methodId !== methodId || pendingPublication.draftVersion !== submittedDraftVersion)
        pendingPublication = { methodId, draftVersion: submittedDraftVersion, requestId: crypto.randomUUID() };
      const revision = await api.publish(methodId, submittedDraftVersion, pendingPublication.requestId, submittedDetail.libraryVersion);
      const refreshed = readEditableDetail(await api.getMethod(methodId));
      pendingPublication = undefined;
      if (store.getState().methodId !== methodId) return revision;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      const draftAdvanced = refreshed.draftVersion !== submittedDraftVersion;
      const adoptedRemoteDraft = draftAdvanced && !hasNewerEdits;
      store.setState((prev) => ({
        // Edits based on the earlier draft must keep its expected version for the next save.
        detail: hasNewerEdits && draftAdvanced ? {
          ...submittedDetail,
          latestPublishedRevision: refreshed.latestPublishedRevision,
          revisions: refreshed.revisions,
          hasUnpublishedChanges: true,
        } : refreshed,
        fields: hasNewerEdits ? prev.fields : fieldsFromDetail(refreshed),
        ...(adoptedRemoteDraft ? { editSeq: prev.editSeq + 1, scanPreview: null } : {}),
        currentValidation: hasNewerEdits
          ? prev.currentValidation
          : draftAdvanced ? null : {
              isValid: true,
              expectedPointCount: revision.expectedPointCount,
              effectiveLampSwitchWavelengthNm: revision.effectiveLampSwitchWavelengthNm,
              issues: [],
            },
        fieldErrors: hasNewerEdits ? prev.fieldErrors : {},
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
        actionNotice: i18n.t(hasNewerEdits ? 'methods:store.publishedWithLaterEdits' : 'methods:store.published', { revision: revision.revisionNumber }),
      }));
      notifyMeta();
      return revision;
    } catch (error) {
      if ((error instanceof MethodCommandError || error instanceof ApiError) &&
        ([400, 404, 409].includes(error.status) || isDirectCommandIdentityError(error)))
        pendingPublication = undefined;
      if (store.getState().methodId !== methodId) return null;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      if (error instanceof MethodCommandError && error.status === 409 && error.currentDraft) {
        const precisionIssue = accessoryPrecisionIssue(error.currentDraft);
        if (precisionIssue) {
          store.setState({ actionError: i18n.t('methods:store.editsPreserved', { message: precisionIssue }) });
          notifyMeta();
          return null;
        }
        const serverDraft = tryReadConflictServerDraft(error.currentDraft);
        if (!serverDraft) return null;
        store.setState({
          actionError: error.message,
          conflict: {
            operation: 'publish',
            methodId,
            submittedDraftVersion,
            localBase: submittedDetail,
            serverDraft,
          },
          conflictDialogOpen: true,
          conflictActionError: '',
        });
      } else if (error instanceof MethodCommandError) {
        store.setState((prev) => ({
          actionError: error.message,
          fieldErrors: hasNewerEdits ? prev.fieldErrors : toFieldErrorMap(error.issues),
          currentValidation: !hasNewerEdits && error.issues.length > 0
            ? {
                isValid: false,
                expectedPointCount: null,
                effectiveLampSwitchWavelengthNm: null,
                issues: error.issues,
              }
            : prev.currentValidation,
        }));
      } else {
        store.setState({
          actionError: error instanceof ApiError ? error.message : i18n.t('methods:store.publishUncertain'),
        });
      }
      notifyMeta();
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  function dismissConflictDialog() {
    store.setState({ conflictDialogOpen: false, conflictActionError: '' });
  }

  function reopenConflictDialog() {
    const { equationText, conflict, busy } = store.getState();
    if (busy === 'reload' || (equationText && !guardStagedEditors())) return;
    if (conflict) {
      store.setState({ conflictDialogOpen: true, conflictActionError: '' });
    }
  }

  async function reloadFromServer(reviewedVersion: number): Promise<boolean> {
    const state = store.getState();
    if (state.equationText && !guardStagedEditors()) return false;
    const { conflict } = state;
    if (state.loadState !== 'ready' || state.busy !== null || !state.conflictDialogOpen ||
        !conflict || conflict.methodId !== methodId || conflict.serverDraft.draftVersion !== reviewedVersion) return false;

    function ownsReload() {
      const current = store.getState();
      return current.busy === 'reload' && current.loadState === 'ready' && current.methodId === methodId &&
        current.conflictDialogOpen && current.conflict === conflict && current.detail === state.detail;
    }

    store.setState({ busy: 'reload', conflictActionError: '' });
    try {
      const response = await api.getMethod(methodId);
      if (!ownsReload()) return false;
      const latest = readEditableDetail(response);
      const reviewed = conflict.serverDraft;
      if (latest.methodId !== methodId || latest.methodId !== reviewed.methodId || latest.archivedAtUtc ||
          latest.configuration.methodType !== reviewed.configuration.methodType ||
          latest.configuration.instrumentModel !== reviewed.configuration.instrumentModel ||
          !Number.isSafeInteger(latest.draftVersion)) {
        store.setState({ conflictActionError: i18n.t('methods:store.reloadUnconfirmed') });
        return false;
      }
      if (latest.draftVersion < reviewedVersion) {
        store.setState({ conflictActionError: i18n.t('methods:store.reloadOlder', { version: reviewedVersion }) });
        return false;
      }
      if (latest.draftVersion > reviewedVersion) {
        // A newer draft is only evidence to review, not consent to discard the working copy.
        store.setState({
          conflict: { ...conflict, serverDraft: latest },
          conflictActionError: i18n.t('methods:store.reloadNewer', { version: latest.draftVersion }),
        });
        return false;
      }
      if (store.getState().editSeq !== state.editSeq) {
        store.setState({ conflictActionError: i18n.t('methods:store.reloadWorkingChanged') });
        return false;
      }
      store.setState((prev) => ({
        detail: latest,
        fields: fieldsFromDetail(latest),
        editSeq: prev.editSeq + 1,
        undoStack: [],
        redoStack: [],
        currentValidation: null,
        scanPreview: null,
        fieldErrors: {},
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
        actionError: '',
        actionNotice: i18n.t('methods:store.reloaded', { version: latest.draftVersion }),
      }));
      notifyMeta();
      return true;
    } catch (error) {
      if (ownsReload()) {
        const message = error instanceof ApiError || error instanceof UnsupportedMethodEditorError
          ? error.message : i18n.t('methods:store.reloadFailed');
        store.setState({ conflictActionError: i18n.t('methods:store.editsPreserved', { message }) });
      }
      return false;
    } finally {
      if (store.getState().busy === 'reload') store.setState({ busy: null });
    }
  }

  async function saveMethodCopy(input: SaveMethodCopyInput): Promise<WavelengthScanMethodDetail | null> {
    if (!guardStagedEditors()) return null;
    commitPendingEdit();
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || isUnsavedMethod(state.detail) || state.busy !== null) return null;
    if (state.detail.archivedAtUtc) {
      store.setState({ actionError: i18n.t('methods:store.saveCopyArchived') });
      return null;
    }
    const retryingPreparedCopy = hasSamplePreparation(pendingOrdinaryCopy?.payload.configuration.sampleTemplate);
    if (!pendingOrdinaryCopy) {
      const prepared = preparedSampleSaveAs(state);
      if (prepared && 'reason' in prepared) {
        store.setState({ actionError: prepared.reason });
        return null;
      }
      const base = state.detail.configuration;
      const parsed = prepared ? { ...prepared, name: input.name.trim(), description: input.description.trim() || null, issues: [] }
        : parseDraftInputs({ ...state.fields, name: input.name, description: input.description }, base);
      if (!parsed.name || !parsed.configuration) {
        store.setState({ actionError: parsed.issues[0]?.message ?? i18n.t(!parsed.name ? 'methods:store.nameRequired' : 'methods:store.fixDraftBeforeCopy'),
          currentValidation: diagnostics(parsed.issues), fieldErrors: toFieldErrorMap(parsed.issues) });
        return null;
      }

      let configuration = prepared ? parsed.configuration
        : preserveManualCopyCalibration(parsed.configuration, base, state.fields);
      if (input.omitCalibrationResponses) {
        if (prepared || hasSamplePreparation(base.sampleTemplate) || hasSamplePreparation(configuration.sampleTemplate) ||
          (configuration.methodType !== 'ScanningQuant' && configuration.methodType !== 'WavelengthQuant') || !configuration.calibration) {
          store.setState({ actionError: i18n.t('methods:store.omitResponsesUnsupported') });
          return null;
        }
        configuration = { ...configuration, calibration: { ...configuration.calibration,
          standards: configuration.calibration.standards.map(standard => ({ ...standard, response: null })) } };
      }
      if (input.omitScanBaselines) {
        if (configuration.methodType !== 'Scan') {
          store.setState({ actionError: i18n.t('methods:store.omitBaselinesUnsupported') });
          return null;
        }
        configuration = { ...configuration, use100Baseline: false, use0Baseline: false };
      }
      const crossModel = Boolean(input.targetModel && input.targetModel !== configuration.instrumentModel);
      if (crossModel && input.targetModel) {
        configuration = adaptConfigurationForModel(configuration, input.targetModel).configuration;
      }
      // After uncertain transport, only repeat the original request; never use later edits.
      const copy: CreateMethodPayload = {
        requestId: crypto.randomUUID(), name: parsed.name, description: parsed.description,
        configuration, folderId: input.folderId, newFolder: input.newFolder,
        ...(parsed.scanningQuantDecimalText ? { scanningQuantDecimalText: parsed.scanningQuantDecimalText } : {}),
        ...(parsed.wavelengthDecimalText ? { wavelengthDecimalText: parsed.wavelengthDecimalText } : {}),
        ...(prepared?.preparedSampleDisplayEditsVersion ? { preparedSampleDisplayEditsVersion: prepared.preparedSampleDisplayEditsVersion } : {}),
        ...(prepared?.preparedWaveDormantBaselineEditsVersion ? { preparedWaveDormantBaselineEditsVersion: prepared.preparedWaveDormantBaselineEditsVersion } : {}),
        ...(prepared?.preparedWaveDormantAnalyticalEditsVersion ? { preparedWaveDormantAnalyticalEditsVersion: prepared.preparedWaveDormantAnalyticalEditsVersion } : {}),
        ...(prepared?.preparedSampleTextEditsVersion ? { preparedSampleTextEditsVersion: prepared.preparedSampleTextEditsVersion } : {}),
        ...(prepared?.preparedCalibrationEdits ? { preparedCalibrationEdits: prepared.preparedCalibrationEdits } : {}),
        ...(prepared?.preparedCalibrationAppends ? { preparedCalibrationAppends: prepared.preparedCalibrationAppends } : {}),
        ...(prepared?.preparedQuantEdits ? { preparedQuantEdits: prepared.preparedQuantEdits } : {}),
        ...(prepared?.preparedCalibrationModelEdits ? { preparedCalibrationModelEdits: prepared.preparedCalibrationModelEdits } : {}),
        ...(prepared?.preparedWorkingCopySettingsEdits ? { preparedWorkingCopySettingsEdits: prepared.preparedWorkingCopySettingsEdits } : {}),
        ...('timeDriveDecimalText' in parsed && parsed.timeDriveDecimalText ? { timeDriveDecimalText: parsed.timeDriveDecimalText } : {}),
        ...('thermalDecimalText' in parsed && parsed.thermalDecimalText ? { thermalDecimalText: parsed.thermalDecimalText } : {}),
        ...(crossModel ? {} : accessoryCommandText(state.fields)),
        origin: { operation: 'SaveAs', sourceMethodId: state.detail.methodId, sourceDraftVersion: state.detail.draftVersion },
      };
      pendingOrdinaryCopy = {
        payload: prepared || isCleanManualConcentration(configuration.sampleTemplate) ? structuredClone(copy) : copy,
        preparedCopyVersion: prepared?.preparedCopyVersion,
      };
    }
    const { payload: submitted, preparedCopyVersion } = pendingOrdinaryCopy;
    store.setState({ busy: 'saveAsNew', actionError: '', actionNotice: '' });
    try {
      const created = await (preparedCopyVersion ? api.create(submitted, undefined, preparedCopyVersion) : api.create(submitted));
      pendingOrdinaryCopy = undefined;
      rememberFolder(created.folderId ?? null);
      store.setState({ actionNotice: i18n.t('methods:store.savedCopy', { name: created.name }) });
      onSaved?.();
      return created;
    } catch (error) {
      if ((error instanceof MethodCommandError || error instanceof ApiError) &&
        (error.status === 400 || (error.status === 409 && error.code !== 'MethodCreateRequestConflict') ||
          isDirectCommandIdentityError(error)))
        pendingOrdinaryCopy = undefined;
      store.setState({
        actionError: pendingOrdinaryCopy
          ? hasSamplePreparation(pendingOrdinaryCopy.payload.configuration.sampleTemplate) ? preparedSampleSaveAsRetryNotice
            : i18n.t('methods:store.saveCopyUncertain')
          : hasSamplePreparation(submitted.configuration.sampleTemplate) && (retryingPreparedCopy || store.getState().editSeq !== state.editSeq)
            ? i18n.t('methods:store.saveCopyPreparedFailed')
            : error instanceof MethodCommandError || error instanceof ApiError ? error.message : i18n.t('methods:store.saveCopyFailed'),
      });
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  async function saveAsNewDraft(customName?: string): Promise<WavelengthScanMethodDetail | null> {
    if (store.getState().equationText && !guardStagedEditors()) return null;
    commitPendingEdit();
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || isUnsavedMethod(state.detail) || state.busy !== null) return null;
    if (state.detail.archivedAtUtc) {
      store.setState({
        actionError: i18n.t('methods:store.saveNewDraftArchived'),
        conflictActionError: i18n.t('methods:store.saveNewDraftArchived'),
      });
      return null;
    }
    const localBase = state.conflict?.localBase ?? state.detail;
    if (!pendingSaveAs && (hasSamplePreparation(state.fields.sampleTemplate) || hasSamplePreparation(localBase.configuration.sampleTemplate) ||
        hasSamplePreparation(state.conflict?.serverDraft.configuration.sampleTemplate))) {
      store.setState({ conflictActionError: samplePreparationCopyUnavailable });
      return null;
    }
    const parsed = parseDraftInputs(state.fields, localBase.configuration);
    if (!parsed.configuration && !pendingSaveAs) {
      store.setState({
        currentValidation: diagnostics(parsed.issues),
        fieldErrors: toFieldErrorMap(parsed.issues),
        conflictActionError: parsed.issues[0]?.message ?? i18n.t('methods:store.fixDraftBeforeNewDraft'),
      });
      return null;
    }

    const newName = customName?.trim() ? customName.trim().slice(0, 200) : buildCopyDraftName(parsed.name);
    store.setState({ busy: 'saveAsNew', conflictActionError: '', actionError: '' });
    try {
      if (!pendingSaveAs) {
        pendingSaveAs = {
          payload: {
            name: newName,
            description: parsed.description,
            configuration: parsed.configuration!,
            ...(parsed.scanningQuantDecimalText ? { scanningQuantDecimalText: parsed.scanningQuantDecimalText } : {}),
            ...(parsed.wavelengthDecimalText ? { wavelengthDecimalText: parsed.wavelengthDecimalText } : {}),
            ...(parsed.timeDriveDecimalText ? { timeDriveDecimalText: parsed.timeDriveDecimalText } : {}),
            ...(parsed.thermalDecimalText ? { thermalDecimalText: parsed.thermalDecimalText } : {}),
            ...accessoryCommandText(state.fields),
            requestId: crypto.randomUUID(),
            origin: { operation: 'SaveAs', sourceMethodId: localBase.methodId, sourceDraftVersion: localBase.draftVersion },
          },
          editSeq: state.editSeq,
          base: state.conflict?.serverDraft ?? state.detail,
        };
      }
      const { payload, editSeq: submittedEditSeq, base: serverSnapshot } = pendingSaveAs;
      const created = await api.create(payload);
      pendingSaveAs = undefined;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      store.setState((prev) => ({
        detail: serverSnapshot,
        fields: hasNewerEdits ? prev.fields : fieldsFromDetail(serverSnapshot),
        editSeq: prev.editSeq + 1,
        undoStack: hasNewerEdits ? prev.undoStack : [],
        redoStack: hasNewerEdits ? prev.redoStack : [],
        currentValidation: null,
        scanPreview: null,
        fieldErrors: {},
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
        actionError: '',
        actionNotice: i18n.t('methods:store.savedNewDraft', { name: created.name, code: created.methodCode }),
      }));
      notifyMeta();
      return created;
    } catch (error) {
      if ((error instanceof MethodCommandError || error instanceof ApiError) &&
        (error.status === 400 || (error.status === 409 && error.code !== 'MethodCreateRequestConflict') ||
          isDirectCommandIdentityError(error)))
        pendingSaveAs = undefined;
      store.setState({
        conflictActionError: error instanceof MethodCommandError || error instanceof ApiError
          ? error.message
          : i18n.t(pendingSaveAs ? 'methods:store.saveNewDraftUncertain' : 'methods:store.saveNewDraftFailed'),
      });
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  const session: DocumentSession = {
    commitPendingEdit,
    requestSaveAs: () => {
      if (store.getState().equationText) guardStagedEditors();
      else saveAsAction?.();
    },
    undo,
    redo,
    closeState: () => {
      const state = store.getState();
      if (state.busy !== null || state.loadState === 'loading') return 'saving';
      if (state.equationText || state.formatTable?.dirty) return 'resolve-edit';
      return state.loadState === 'ready' && isMethodDirty(state.detail, state.fields, currentCalibrationSnapshot(state)?.result?.effectiveSampleConcentrations ?? undefined) ? 'dirty' : 'clean';
    },
    save: () => {
      if (!guardStagedEditors()) return Promise.resolve(false);
      const state = store.getState();
      if (state.loadState !== 'ready' || !state.detail) return Promise.resolve(false);
      if (!isMethodDirty(state.detail, state.fields, currentCalibrationSnapshot(state)?.result?.effectiveSampleConcentrations ?? undefined)) return Promise.resolve(true);
      return saveDraft();
    },
    release: () => {
      inlineEdit = undefined;
      saveAsAction = undefined;
      equationEditorVisible = false;
      onReleased?.();
    },
  };

  async function transitionLifecycle(
    action: MethodLifecycleAction,
    actorName: string,
    reason: string,
    requestId?: string,
  ): Promise<MethodLifecycleTransitionResponse | null> {
    if (!guardStagedEditors()) return null;
    if (!api.transitionLifecycle) {
      store.setState({ actionError: i18n.t('methods:lifecycle.unavailable') });
      return null;
    }
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || state.busy !== null) return null;
    if (state.detail.archivedAtUtc) {
      store.setState({ actionError: i18n.t('methods:lifecycle.archived') });
      return null;
    }
    if (isUnsavedMethod(state.detail)) {
      store.setState({ actionError: i18n.t('methods:workbench.es.saveBeforeLock') });
      return null;
    }
    if (action === 'lock' && isMethodDirty(
      state.detail,
      state.fields,
      currentCalibrationSnapshot(state)?.result?.effectiveSampleConcentrations ?? undefined,
    )) {
      store.setState({ actionError: i18n.t('methods:workbench.es.saveBeforeLock') });
      return null;
    }

    const submittedEditSeq = state.editSeq;
    const expectedMethodVersion = state.detail.methodVersion ?? 1;
    const expectedDraftVersion = state.detail.draftVersion;
    store.setState({ busy: 'lifecycle', actionError: '', actionNotice: '', conflictActionError: '' });
    try {
      const response = await api.transitionLifecycle(methodId, {
        action,
        expectedMethodVersion,
        expectedDraftVersion,
        reason: reason.trim(),
        actorName: actorName.trim() || null,
        requestId: requestId ?? crypto.randomUUID(),
      });
      const updated = readEditableDetail(response.method);
      if (store.getState().methodId !== methodId) return response;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      const statusLabel = i18n.t(`common:methodStatus.${updated.lifecycleStatus ?? 'draft'}`, {
        defaultValue: updated.lifecycleStatus ?? 'draft',
      });
      store.setState((prev) => ({
        detail: updated,
        fields: hasNewerEdits ? prev.fields : fieldsFromDetail(updated),
        ...(hasNewerEdits ? {} : { editSeq: prev.editSeq + 1, undoStack: [], redoStack: [], scanPreview: null }),
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
        actionError: '',
        actionNotice: i18n.t('methods:lifecycle.success', {
          name: updated.name,
          status: statusLabel,
          version: updated.methodVersion ?? 1,
        }),
      }));
      notifyMeta();
      onSaved?.();
      return response;
    } catch (error) {
      if (store.getState().methodId !== methodId) return null;
      const message = error instanceof MethodCommandError || error instanceof ApiError
        ? error.message
        : i18n.t('methods:lifecycle.failed');
      store.setState({ actionError: message });
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  return {
    store,
    session,
    load,
    setField,
    setFirstSaveDestination,
    applyFields,
    registerPendingEdit,
    registerSaveAsAction,
    beginEquationText,
    setEquationTextVisible,
    invalidateEquationText,
    stageEquationText,
    finishEquationText,
    openFormatTable,
    setFormatTableDirty,
    finishFormatTable,
    saveDraft: () => {
      commitPendingEdit();
      return saveDraft();
    },
    validate,
    requestScanPreview,
    requestCalibrationPreview,
    publish,
    transitionLifecycle,
    dismissConflictDialog,
    reopenConflictDialog,
    reloadFromServer,
    saveAsNewDraft,
    saveMethodCopy,
    hasPendingPreparedSampleCopy: () => hasSamplePreparation(pendingOrdinaryCopy?.payload.configuration.sampleTemplate),
    hasPendingOrdinaryCopyOptions: () => {
      const configuration = pendingOrdinaryCopy?.payload.configuration;
      return !!configuration && (configuration.methodType === 'Scan' || isQuant(configuration.methodType)) &&
        !hasSamplePreparation(configuration.sampleTemplate);
    },
  };
}

export type MethodEditorController = ReturnType<typeof createMethodEditorController>;
