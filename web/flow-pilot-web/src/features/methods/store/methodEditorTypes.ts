import { i18n } from '../../../shared/i18n';
import type { TimeDriveConfiguration, TimeDriveDecimalText, TimeDriveFields } from '../domain/timeDriveDraft';
import type { WavelengthQuantConfiguration, WavelengthQuantFields } from '../domain/wavelengthQuantDraft';
import type { CalibrationFields } from '../domain/calibrationDraft';
import type { ScanningQuantConfiguration, ScanningQuantDecimalText, ScanningQuantFields } from '../domain/scanningQuantDraft';
import type { ThermalConfiguration, ThermalDecimalText, ThermalDraftRow } from '../domain/thermalRamp';
import type { ScanCycleDraftFields } from '../domain/scanCycleDraft';
import type { ChainKey, ProcessingConfiguration, ProcessingStep } from '../processing/processingChains';
import type { EquationCondition, EquationResultColumn } from '../processing/equationFormatting';
import type { EquationOperand, EquationOperandIssue } from '../processing/equationOperandCompletion';
import type { WavelengthDecimalText, WavelengthDraftRow, WavelengthProgramConfiguration } from '../domain/wavelengthProgram';
import type { PeltierDecimalText, TemperatureDraftInputs } from '../domain/methodTemperature';
import type { AutoSamplerDecimalText, SamplerDraftInputs } from '../domain/methodAutoSampler';
import type { SipperDecimalText, SipperDrafts } from '../domain/methodFluidics';
import type { MethodAccessories } from '../domain/methodAccessories';
import type { SampleTemplate } from '../domain/methodSampleTemplate';
import type {
  CreateMethodPayload,
  Lambda35PeakCapabilities,
  MethodBaselineCorrectionSettings,
  MethodLifecycleTransitionRequest,
  MethodLifecycleTransitionResponse,
  MethodOutputOptionsSettings,
  MethodScanPreview,
  MethodSopSettings,
  MethodValidationResult,
  MpWavelengthScanParameters,
  ReferenceScanProfile,
  SaveMethodDraftPayload,
  ScanConfiguration,
  ValidateMethodPayload,
  WavelengthScanMethodDetail,
  WavelengthScanMethodRevision,
} from '../api/methodContractTypes';

export const nativeScanModel = 'Lambda 35 Peak';
export const newMethodModels = [nativeScanModel, 'Lambda 365+', 'Lambda 365'] as const;
export const isNewMethodModel = (model: string) => newMethodModels.some(candidate => candidate === model);
export const scanModels = newMethodModels;
export const isEnergyMode = (mode: string) => mode === 'E1' || mode === 'E2';

export const historyLimit = 30;
export const preparedSampleSaveAsRetryNotice = i18n.t('methods:store.preparedSaveAsRetryNotice');

export type ScanMethodDetail = WavelengthScanMethodDetail & { configuration: ScanConfiguration };
export type EditableMethodConfiguration = ScanConfiguration | WavelengthProgramConfiguration | TimeDriveConfiguration | ScanningQuantConfiguration | ThermalConfiguration | WavelengthQuantConfiguration;
export type EditableMethodDetail = WavelengthScanMethodDetail & { configuration: EditableMethodConfiguration };

export function scanConfiguration(acquisition: MpWavelengthScanParameters): ScanConfiguration {
  return { methodType: 'Scan', schemaVersion: 1, instrumentModel: nativeScanModel, acquisition };
}

export class UnsupportedMethodEditorError extends Error {
  constructor(message = i18n.t('methods:store.editorUnavailable')) { super(message); }
}

export interface MethodEditorErrorInfo {
  readonly kind: 'command' | 'api';
  readonly status: number;
  readonly code: string;
  readonly message: string;
  readonly issues: MethodValidationResult['issues'];
  readonly currentDraftVersion?: number;
  readonly currentDraft?: WavelengthScanMethodDetail;
}

export const isDirectCommandIdentityError = (error: MethodEditorErrorInfo) =>
  error.status === 401 && error.code === 'MethodCommandRequiresVerifiedIdentity';

/**
 * Port boundary consumed by the method editor session store.
 * Keeps HTTP clients, ApiError, MethodCommandError, and TanStack Query out of store/*.
 */
export interface MethodEditorPort {
  getMethod(methodId: string): Promise<WavelengthScanMethodDetail>;
  getCapabilities(): Promise<Lambda35PeakCapabilities>;
  getReferenceScanProfile(instrumentModel: string): Promise<ReferenceScanProfile>;
  create(
    payload: CreateMethodPayload,
    onDirectPost?: (detail: WavelengthScanMethodDetail) => void,
    preparedCopyVersion?: 4 | 5 | 6,
  ): Promise<WavelengthScanMethodDetail>;
  saveDraft(
    methodId: string,
    payload: SaveMethodDraftPayload,
    existingPair?: boolean,
  ): Promise<WavelengthScanMethodDetail>;
  validate(methodId: string, payload: ValidateMethodPayload): Promise<MethodValidationResult>;
  previewScan(payload: ValidateMethodPayload, signal: AbortSignal): Promise<MethodValidationResult>;
  previewCalibration(payload: ValidateMethodPayload, signal: AbortSignal): Promise<MethodValidationResult>;
  publish(
    methodId: string,
    expectedDraftVersion: number,
    requestId: string,
    expectedLibraryVersion?: number | null,
  ): Promise<WavelengthScanMethodRevision>;
  transitionLifecycle(
    methodId: string,
    payload: MethodLifecycleTransitionRequest,
  ): Promise<MethodLifecycleTransitionResponse>;
  normalizeError(error: unknown): MethodEditorErrorInfo | null;
}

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

export type CalibrationProjection = Pick<MethodValidationResult, 'calibrationPreview' | 'effectiveSampleConcentrations'>;
export type CalibrationSnapshot = { methodId: string; editSeq: number; draftVersion: number; result: CalibrationProjection | null };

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

export interface SaveMethodCopyInput extends DraftDestination {
  name: string;
  description: string;
  targetModel?: (typeof newMethodModels)[number];
  omitCalibrationResponses?: boolean;
  omitScanBaselines?: boolean;
}

export const isUnsavedMethod = (detail: WavelengthScanMethodDetail) => detail.methodId === '';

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

export type { MethodSopSettings };
