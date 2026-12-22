import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import LockOutlinedIcon from '@mui/icons-material/LockOutlined';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Chip from '@mui/material/Chip';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Divider from '@mui/material/Divider';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import TextField from '@mui/material/TextField';
import ToggleButton from '@mui/material/ToggleButton';
import ToggleButtonGroup from '@mui/material/ToggleButtonGroup';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { useQueryClient } from '@tanstack/react-query';
import { useStore } from 'zustand';
import { typography } from '../../shared/tokens/designTokens';
import { FormField, FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { formControlSx } from '../../shared/ui/forms/formStyles';
import { saveDocumentSession } from '../../workbench/sessions/useDocumentSessions';
import { IntegerInput, NumberInput } from '../../shared/ui/inputs/NumberInput';
import { ReadOnlyField } from '../../shared/ui/inputs/ReadOnlyField';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import type { MethodApiClient, WavelengthScanMethodRevisionSummary } from './methodApi';
import { methodFoldersKey } from './methodFolderUi';
import { SaveMethodCopyDialog } from './SaveMethodCopyDialog';
import { currentCalibrationSnapshot, getMethodDraftIssues, isEnergyMode, isMethodDirty, isStagedPreparedClone, isUnsavedMethod, nativeScanModel, ordinaryPreparedSaveAsUnavailableReason, type MethodEditorController, type MethodFormFields } from './methodEditorStore';
import { MethodIssuesInspector, methodIssueAnchor, resolveMethodIssueTarget, type MethodEditorIssue, type SampleDockTab } from './MethodIssuesInspector';
import { methodsListKey } from './MethodLibraryWorkspace';
import { methodTypeLabel } from './methodTypes';
import { assignSampleCells, type MethodAccessories } from './methodAccessories';
import { changePeltier, changeTemperatureHolder, routineTarget, type TemperatureDraftInputs } from './methodTemperature';
import { changeSamplerRows, samplerLayout, type AutoSampler, type SamplerDraftInputs } from './methodAutoSampler';
import { activeSipper, type SipperDrafts } from './methodFluidics';
import { MethodFluidicsSection } from './MethodFluidicsSection';
import { MethodAutoSamplerSection } from './MethodAutoSamplerSection';
import { MethodPeltierSection } from './MethodPeltierSection';
import { MethodAccessoriesSection } from './MethodAccessoriesSection';
import { MethodSampleInfoSection } from './MethodSampleInfoSection';
import { MethodSampleDisplayWorkspace } from './MethodSampleDisplayWorkspace';
import { appendOrdinarySampleMember, canResizeCleanManualSampleGroups, EMPTY_SAMPLE_TEMPLATE, hasSamplePreparation, isCleanManualConcentration, isManualDormantConcentration, isQuant, manualSampleResizeUnavailable, SAMPLE_PATH, samplePreparationCopyUnavailable, supportsDilutionPreparation, usesPreparedConcentration } from './methodSampleTemplate';
import { WavelengthProgramPreview, WavelengthProgramSection, type WavelengthBatchDraft } from './WavelengthProgramSection';
import { wavelengthPath } from './wavelengthProgram';
import { TimeDriveSchedulePreview, TimeDriveSection } from './TimeDriveSection';
import { readTimeSchedule, timeFields, timePath } from './timeDriveDraft';
import { MethodThermalRampSection } from './MethodThermalRampSection';
import { thermalPath, thermalWavelengthPath } from './thermalRamp';
import { MethodVersionConflictDialog } from './MethodVersionConflictDialog';
import { hasActiveProcessing, processingSections, type ChainKey } from './processing/processingChains';
import { ProcessingChainSection } from './processing/ProcessingChainSection';
import { EquationTextDialog } from './processing/EquationTextDialog';
import { samplePasteColumns } from './methodSamplePaste';
import { projectSampleColumns } from './sampleTableDisplay';
import type { RecordedSpectrumPreviewPorts } from './processing/RecordedSpectrumPreview';
import { processingHasPeakThresholdPair } from './processing/peakThresholdPair';

import { MethodScanPreviewCard, ScanCollectionCard, ScanCycleSection, ScanEstimateStrip } from './ScanCycleAndPreview';
import { cyclePaths, parseCycleDraft } from './scanCycleDraft';
import { compareNumberDrafts } from '../../shared/ui/inputs/numberDraft';
import { ScanningQuantAcquisition, ScanningQuantAcquisitionPreview, ScanningQuantSection } from './ScanningQuantSection';
import { estimateScanningQuantAcquisition, legacyAnalyticalPath, quantPaths } from './scanningQuantDraft';
import { analyticalIdPath, defaultWavelengthQuantSettings, referencedWavelengthIds } from './wavelengthQuantDraft';
import { WavelengthQuantSection } from './WavelengthQuantSection';
import { calibrationFields, calibrationSection, needsPreparedResponseProjection } from './calibrationDraft';
import { CalibrationModel, MethodCalibrationSection } from './MethodCalibrationSection';

type EditorSection = 'general' | 'acquisition' | 'ramp' | 'rate' | 'quant' | 'calibration' | 'samples' | 'accessories' | 'corrections' | 'output' | 'history' | ChainKey;
type AccessoryPane = 'holder' | 'sampler' | 'temperature' | 'fluidics';

function accessoryPaneForIssue(path: string): AccessoryPane | undefined {
  const part = /^configuration\.accessories\.([^.[\]]+)/u.exec(path)?.[1];
  if (part === 'linearCellChanger') return 'holder';
  if (part === 'legacyAutoSampler') return 'sampler';
  if (part === 'peltier') return 'temperature';
  if (part === 'sipper' || part === 'stirrer') return 'fluidics';
}


interface PendingSamplerChange {
  editSeq: number;
  patch: Partial<MethodFormFields>;
  replacements: ReturnType<typeof changeSamplerRows>['replacements'];
  next: AutoSampler;
  autozeroChange?: [number, number];
}

const dateFormat = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });

const acquisitionFields = new Set([
  ...timeFields.map(timePath), timePath('durationDisplayUnit'),
  'startWavelengthNm', 'endWavelengthNm', 'intervalNm', 'scanSpeedCode', 'speedNmPerMin',
  'measurementMode', 'slitBandwidthNm', 'uvLampEnabled', 'visibleLampEnabled',
  'lampSwitchWavelengthNm', ...Object.values(cyclePaths),
]);

function fieldSection(field: string): EditorSection | 'global' {
  if (field === 'use100Baseline' || field === 'use0Baseline') return 'corrections';
  if (field.startsWith('configuration.rate.')) return 'rate';
  const calibration = calibrationSection(field);
  if (calibration) return calibration;
  if (field.startsWith('configuration.quant.') || (field === legacyAnalyticalPath || field === analyticalIdPath)) return 'quant';
  if (field.startsWith('configuration.acquisition.')) return 'acquisition';
  if (field === SAMPLE_PATH || field.startsWith(`${SAMPLE_PATH}.`)) return 'samples';
  if (field.startsWith('configuration.accessories.')) return 'accessories';
  const chain = /^configuration\.processing\.(preProcessChain|postProcessChain)(?:$|[.\[])/u.exec(field)?.[1];
  if (chain === 'preProcessChain' || chain === 'postProcessChain') return chain;
  if (field === thermalPath || field.startsWith(`${thermalPath}[`)) return 'ramp';
  if (field === thermalWavelengthPath) return 'acquisition';
  if (field === 'name' || field === 'description') return 'general';
  return acquisitionFields.has(field) || field === wavelengthPath || field.startsWith(`${wavelengthPath}[`) ? 'acquisition' : 'global';
}

export interface MethodInstrumentReadiness {
  serverReachable: boolean;
  canAcceptNewWork?: boolean;
  linkState?: string;
  canExecuteNewScan?: boolean;
}

export interface MethodEditorWorkspaceProps {
  previewPorts?: RecordedSpectrumPreviewPorts;
  controller: MethodEditorController;
  instrumentReadiness: MethodInstrumentReadiness;
  visible?: boolean;
  editorFocusRequest?: number;
  onOpenRevision: (revision: WavelengthScanMethodRevisionSummary) => void;
  onOpenMethod?: (method: { methodId: string; name: string }) => void;
  methodFolderApi?: Pick<MethodApiClient, 'listFolders' | 'getMethod'>;
  onRestartClone?: () => void;
}

export function MethodEditorWorkspace({
  previewPorts,
  controller,
  instrumentReadiness,
  visible = true,
  editorFocusRequest,
  onOpenRevision,
  onOpenMethod,
  methodFolderApi,
  onRestartClone,
}: MethodEditorWorkspaceProps) {
  const queryClient = useQueryClient();
  const state = useStore(controller.store);
  const { registerPendingEdit } = controller;
  const [requestedSection, setSection] = useState<EditorSection>('general');
  const stagedPreparedClone = isStagedPreparedClone(state.detail);
  const section = stagedPreparedClone ? 'general' : requestedSection;
  const [accessoryPane, setAccessoryPane] = useState<AccessoryPane>();
  const [sampleDockTab, setSampleDockTab] = useState<SampleDockTab>('preview');
  const [sampleInspectorTarget, setSampleInspectorTarget] = useState<HTMLDivElement | null>(null);
  const [sampleGridEditing, setSampleGridEditing] = useState(false);
  const [wavelengthBatch, setWavelengthBatch] = useState<WavelengthBatchDraft>({ input: '', error: '', notice: '' });
  const [entityLocate, setEntityLocate] = useState<{ issue: MethodEditorIssue; editSeq: number }>();
  const [copyOpen, setCopyOpen] = useState(false);
  const { firstSaveRecovery, firstSaveDestination } = state;
  const [pendingSampler, setPendingSampler] = useState<PendingSamplerChange>();
  const [confirmPublishOpen, setConfirmPublishOpen] = useState(false);

  const formatButtonRef = useRef<HTMLButtonElement>(null);
  const restoreFormatFocus = useRef(false);
  const saveButtonRef = useRef<HTMLButtonElement | null>(null);
  const publishButtonRef = useRef<HTMLButtonElement | null>(null);
  const conflictTriggerKindRef = useRef<'save' | 'publish'>('save');
  const restoreConflictTrigger = useRef(false);
  const [reloadFocusPending, setReloadFocusPending] = useState(false);
  const fieldRefs = useRef<Record<string, HTMLElement | null>>({});
  const pendingFieldFocus = useRef<{ anchor: string; editSeq: number } | null>(null);
  const lastFocusedField = useRef<string | null>(null);
  const setFieldRef = (field: string) => (el: HTMLElement | null) => {
    fieldRefs.current[field] = el;
  };

  useEffect(() => {
    void controller.load();
  }, [controller]);

  useEffect(() => {
    if (!visible || section !== 'acquisition' || state.loadState !== 'ready') return;
    const request = new AbortController();
    const timer = window.setTimeout(() => void controller.requestScanPreview(request.signal), 160);
    return () => { window.clearTimeout(timer); request.abort(); };
  }, [controller, section, state.editSeq, state.loadState, visible]);

  const preparationActive = usesPreparedConcentration(state.fields.sampleTemplate);
  const quantPreview = section === 'calibration' || section === 'samples' && preparationActive ||
    needsPreparedResponseProjection(state.fields.calibration, state.fields.sampleTemplate);
  // Format may show the applied working draft's authoritative concentrations. It never
  // sends its separate staged mode, which masks this map until the user applies it.
  const canPreviewCalibration = visible && !stagedPreparedClone && quantPreview && state.loadState === 'ready' &&
    (!state.formatTable || preparationActive) && !state.equationText;
  useEffect(() => {
    if (!canPreviewCalibration) return;
    const request = new AbortController();
    const timer = window.setTimeout(() => void controller.requestCalibrationPreview(request.signal), 160);
    return () => { window.clearTimeout(timer); request.abort(); };
  }, [canPreviewCalibration, controller, state.methodId, state.editSeq, state.detail?.draftVersion]);
  const currentCalibration = currentCalibrationSnapshot(state);
  const calibrationResult = currentCalibration?.result;
  const preparedEffective = calibrationResult?.effectiveSampleConcentrations ?? undefined;

  useEffect(() => {
    const pending = pendingFieldFocus.current;
    if (visible && pending) {
      pendingFieldFocus.current = null;
      if (pending.editSeq === controller.store.getState().editSeq) (fieldRefs.current[pending.anchor] ?? fieldRefs.current[section])?.focus();
    }
  }, [accessoryPane, controller, section, visible]);

  useLayoutEffect(() => {
    const field = lastFocusedField.current;
    if (visible && editorFocusRequest !== undefined && field !== null && pendingFieldFocus.current === null) {
      fieldRefs.current[field]?.focus();
    }
  }, [editorFocusRequest, visible]);

  useLayoutEffect(() => {
    if (!visible || !reloadFocusPending || state.busy !== null || state.conflictDialogOpen) return;
    setReloadFocusPending(false);
    const remembered = lastFocusedField.current ? fieldRefs.current[lastFocusedField.current] : null;
    const publish = publishButtonRef.current;
    (remembered ?? (publish && !publish.disabled ? publish : null)
      ?? document.getElementById(`tab-method:${state.methodId}`))?.focus();
  }, [visible, reloadFocusPending, state.busy, state.conflictDialogOpen, state.methodId]);

  useLayoutEffect(() => {
    if (visible && !state.formatTable && restoreFormatFocus.current) {
      restoreFormatFocus.current = false;
      formatButtonRef.current?.focus();
    }
  }, [state.formatTable, section, visible]);

  const requestSaveAs = useCallback(() => {
    const current = controller.store.getState();
    if (!visible || !methodFolderApi || copyOpen || confirmPublishOpen || pendingSampler ||
      current.conflictDialogOpen || current.formatTable || current.equationText || current.busy !== null ||
      current.loadState !== 'ready' || !current.detail || !current.capabilities || current.detail.archivedAtUtc ||
      isUnsavedMethod(current.detail)) return;
    controller.session.commitPendingEdit();
    if (!controller.hasPendingPreparedSampleCopy() && !controller.hasPendingOrdinaryCopyOptions() &&
        ordinaryPreparedSaveAsUnavailableReason(controller.store.getState())) return;
    setCopyOpen(true);
  }, [controller, copyOpen, confirmPublishOpen, methodFolderApi, pendingSampler, visible]);

  useLayoutEffect(() => {
    if (visible) return controller.registerSaveAsAction(requestSaveAs);
  }, [controller, requestSaveAs, visible]);

  const equationText = state.equationText;
  useLayoutEffect(() => {
    controller.setEquationTextVisible(visible);
    return () => controller.setEquationTextVisible(false);
  }, [controller, visible]);

  useLayoutEffect(() => {
    if (equationText && !equationText.stale && section !== equationText.chain) controller.invalidateEquationText();
  }, [controller, equationText, section]);

  if (state.loadState === 'idle' || state.loadState === 'loading') {
    return (
      <Box sx={{ p: 'var(--wb-workspace-inset)' }}>
        <Typography role="status" color="text.secondary">
          正在读取方法草稿…
        </Typography>
      </Box>
    );
  }

  if (state.loadState === 'error' || !state.detail || !state.capabilities) {
    return (
      <Stack spacing={1.5} sx={{ p: 'var(--wb-workspace-inset)', alignItems: 'flex-start' }}>
        <Alert severity="error">{state.loadError || '无法加载方法详情。'}</Alert>
        <Button variant="outlined" onClick={() => void controller.load(true)}>
          重新读取
        </Button>
      </Stack>
    );
  }

  const {
    detail,
    capabilities,
    referenceProfile,
    scanPreview,
    fields,
    busy,
    actionError,
    actionNotice,
    currentValidation,
    fieldErrors,
    undoStack,
    redoStack,
    conflict,
    conflictDialogOpen,
    conflictActionError,
  } = state;
  const dirty = isMethodDirty(detail, fields, preparedEffective);
  const archived = Boolean(detail.archivedAtUtc);
  const editableSectionActive = section !== 'history' && section !== 'output' && section !== 'samples' && section !== 'accessories';
  const sampleEditPending = visible && section === 'samples' && sampleGridEditing;
  const unsaved = isUnsavedMethod(detail);
  const multipleCycles = parseCycleDraft(fields).multiple;
  const methodType = methodTypeLabel(detail.methodType);
  const chains = processingSections(detail.configuration.methodType);
  const scan = detail.configuration.methodType === 'Scan';
  const quant = detail.configuration.methodType === 'ScanningQuant' ? fields.scanningQuant : undefined;
  const samplePreviewSelected = visible && section === 'samples' && sampleDockTab === 'preview';
  const quantPlan = (section === 'acquisition' || samplePreviewSelected) && quant
    ? estimateScanningQuantAcquisition(fields, quant.speedInput) : null;
  const discreteQuant = detail.configuration.methodType === 'WavelengthQuant' ? fields.wavelengthQuant : undefined;
  const calibration = quant || discreteQuant ? fields.calibration ?? calibrationFields() : undefined;
  const concentrationUnit = quant?.concentrationUnit ?? discreteQuant?.quant?.concentrationUnit ?? defaultWavelengthQuantSettings.concentrationUnit;
  const quantOrder = quant ? compareNumberDrafts(fields.startWavelengthInput, fields.endWavelengthInput, { min: 190, max: 1100 }) : undefined;
  const quantRange = quantOrder ? (quantOrder < 0
    ? `${fields.startWavelengthInput}–${fields.endWavelengthInput}` : `${fields.endWavelengthInput}–${fields.startWavelengthInput}`) : undefined;
  const analysisSections = calibration ? [
    ...chains.filter(({ key }) => key === 'preProcessChain'),
    { key: 'quant' as const, label: '比尔定律定量' },
    { key: 'calibration' as const, label: '校准' },
    ...chains.filter(({ key }) => key === 'postProcessChain'),
  ] : detail.configuration.methodType === 'TimeDrive' ? [
    ...chains.filter(({ key }) => key === 'preProcessChain'),
    { key: 'rate' as const, label: '速率分析' },
    ...chains.filter(({ key }) => key === 'postProcessChain'),
  ] : chains;
  const currentChain = chains.find(({ key }) => section === key);
  const seenIssues = new Set<string>();
  const issues: MethodEditorIssue[] = (stagedPreparedClone ? currentValidation?.issues ?? [] :
    getMethodDraftIssues(fields, currentValidation, detail.configuration, preparedEffective)).flatMap(
    ({ field, message, severity }) => {
      // Older Server diagnostics can duplicate one path and message for several bad parameters.
      const key = JSON.stringify([field, message, severity]);
      if (seenIssues.has(key)) return [];
      seenIssues.add(key);
      const candidate = fieldSection(field);
      const chainMissing = (candidate === 'preProcessChain' || candidate === 'postProcessChain')
        && !chains.some(({ key }) => key === candidate);
      return [{
        path: field, sectionId: chainMissing ? 'global' : candidate, message,
        severity: severity === 'warning' || severity === 'info' ? severity : 'error',
        target: resolveMethodIssueTarget(field, fields.sampleTemplate, fields.processing, fields.wavelengthRows, fields.thermalRows),
      } satisfies MethodEditorIssue];
    },
  );
  function sectionIssueCount(section: EditorSection) {
    return issues.filter(({ sectionId }) => sectionId === section).length;
  }
  function issueBadge(section: EditorSection) {
    const count = sectionIssueCount(section);
    return count > 0 ? <Chip component="span" size="small" label={count} aria-hidden="true" sx={{ ml: 'auto' }} /> : null;
  }
  function issueDescription(section: EditorSection) {
    const count = sectionIssueCount(section);
    return count ? `${count} 项问题` : undefined;
  }
  const errorCount = issues.filter(({ severity }) => severity === 'error').length;
  const locateIssue = entityLocate?.editSeq === state.editSeq ? entityLocate.issue : undefined;
  const processingExecutionUnavailable = hasActiveProcessing(fields.processing);
  const latestPublishedRevNumber = detail.latestPublishedRevision?.revisionNumber ?? null;
  const alreadyPublishedUnchanged = !dirty && !detail.hasUnpublishedChanges && latestPublishedRevNumber !== null;
  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  const useEnergy = isEnergyMode(fields.measurementMode);
  const energyBaselineNotice = `当前测量模式为能量（${fields.measurementMode}），不使用基线校正。`;
  const scanOrdinate = fields.measurementMode === 'Absorbance' ? 'A'
    : fields.measurementMode === 'PercentTransmittance' ? '%T' : undefined;
  const model = detail.configuration.instrumentModel;
  const offline = Boolean(referenceProfile);
  const wavelengthProgram = detail.configuration.methodType === 'WavelengthProgram' || detail.configuration.methodType === 'WavelengthQuant';
  const timeDrive = fields.timeDrive;
  const timeSchedule = timeDrive && readTimeSchedule(timeDrive, model === nativeScanModel);
  const thermal = detail.configuration.methodType === 'ThermalDenaturation';
  const native = detail.configuration.methodType === 'Scan' ? detail.configuration.acquisition : undefined;
  const speedField = offline ? 'speedNmPerMin' : 'scanSpeedCode';
  const speeds = referenceProfile
    ? referenceProfile.speeds.map((speed) => ({
        ...speed, code: speed.speedNmPerMin, label: `${speed.speedNmPerMin} nm/min`,
      }))
    : capabilities.speeds;
  const selectedSpeed = speeds.find((speed) => speed.code === fields.scanSpeedCode);
  const intervals = referenceProfile?.speeds.find((speed) => speed.speedNmPerMin === fields.scanSpeedCode)?.intervalsNm;
  const slits = referenceProfile
    ? referenceProfile.slits.map((bandwidthNm) => ({ bandwidthNm, label: `${bandwidthNm} nm` }))
    : capabilities.slits;
  const options = [
    ...capabilities.measurementModes,
    { value: 'PercentReflectance', label: '反射率 (%R)', enabled: true },
    { value: 'E1', label: 'E1', enabled: true },
    { value: 'E2', label: 'E2', enabled: true },
  ];
  const waveRange = `${capabilities.minWavelengthNm}–${capabilities.maxWavelengthNm} nm`;
  const lampMin = referenceProfile?.minLampSwitchWavelengthNm ?? capabilities.minLampSwitchWavelengthNm;
  const lampMax = referenceProfile?.maxLampSwitchWavelengthNm ?? capabilities.maxLampSwitchWavelengthNm;
  const LampSwitchInput = offline ? NumberInput : IntegerInput;
  const lampIsActive = fields.uvLampEnabled || fields.visibleLampEnabled;
  const nextRevisionNumber = (latestPublishedRevNumber ?? 0) + 1;
  const cellChanger = fields.accessories?.linearCellChanger;
  const peltier = fields.accessories?.peltier;
  const accessoryProfile = model === capabilities.targetModel ? capabilities : referenceProfile;
  const legacyAutoSampler = fields.accessories?.legacyAutoSampler;
  const samplerCapability = accessoryProfile?.referenceAutoSampler;
  const activeSamplerLayout = samplerLayout(legacyAutoSampler, samplerCapability);
  const fluidicCapability = accessoryProfile?.referenceFluidics;
  const sipper = fields.accessories?.sipper;
  const stirrer = fields.accessories?.stirrer;
  const activeSipperSettings = activeSipper(sipper, fluidicCapability);
  const temperature = accessoryProfile?.referenceTemperature;
  const baseCellCounts = accessoryProfile?.linearCellChangerSlotCounts ?? [];
  const cellCounts = peltier?.enabled && peltier.kind === 'PTCK' && temperature?.controllerKind === 'PTCK'
    ? temperature.linkedCellChangerSlotCounts : baseCellCounts;
  const accessoryOptions: { key: AccessoryPane; label: string; enabled: boolean }[] = [];
  if (baseCellCounts.length || cellChanger)
    accessoryOptions.push({ key: 'holder', label: '线性池架', enabled: cellChanger?.enabled === true });
  if (samplerCapability || legacyAutoSampler)
    accessoryOptions.push({ key: 'sampler', label: 'AutoSampler', enabled: legacyAutoSampler?.enabled === true });
  if (temperature)
    accessoryOptions.push({ key: 'temperature', label: `${temperature.controllerKind} Peltier`, enabled: peltier?.enabled === true });
  if (fluidicCapability?.sipperAvailable || fluidicCapability?.stirrerSpeeds?.length || sipper || stirrer)
    accessoryOptions.push({ key: 'fluidics', label: '吸样与搅拌', enabled: sipper?.enabled === true || stirrer?.enabled === true });
  const selectedAccessory = accessoryOptions.find((option) => option.key === accessoryPane)?.key ??
    accessoryOptions.find((option) => option.key === 'temperature' && option.enabled)?.key ??
    accessoryOptions.find((option) => option.enabled)?.key ?? accessoryOptions[0]?.key;
  const invalidResizeHolder = cellChanger?.enabled && (!cellCounts.includes(cellChanger.slotCount)
    || !cellChanger.enabledSlots.length || new Set(cellChanger.enabledSlots).size !== cellChanger.enabledSlots.length
    || cellChanger.enabledSlots.some((slot) => !Number.isInteger(slot) || slot < 1 || slot > cellChanger.slotCount)
    || legacyAutoSampler?.enabled);
  const invalidResizeSampler = legacyAutoSampler?.enabled && !activeSamplerLayout?.positions.length;
  const preparationPresent = hasSamplePreparation(fields.sampleTemplate);
  const copyPreparation = preparationPresent || hasSamplePreparation(detail.configuration.sampleTemplate);
  const copySource = detail.configuration;
  const explicitPreparedLevel = !unsaved && capabilities.quantPreparedWorkingCopySaveAsVersion === 6 &&
    capabilities.quantPreparedWorkingCopySettingsVersion === 1 && usesPreparedConcentration(copySource.sampleTemplate) &&
    (copySource.methodType === 'ScanningQuant' || copySource.methodType === 'WavelengthQuant') &&
    !!copySource.calibration && copySource.calibration.type !== 'SingleStandard';
  const preparedResponseCopyIds = !unsaved && capabilities.quantPreparedCalibrationSaveAsVersion === 2 &&
    usesPreparedConcentration(copySource.sampleTemplate) &&
    (copySource.methodType === 'ScanningQuant' || copySource.methodType === 'WavelengthQuant')
    ? new Set(copySource.calibration?.standards.map(({ rowId }) => rowId)) : undefined;
  const pendingCopyRecovery = controller.hasPendingPreparedSampleCopy() || controller.hasPendingOrdinaryCopyOptions();
  const preparedCopyUnavailable = copyPreparation && !pendingCopyRecovery
    ? ordinaryPreparedSaveAsUnavailableReason(state) : undefined;
  const preparedCopyReasonId = `prepared-copy-reason-${detail.methodId}`;
  const manualResizeAllowed = canResizeCleanManualSampleGroups(fields.sampleTemplate, detail.configuration.methodType)
    && Object.values(fields.accessories ?? {}).every(value => value == null);
  const sampleResizeBlock = preparationPresent && !manualResizeAllowed
    ? fields.sampleTemplate?.preparationMode === 'Concentration' ? manualSampleResizeUnavailable : '样品制备模板暂不支持批量调整样品组。'
    : busy !== null ? '请等待当前操作完成。'
    : invalidResizeHolder || invalidResizeSampler ? '请先修正当前样品附件或位置配置。' : undefined;
  const sampleAppendBlock = preparationPresent ? '样品制备模板暂不支持新增组内样品行。'
    : cellChanger?.enabled || legacyAutoSampler?.enabled ? '启用池架或 AutoSampler 时不能新增组内样品行。'
      : busy !== null ? '请等待当前操作完成。' : undefined;
  const accessoryExecutionUnavailable = peltier?.enabled === true
    || cellChanger?.enabled === true || fields.accessories?.legacyAutoSampler?.enabled === true;

  function applyAccessories(next: (current: MethodAccessories | null | undefined) => MethodAccessories, raw?: TemperatureDraftInputs, accepted?: TemperatureDraftInputs) {
    controller.session.commitPendingEdit?.();
    const current = controller.store.getState().fields;
    const accessories = next(current.accessories);
    const holder = accessories.linearCellChanger;
    const previous = current.accessories?.linearCellChanger;
    const placementChanged = holder?.enabled && (!previous?.enabled || previous.enabledSlots !== holder.enabledSlots);
    controller.applyFields({
      accessories,
      ...(raw === undefined ? {} : { temperatureDraftInputs: raw }),
      ...(accepted === undefined ? {} : { temperatureDecimalInputs: { ...current.temperatureDecimalInputs, ...accepted } }),
      ...(placementChanged ? { sampleTemplate: assignSampleCells(current.sampleTemplate, holder, 'remap') } : {}),
    });
  }
  function updateAutoSampler(next: AutoSampler, raw?: SamplerDraftInputs, accepted?: SamplerDraftInputs) {
    controller.session.commitPendingEdit?.();
    const current = controller.store.getState();
    const previous = current.fields.accessories?.legacyAutoSampler;
    const nextLayout = samplerLayout(next, samplerCapability);
    const placementChanged = next.enabled && (!previous?.enabled || previous.model !== next.model ||
      previous.trayPositions !== next.trayPositions || previous.autozeroPosition !== next.autozeroPosition || previous.flush !== next.flush);
    const adjustment = placementChanged ? changeSamplerRows(current.fields.sampleTemplate, nextLayout, 'layout') : undefined;
    const patch: Partial<MethodFormFields> = {
      accessories: { ...current.fields.accessories, legacyAutoSampler: next },
      ...(raw === undefined ? {} : { samplerDraftInputs: raw }),
      ...(accepted === undefined ? {} : { autoSamplerDecimalText: { ...current.fields.autoSamplerDecimalText, ...accepted } }),
      ...(adjustment ? { sampleTemplate: adjustment.template } : {}),
    };
    const autozeroChange: [number, number] | undefined = previous?.enabled && next.enabled &&
      (previous.model !== next.model || previous.trayPositions !== next.trayPositions) &&
      previous.autozeroPosition != null && next.autozeroPosition != null && previous.autozeroPosition !== next.autozeroPosition
      ? [previous.autozeroPosition, next.autozeroPosition] : undefined;
    if (autozeroChange || adjustment?.replacements.length) {
      setPendingSampler({ editSeq: current.editSeq, patch, replacements: adjustment?.replacements ?? [], next, autozeroChange });
      return;
    }
    controller.applyFields(patch);
  }

  function applyFluidics(change: Pick<MethodAccessories, 'sipper' | 'stirrer'>, raw?: SipperDrafts, accepted?: SipperDrafts) {
    controller.session.commitPendingEdit?.();
    const current = controller.store.getState().fields;
    controller.applyFields({
      accessories: { ...current.accessories, ...change },
      ...(raw === undefined ? {} : { sipperDrafts: raw }),
      ...(accepted === undefined ? {} : { sipperDecimalText: { ...current.sipperDecimalText, ...accepted } }),
    });
  }

  function confirmSamplerChange() {
    if (!pendingSampler || pendingSampler.editSeq !== controller.store.getState().editSeq) return;
    controller.applyFields(pendingSampler.patch);
    setPendingSampler(undefined);
  }
  const offlineExecutionMessage = '当前 Flow Pilot 暂不能发布或运行此组合';
  const publishDisabledReason = archived
    ? '已归档（只读）'
    : sipper?.enabled || stirrer?.enabled
    ? 'Sipper 和磁力搅拌器仅支持离线配置，暂不可发布执行'
    : accessoryExecutionUnavailable
    ? '启用采样或温控附件时仅支持配置，暂不可发布执行'
    : dirty
    ? '请先保存草稿'
    : multipleCycles ? '多周期扫描不可发布执行'
    : !detail.acquisitionType
      ? offlineExecutionMessage
      : alreadyPublishedUnchanged ? `当前草稿已发布为 V${latestPublishedRevNumber}`
        : processingHasPeakThresholdPair(fields.processing) ? '独立的吸光度和透射率峰阈值只支持草稿和预览，不能发布。'
        : processingExecutionUnavailable ? '已启用的处理步骤仅支持编辑，暂不能发布。' : '';

  function renderScanningQuantPreview() {
    return quant && <ScanningQuantAcquisitionPreview plan={quantPlan}
      analyte={fieldFeedback(quantPaths.componentName).error ? '' : quant.componentName.trim()}
      concentrationUnit={fieldFeedback(quantPaths.concentrationUnit).error ? undefined : quant.concentrationUnit} />;
  }

  // Sample Preview reads only configured draft inputs. The acquisition chart also shows
  // an illustrative curve, which is not a measurement and does not belong in this dock.
  function renderSamplePreview() {
    if (quant) return renderScanningQuantPreview();
    if (wavelengthProgram) return <WavelengthProgramPreview rows={fields.wavelengthRows ?? []} />;
    if (timeDrive) return <TimeDriveSchedulePreview fields={timeDrive} native={model === nativeScanModel} />;
    if (!scan) return undefined;

    const order = compareNumberDrafts(fields.startWavelengthInput, fields.endWavelengthInput, {
      min: capabilities.minWavelengthNm, max: capabilities.maxWavelengthNm, allowScientificNotation: true,
    });
    if (!order || (offline && order > 0)) return (
      <Typography variant="body2" color="text.secondary">请输入有效的起始和结束波长后预览。</Typography>
    );
    return <Stack component="section" aria-label="扫描范围预览" spacing={0.75}>
      <Typography component="h2" variant="body2" sx={{ fontWeight: 600 }}>扫描范围</Typography>
      <Typography variant="body2">
        {fields.startWavelengthInput.trim()} nm → {fields.endWavelengthInput.trim()} nm
      </Typography>
      <Typography variant="caption" color="text.secondary">仅显示草稿设置，不是测量数据。</Typography>
    </Stack>;
  }

  function focusIssue(issue: MethodEditorIssue) {
    const field = issue.path === legacyAnalyticalPath ? quantPaths.signalStartNm
      : issue.target?.kind === 'wavelength'
      ? methodIssueAnchor({ ...issue, target: { ...issue.target, field: 'wavelengthNm' } })
      : methodIssueAnchor(issue);
    const nextSection = fieldSection(issue.path);
    if (nextSection === 'global' || issue.sectionId !== nextSection) return;
    if (nextSection === 'samples') {
      if (issue.target?.kind === 'displayColumn' || issue.target?.kind === 'replicates') {
        const opened = !archived && visible && controller.openFormatTable(
          issue.target.kind === 'displayColumn' ? { columnId: issue.target.id, editSeq: state.editSeq } : undefined,
        );
        if (!opened) {
          setSampleDockTab('inspector');
          setEntityLocate({ issue: { ...issue }, editSeq: state.editSeq });
        }
        setSection(nextSection);
        return;
      }
      setSampleDockTab('inspector');
      // A repeated click on the same Issue is a new focus request.
      setEntityLocate({ issue: { ...issue }, editSeq: state.editSeq });
      setSection(nextSection);
    } else if (nextSection === 'preProcessChain' || nextSection === 'postProcessChain') {
      setEntityLocate({ issue, editSeq: state.editSeq });
      setSection(nextSection);
    } else if (nextSection === 'accessories') {
      const targetAccessory = accessoryPaneForIssue(issue.path);
      if (targetAccessory && accessoryOptions.some((option) => option.key === targetAccessory) &&
          (section !== nextSection || targetAccessory !== selectedAccessory)) {
        pendingFieldFocus.current = { anchor: field, editSeq: state.editSeq };
        setAccessoryPane(targetAccessory);
        setSection(nextSection);
      } else if (section === nextSection) {
        (fieldRefs.current[field] ?? fieldRefs.current[nextSection])?.focus();
      } else {
        pendingFieldFocus.current = { anchor: field, editSeq: state.editSeq };
        setSection(nextSection);
      }
    } else if (nextSection === section) {
      (fieldRefs.current[field] ?? fieldRefs.current[nextSection])?.focus();
    } else {
      pendingFieldFocus.current = { anchor: field, editSeq: state.editSeq };
      setSection(nextSection);
    }
  }

  function fieldFeedback(field: string) {
    const helperText = fieldErrors[field] ?? (calibration ? issues.find(issue => issue.path === field ||
      (field === quantPaths.signalStartNm && issue.path === legacyAnalyticalPath))?.message : undefined);
    return { error: Boolean(helperText), helperText };
  }

  async function handleSave() {
    conflictTriggerKindRef.current = 'save';
    await saveDocumentSession(controller.session);
  }

  async function handleConfirmPublish() {
    conflictTriggerKindRef.current = 'publish';
    const published = await controller.publish();
    setConfirmPublishOpen(false);
    if (published) {
      void queryClient.invalidateQueries({ queryKey: methodsListKey });
    }
  }

  function handleCancelConflict() {
    restoreConflictTrigger.current = true;
    controller.dismissConflictDialog();
  }

  async function handleConfirmReload(reviewedVersion: number) {
    if (!await controller.reloadFromServer(reviewedVersion)) return;
    setReloadFocusPending(true);
    void queryClient.invalidateQueries({ queryKey: methodsListKey });
  }

  async function handleSaveAsNewDraft() {
    restoreConflictTrigger.current = false;
    const created = await controller.saveAsNewDraft();
    if (!created) return;
    await queryClient.invalidateQueries({ queryKey: methodsListKey });
    onOpenMethod?.({ methodId: created.methodId, name: created.name });
  }

  function handleConflictDialogExited() {
    if (restoreConflictTrigger.current) {
      restoreConflictTrigger.current = false;
      const preferred = conflictTriggerKindRef.current === 'publish'
        ? publishButtonRef.current
        : saveButtonRef.current;
      if (preferred && !preferred.disabled) {
        preferred.focus();
        return;
      }
      if (saveButtonRef.current && !saveButtonRef.current.disabled) {
        saveButtonRef.current.focus();
        return;
      }
      if (publishButtonRef.current && !publishButtonRef.current.disabled) {
        publishButtonRef.current.focus();
        return;
      }
      document.getElementById(`tab-method:${state.methodId}`)?.focus();
    }
  }

  if (state.formatTable) {
    const formatTable = state.formatTable;
    const finishFormat = (...changes: Parameters<typeof controller.finishFormatTable>) => {
      if (controller.finishFormatTable(...changes)) {
        restoreFormatFocus.current = true;
        setSection('samples');
      }
    };
    return <MethodSampleDisplayWorkspace
      active={visible}
      stale={formatTable.base !== fields.sampleTemplate}
      notice={formatTable.notice}
      initialColumnId={formatTable.initialColumnId}
      template={fields.sampleTemplate ?? EMPTY_SAMPLE_TEMPLATE}
      methodName={fields.name.trim() || detail.name}
      methodType={detail.configuration.methodType}
      preparation={calibration && capabilities.quantDissolvedSolidPreparationVersion === 1 && !(unsaved && detail.origin)
        ? { concentrationUnit, supportsDilution: supportsDilutionPreparation(capabilities), effective: calibrationResult?.effectiveSampleConcentrations ?? undefined } : undefined}
      cellSlots={cellChanger?.enabled ? cellChanger.enabledSlots : undefined}
      autoSampler={activeSamplerLayout}
      targetTemperature={routineTarget(peltier)}
      sipper={!!activeSipperSettings}
      onDirty={controller.setFormatTableDirty}
      onClose={() => finishFormat()}
      onApply={finishFormat} />;
  }

  const instrumentSummary = !instrumentReadiness.serverReachable
    ? 'Server 待连接'
    : !instrumentReadiness.linkState
      ? '未获取'
      : instrumentReadiness.canExecuteNewScan && instrumentReadiness.canAcceptNewWork
        ? `就绪（${instrumentReadiness.linkState}）`
        : `不可执行新扫描（${instrumentReadiness.linkState}）`;

  return (
    <Box className="wb-workspace" onFocusCapture={(event) => {
      const focused = Object.keys(fieldRefs.current).find((field) => fieldRefs.current[field] === event.target);
      if (focused) lastFocusedField.current = focused;
    }}>
      <header className="wb-workspace-heading">
        <div>
          <Box component="h1" sx={{ flexWrap: 'wrap', overflowWrap: 'anywhere' }}>
            {detail.name}
            {!unsaved && <Chip size="small" label={detail.methodCode} sx={{ ...typography.code }} />}
            <Chip size="small" icon={<LockOutlinedIcon />} label={methodType} variant="outlined" />
            {dirty && <Chip size="small" color="warning" variant="outlined" label="未保存更改" />}
          </Box>
          <p>
            {model}
            <span>·</span>
            {!unsaved && (
              <>
                草稿版本 {detail.draftVersion}
                <span>·</span>
              </>
            )}
            {detail.latestPublishedRevision
              ? `最新已发布 V${detail.latestPublishedRevision.revisionNumber}`
              : '尚未发布正式版本'}
          </p>
          {methodFolderApi && !unsaved && preparedCopyUnavailable && <Typography id={preparedCopyReasonId} variant="caption"
            color="text.secondary">{preparedCopyUnavailable}</Typography>}
        </div>
        <div className="wb-command-bar">
          <Button color="inherit" title="撤销 (Ctrl+Z)" disabled={archived || !undoStack.length || busy === 'reload'} onClick={controller.session.undo}>
            撤销
          </Button>
          <Button color="inherit" title="重做 (Ctrl+Y)" disabled={archived || !redoStack.length || busy === 'reload'} onClick={controller.session.redo}>
            重做
          </Button>
          <Button
            ref={saveButtonRef}
            variant="outlined"
            disabled={archived || busy !== null || (!dirty && !sampleEditPending) || Boolean(firstSaveRecovery)}
            onClick={() => void handleSave()}
          >
            {busy === 'save' ? '保存中…' : '保存草稿'}
          </Button>
          {methodFolderApi && !isUnsavedMethod(detail) && <Button variant="outlined" disabled={archived || busy !== null || Boolean(preparedCopyUnavailable)}
            aria-describedby={preparedCopyUnavailable ? preparedCopyReasonId : undefined}
            onClick={requestSaveAs}>
            另存为
          </Button>}
          {!stagedPreparedClone && <>
          <Button variant="outlined" disabled={busy !== null} onClick={() => void controller.validate()}>
            {busy === 'validate' ? '校验中…' : '校验'}
          </Button>
          <Tooltip title={publishDisabledReason}>
            <span>
              <Button
                ref={publishButtonRef}
                variant="contained"
                disabled={busy !== null || Boolean(publishDisabledReason)}
                onClick={() => setConfirmPublishOpen(true)}
              >
                {busy === 'publish' ? '发布中…' : '发布'}
              </Button>
            </span>
          </Tooltip>
          <Button
            variant="outlined"
            onClick={() => setSection('history')}
          >
            版本历史
          </Button>
          </>}
        </div>
      </header>

      <Box sx={{ flex: 1, display: 'flex', flexDirection: { xs: 'column', sm: 'row' }, minHeight: 0 }}>
        {!stagedPreparedClone && <Box
          component="nav"
          aria-label="方法配置分区"
          sx={{
            width: { xs: 'auto', sm: 184 },
            flex: 'none',
            borderInlineEnd: { sm: '1px solid var(--wb-rule)' },
            borderBottom: { xs: '1px solid var(--wb-rule)', sm: 'none' },
            bgcolor: 'var(--wb-subtle)',
            p: 1,
            display: 'flex',
            flexDirection: { xs: 'row', sm: 'column' },
            flexWrap: 'wrap',
            gap: 0.5,
          }}
        >
          <Typography variant="caption" color="text.secondary" sx={{ px: 1, py: 0.5, display: { xs: 'none', sm: 'block' } }}>
            方法配置
          </Typography>
          <Button
            variant={section === 'general' ? 'outlined' : 'text'}
            aria-current={section === 'general' ? 'true' : undefined}
            aria-description={issueDescription('general')}
            color={section === 'general' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => setSection('general')}
          >
            常规{issueBadge('general')}
          </Button>
          <Button
            variant={section === 'acquisition' ? 'outlined' : 'text'}
            aria-current={section === 'acquisition' ? 'true' : undefined}
            aria-description={issueDescription('acquisition')}
            color={section === 'acquisition' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => setSection('acquisition')}
          >
            采集{issueBadge('acquisition')}
          </Button>
          {thermal && <Button variant={section === 'ramp' ? 'outlined' : 'text'}
            aria-current={section === 'ramp' ? 'true' : undefined}
            aria-description={issueDescription('ramp')}
            color={section === 'ramp' ? 'primary' : 'inherit'} sx={{ justifyContent: 'flex-start' }}
            onClick={() => setSection('ramp')}>
            Ramp{issueBadge('ramp')}
          </Button>}
          <Button
            variant={section === 'samples' ? 'outlined' : 'text'}
            aria-current={section === 'samples' ? 'true' : undefined}
            aria-description={issueDescription('samples')}
            color={section === 'samples' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => {
              setEntityLocate(undefined);
              if (section !== 'samples') setSampleDockTab('preview');
              setSection('samples');
            }}
          >
            样品信息{issueBadge('samples')}
          </Button>
          <Button
            variant={section === 'accessories' ? 'outlined' : 'text'}
            aria-current={section === 'accessories' ? 'true' : undefined}
            aria-description={issueDescription('accessories')}
            color={section === 'accessories' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => {
              setAccessoryPane(selectedAccessory);
              setSection('accessories');
            }}
          >
            附件{issueBadge('accessories')}
          </Button>
          <Button
            variant={section === 'corrections' ? 'outlined' : 'text'}
            aria-current={section === 'corrections' ? 'true' : undefined}
            aria-description={issueDescription('corrections')}
            color={section === 'corrections' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => setSection('corrections')}
          >
            基线校正{issueBadge('corrections')}
          </Button>
          {analysisSections.map(({ key, label }) => <Button
            key={key}
            variant={section === key ? 'outlined' : 'text'}
            aria-current={section === key ? 'true' : undefined}
            aria-description={issueDescription(key)}
            color={section === key ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => { setEntityLocate(undefined); setSection(key); }}
          >
            {label}{issueBadge(key)}
          </Button>)}
          <Button
            variant={section === 'output' ? 'outlined' : 'text'}
            aria-current={section === 'output' ? 'true' : undefined}
            color={section === 'output' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => { setEntityLocate(undefined); setSection('output'); }}
          >
            输出与选项
          </Button>
          <Divider sx={{ my: 0.75, display: { xs: 'none', sm: 'block' } }} />
          <Typography variant="caption" color="text.secondary" sx={{ px: 1, py: 0.5, display: { xs: 'none', sm: 'block' } }}>
            修订管理
          </Typography>
          <Button
            variant={section === 'history' ? 'outlined' : 'text'}
            aria-current={section === 'history' ? 'true' : undefined}
            color={section === 'history' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => setSection('history')}
          >
            版本历史 ({detail.revisions.length})
          </Button>
        </Box>}

        <Box sx={{ flex: 1, overflow: 'auto', p: 'var(--wb-workspace-inset)', bgcolor: 'background.paper' }}>
          <Stack spacing={2} sx={{ maxWidth: section === 'samples' ? 'none' : section === 'ramp' ? 1000 : currentChain ? 1280 : 720 }}>
            {archived && (
              <Alert severity="warning" role="status">
                已归档（只读）
              </Alert>
            )}
            {conflict && !conflictDialogOpen && (
              <Alert
                severity="warning"
                action={
                  <Button color="inherit" size="small" onClick={() => controller.reopenConflictDialog()}>
                    查看冲突详情
                  </Button>
                }
              >
                服务端已存在更新草稿版本（v{conflict.serverDraft.draftVersion}），您的工作副本已保留。
              </Alert>
            )}
            {firstSaveRecovery && <Alert severity="error"
              action={firstSaveRecovery.kind === 'destination' && methodFolderApi
                ? <Button onClick={() => setCopyOpen(true)}>更改保存位置</Button>
                : firstSaveRecovery.kind === 'clone-source' && onRestartClone
                  ? <Button onClick={onRestartClone}>返回方法库重新克隆</Button>
                  : undefined}>{firstSaveRecovery.message}</Alert>}
            {actionError && !issues.some(({ message }) => message === actionError) && <Alert severity="error">{actionError}</Alert>}
            {actionNotice && <Alert severity="success" role="status">{actionNotice}</Alert>}
            {stagedPreparedClone && <Alert severity="info">
              将按来源草稿 r{detail.origin?.sourceDraftVersion} 原样复制样品制备和校准输入。请先保存草稿，再编辑参数。
            </Alert>}

            {/* Draft validation status (independent of instrument readiness) */}
            {!stagedPreparedClone && (currentValidation === null && issues.length === 0 ? (!currentChain && (
              <Alert severity="info">参数校验：待校验</Alert>
            )) : currentValidation?.isValid ? (
              <Alert severity="success">
                参数校验通过 · 预计采点数：{currentValidation.expectedPointCount ?? '—'} 点
                {currentValidation.effectiveLampSwitchWavelengthNm !== null && currentValidation.effectiveLampSwitchWavelengthNm !== undefined
                  ? ` · 有效灯切换波长：${currentValidation.effectiveLampSwitchWavelengthNm} nm`
                  : ' · 单灯模式下切换点未生效'}
              </Alert>
            ) : (
              <Typography variant="body2" color="error">
                参数校验未通过（{errorCount} 项需修正）
              </Typography>
            ))}


            {/* Instrument readiness status (explicitly separated) */}
            {!stagedPreparedClone && !currentChain && <Box
              sx={{
                px: 1.5,
                py: 1,
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
                bgcolor: 'var(--wb-subtle)',
              }}
            >
              <Typography variant="body2" color="text.secondary">
                {detail.acquisitionType ? `实际设备准备：${instrumentSummary}`
                  : `方法能力：可编辑草稿，校验通过后可保存；${offlineExecutionMessage}`}
              </Typography>
            </Box>}

            {editableSectionActive && <Box component="fieldset" disabled={archived} sx={{ border: 0, p: 0, m: 0, minWidth: 0 }}>
            {section === 'general' && (
              <FormSection title="常规信息">
                <FormGrid columns={1}>
                  <FormField label="方法名称" required {...fieldFeedback('name')}>
                    {({ id, ...attributes }) => (
                      <TextField id={id} required fullWidth value={fields.name} error={Boolean(fieldErrors.name)}
                        inputRef={setFieldRef('name')} slotProps={{ htmlInput: attributes }} sx={formControlSx}
                        onChange={(event) => controller.setField('name', event.target.value)} />
                    )}
                  </FormField>
                  <FormGrid>
                    <ReadOnlyField label="仪器型号" value={model} />
                    <ReadOnlyField label="方法类型" value={methodType} />
                  </FormGrid>
                  <FormField label="方法说明（可选）" {...fieldFeedback('description')}>
                    {({ id, ...attributes }) => (
                      <TextField id={id} multiline minRows={3} fullWidth value={fields.description} error={Boolean(fieldErrors.description)}
                        inputRef={setFieldRef('description')} slotProps={{ htmlInput: attributes }}
                        onChange={(event) => controller.setField('description', event.target.value)} />
                    )}
                  </FormField>
                </FormGrid>
              </FormSection>
            )}

            {section === 'acquisition' && wavelengthProgram && (
              <WavelengthProgramSection rows={fields.wavelengthRows ?? []}
                referencedIds={discreteQuant ? referencedWavelengthIds(discreteQuant) : undefined}
                onChange={rows => controller.setField('wavelengthRows', rows)}
                batch={wavelengthBatch} onBatchChange={setWavelengthBatch}
                fieldErrors={fieldErrors}
                batchInputRef={setFieldRef(wavelengthPath)}
                rowInputRef={id => setFieldRef(methodIssueAnchor({ path: wavelengthPath,
                  target: { kind: 'wavelength', id, field: 'wavelengthNm' } }))}
              />
            )}

            {timeDrive && (section === 'acquisition' || section === 'rate') &&
              <TimeDriveSection fields={timeDrive} group={section} native={model === nativeScanModel}
                setFieldRef={setFieldRef} errors={fieldErrors} onChange={value => controller.setField('timeDrive', value)} />}

            {section === 'acquisition' && quant && <ScanningQuantAcquisition
              fields={fields} value={quant} plan={quantPlan} inputRef={setFieldRef} feedback={fieldFeedback} onChange={controller.setField}
              onSpeedChange={speedInput => controller.setField('scanningQuant', { ...quant, speedInput })} />}
            {section === 'quant' && calibration && <Stack spacing={1.5}>
              {quant && <ScanningQuantSection value={quant} range={quantRange}
                inputRef={setFieldRef} feedback={fieldFeedback}
                onChange={(key, raw) => controller.setField('scanningQuant', { ...quant, [key]: raw })} />}
              {discreteQuant && <WavelengthQuantSection value={discreteQuant} rows={fields.wavelengthRows ?? []}
                inputRef={setFieldRef} feedback={fieldFeedback} onChange={next => controller.setField('wavelengthQuant', next)} />}
              <CalibrationModel value={calibration} inputRef={setFieldRef} feedback={fieldFeedback}
                onChange={next => controller.setField('calibration', next)} />
            </Stack>}
            {section === 'calibration' && calibration && <MethodCalibrationSection value={calibration}
              inputRef={setFieldRef} feedback={fieldFeedback} onChange={next => controller.setField('calibration', next)}
              template={fields.sampleTemplate} units={concentrationUnit} preview={calibrationResult?.calibrationPreview} previewReady={!!currentCalibration}
              effective={calibrationResult?.effectiveSampleConcentrations ?? undefined} preserveEmptyResponseIds={preparedResponseCopyIds}
              explicitPreparedLevel={explicitPreparedLevel} />}
            {thermal && section === 'acquisition' && (
              <FormSection title="热变性 · 采集参数">
                <FormGrid>
                  <NumberInput label="波长 (nm)" required value={fields.thermalWavelengthInput ?? ''}
                    inputRef={setFieldRef(thermalWavelengthPath)} {...fieldFeedback(thermalWavelengthPath)}
                    onChange={value => controller.setField('thermalWavelengthInput', value)} />
                </FormGrid>
              </FormSection>
            )}

            {detail.configuration.methodType === 'ThermalDenaturation' && section === 'ramp' && (
              <MethodThermalRampSection rows={fields.thermalRows ?? []} storedStages={detail.configuration.ramp}
                onChange={rows => controller.setField('thermalRows', rows)} fieldErrors={fieldErrors}
                addRef={setFieldRef(thermalPath)}
                inputRef={(id, field) => setFieldRef(methodIssueAnchor({ path: thermalPath, target: { kind: 'ramp', id, field } }))} />
            )}

            {section === 'acquisition' && scan && (
              <Stack spacing={1.5}>
                <Box sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 1 }}>
                  <Typography component="h2" variant="h2">{methodType} · 采集参数</Typography>
                  <ScanEstimateStrip preview={scanPreview} multiple={multipleCycles} />
                </Box>

                <ScanCollectionCard title="1. 测量" meta={waveRange}>
                  <FormGrid>
                    <NumberInput label="起始波长 (nm)" required allowScientificNotation value={fields.startWavelengthInput}
                      inputRef={setFieldRef('startWavelengthNm')} {...fieldFeedback('startWavelengthNm')}
                      helperText={fieldErrors.startWavelengthNm ?? waveRange}
                      onChange={(value) => controller.setField('startWavelengthInput', value)} />
                    <NumberInput label="结束波长 (nm)" required allowScientificNotation value={fields.endWavelengthInput}
                      inputRef={setFieldRef('endWavelengthNm')} {...fieldFeedback('endWavelengthNm')}
                      helperText={fieldErrors.endWavelengthNm ?? (offline ? `${waveRange}，大于起始波长` : waveRange)}
                      onChange={(value) => controller.setField('endWavelengthInput', value)} />
                  </FormGrid>
                  <SearchSelect label="测量模式" required clearable={false} value={fields.measurementMode}
                    inputRef={setFieldRef('measurementMode')} {...fieldFeedback('measurementMode')}
                    options={options.map(({ value, label, enabled }) => ({
                      value, label, disabled: !enabled, disabledReason: enabled ? undefined : '暂不可用',
                    }))} onChange={(value) => { if (value !== null) controller.setField('measurementMode', value); }} />
                  {useEnergy && <Alert severity="info">{energyBaselineNotice}</Alert>}
                  {!offline && (fields.use100Baseline || fields.use0Baseline
                    || !capabilities.measurementModes.some(({ value }) => value === fields.measurementMode)) && (
                    <Typography variant="caption" color="text.secondary">当前光学配置可保存为草稿，但不支持发布执行。</Typography>
                  )}
                </ScanCollectionCard>

                <ScanCollectionCard title="2. 采集">
                  <Box sx={{ display: 'grid', alignItems: 'start', gap: 1.5,
                    gridTemplateColumns: 'repeat(auto-fit, minmax(min(100%, 9rem), 1fr))' }}>
                    <SearchSelect label="扫描速度 (nm/min)" required clearable={false} value={String(fields.scanSpeedCode)}
                      inputRef={setFieldRef(speedField)} {...fieldFeedback(speedField)}
                      options={speeds.map(({ code, label }) => ({ value: String(code), label }))}
                      onChange={(value) => { if (value !== null) controller.setField('scanSpeedCode', Number(value)); }} />
                    {intervals ? (
                      <SearchSelect label="采点间隔 (nm)" required clearable={false} value={fields.intervalInput}
                        inputRef={setFieldRef('intervalNm')} {...fieldFeedback('intervalNm')}
                        options={intervals.map((interval) => ({ value: String(interval), label: `${interval} nm` }))}
                        onChange={(value) => { if (value !== null) controller.setField('intervalInput', value); }} />
                    ) : (
                      <NumberInput label="采点间隔 (nm)" required allowScientificNotation value={fields.intervalInput}
                        inputRef={setFieldRef('intervalNm')} {...fieldFeedback('intervalNm')}
                        helperText={fieldErrors.intervalNm ?? (selectedSpeed ? `${selectedSpeed.minIntervalNm}–${selectedSpeed.maxIntervalNm} nm` : undefined)}
                        onChange={(value) => controller.setField('intervalInput', value)} />
                    )}
                    {slits.length === 1 ? <ReadOnlyField label="狭缝带宽 (nm)" value={slits[0].label} /> : (
                      <SearchSelect label="狭缝带宽 (nm)" required clearable={false} value={String(fields.slitBandwidthNm)}
                        inputRef={setFieldRef('slitBandwidthNm')} {...fieldFeedback('slitBandwidthNm')}
                        options={slits.map(({ bandwidthNm, label }) => ({ value: String(bandwidthNm), label }))}
                        onChange={(value) => { if (value !== null) controller.setField('slitBandwidthNm', Number(value)); }} />
                    )}
                  </Box>
                </ScanCollectionCard>

                <ScanCollectionCard title="3. 光源与灯切换" meta={dualLamp ? 'UV + 可见光' : fields.uvLampEnabled ? '仅 UV 灯' : lampIsActive ? '仅可见光灯' : '光源关闭'}>
                  <Box sx={{ px: 1, bgcolor: 'var(--wb-subtle)', border: '1px solid var(--wb-rule)', borderRadius: 'var(--wb-radius)' }}>
                    <FormGrid>
                      <FormField {...fieldFeedback('uvLampEnabled')}>
                        {(attributes) => <FormControlLabel label="UV 灯（氘灯）" control={
                          <Checkbox checked={fields.uvLampEnabled} slotProps={{ input: { ...attributes, ref: setFieldRef('uvLampEnabled') } }}
                            onChange={(_, checked) => controller.setField('uvLampEnabled', checked)} />
                        } />}
                      </FormField>
                      <FormField {...fieldFeedback('visibleLampEnabled')}>
                        {(attributes) => <FormControlLabel label="可见光灯（钨灯）" control={
                          <Checkbox checked={fields.visibleLampEnabled} slotProps={{ input: { ...attributes, ref: setFieldRef('visibleLampEnabled') } }}
                            onChange={(_, checked) => controller.setField('visibleLampEnabled', checked)} />
                        } />}
                      </FormField>
                    </FormGrid>
                  </Box>
                  <Box sx={{ maxWidth: 272 }}>
                    <LampSwitchInput label="灯切换波长 (nm)" value={fields.lampSwitchWavelengthInput} disabled={!dualLamp}
                      inputRef={setFieldRef('lampSwitchWavelengthNm')} error={dualLamp && Boolean(fieldErrors.lampSwitchWavelengthNm)}
                      helperText={dualLamp
                        ? fieldErrors.lampSwitchWavelengthNm ?? `${lampMin}–${lampMax} nm`
                        : lampIsActive ? '单灯模式下当前不生效' : '未启用光源，切换波长不生效'}
                      onChange={(value) => controller.setField('lampSwitchWavelengthInput', value)} />
                  </Box>
                </ScanCollectionCard>

                <ScanCollectionCard title="4. 扫描周期">
                  <ScanCycleSection fields={fields} preview={scanPreview} setField={controller.setField}
                    inputRef={setFieldRef} feedback={fieldFeedback} />
                </ScanCollectionCard>
              </Stack>
            )}

            {section === 'corrections' && (
              <Stack component="section" aria-label="基线校正设置" tabIndex={-1} ref={setFieldRef('corrections')} spacing={1.5}>
                <FormSection title="基线校正">
                  {scan ? <>
                    {useEnergy && <Alert severity="info">{energyBaselineNotice}</Alert>}
                    <FormGrid columns={1}>
                      {([{ field: 'use100Baseline', label: '100%T / 0A 基线' },
                        { field: 'use0Baseline', label: '0%T 暗基线' }] as const).map(({ field, label }) => (
                        <FormField key={field} {...fieldFeedback(field)}>
                          {(attributes) => <FormControlLabel label={label} disabled={useEnergy} control={
                            <Checkbox checked={fields[field] && !useEnergy}
                              slotProps={{ input: { ...attributes, ref: useEnergy ? undefined : setFieldRef(field) } }}
                              onChange={(_, checked) => controller.setField(field, checked)} />
                          } />}
                        </FormField>
                      ))}
                    </FormGrid>
                    {!offline && !useEnergy && (fields.use100Baseline || fields.use0Baseline) && (
                      <Typography variant="caption" color="text.secondary">可保存这两个草稿设置，但启用时不能发布执行。</Typography>
                    )}
                  </> : <Typography variant="body2" color="text.secondary">当前方法类型不支持编辑基线开关。</Typography>}
                  <Alert severity="info">校正资源尚未接入。暂不能选择基线来源、导入已有基线或设置有效期。</Alert>
                </FormSection>
              </Stack>
            )}

            {currentChain && <ProcessingChainSection
              key={currentChain.key}
              methodType={detail.configuration.methodType}
              chain={currentChain.key}
              label={currentChain.label}
              value={fields.processing}
              onChange={(value) => controller.setField('processing', value)}
              onEditFormula={(stepId) => controller.beginEquationText(currentChain.key, stepId)}
              editingFormulaStep={equationText?.chain === currentChain.key ? equationText.step.id : undefined}
              onFormulaSelectionLost={controller.invalidateEquationText}
              revision={detail.processingRevision}
              previewPorts={timeDrive || thermal ? undefined : previewPorts}
              timeAxisUnit={timeDrive ? timeDrive.durationDisplayUnit ?? 's' : undefined}
              scanOrdinate={scan ? scanOrdinate : undefined}
              scanPeakThresholdPairVersion={capabilities.scanPeakThresholdPairVersion}
              range={timeDrive ? (timeSchedule ? [0, timeSchedule.duration] : undefined) : !wavelengthProgram && !thermal && fields.startWavelengthInput.trim() && fields.endWavelengthInput.trim() &&
                Number.isFinite(Number(fields.startWavelengthInput)) && Number.isFinite(Number(fields.endWavelengthInput))
                ? [Math.min(Number(fields.startWavelengthInput), Number(fields.endWavelengthInput)),
                    Math.max(Number(fields.startWavelengthInput), Number(fields.endWavelengthInput))] : undefined}
              fieldErrors={fieldErrors}
              focusRef={setFieldRef(currentChain.key)}
              locate={locateIssue?.sectionId === currentChain.key ? locateIssue : undefined}
            />}
            </Box>}

            {section === 'accessories' && (
              <Stack tabIndex={-1} ref={setFieldRef('accessories')} spacing={2}>
                {accessoryOptions.length > 1 && <ToggleButtonGroup size="small" exclusive aria-label="附件配置"
                  value={selectedAccessory} onChange={(_, next: AccessoryPane | null) => { if (next) setAccessoryPane(next); }}
                  sx={{ flexWrap: 'wrap', alignSelf: 'start' }}>
                  {accessoryOptions.map(({ key, label, enabled }) =>
                    <ToggleButton key={key} value={key} aria-label={label} aria-description={enabled ? '已启用' : '未启用'}
                      sx={{ gap: 0.75 }}>
                      {label}
                      <Typography component="span" variant="caption" color={enabled ? 'primary.main' : 'text.secondary'}
                        aria-hidden="true">{enabled ? '已启用' : '未启用'}</Typography>
                    </ToggleButton>)}
                </ToggleButtonGroup>}
                <Box component="fieldset" disabled={archived} sx={{ border: 0, p: 0, m: 0, minWidth: 0 }}>
                  {!selectedAccessory && <Typography variant="body2" color="text.secondary">当前型号没有可配置的附件。</Typography>}
                  {selectedAccessory === 'holder' && <MethodAccessoriesSection accessories={fields.accessories} counts={cellCounts}
                    fieldErrors={fieldErrors} focusRef={setFieldRef}
                    onChange={(holder) => applyAccessories((current) => changeTemperatureHolder(current, holder, baseCellCounts))} />}
                  {selectedAccessory === 'sampler' && <MethodAutoSamplerSection capability={samplerCapability} value={legacyAutoSampler} raw={fields.samplerDraftInputs} exact={fields.autoSamplerDecimalText}
                    conflict={cellChanger?.enabled === true || (peltier?.enabled === true && peltier.kind === 'PTCK')}
                    fieldErrors={fieldErrors} focusRef={setFieldRef} onChange={updateAutoSampler} />}
                  {selectedAccessory === 'temperature' && temperature &&
                    <MethodPeltierSection capability={temperature} value={peltier} raw={fields.temperatureDraftInputs} exact={fields.temperatureDecimalInputs}
                      conflictsWithHolder={fields.accessories?.legacyAutoSampler?.enabled === true}
                      fieldErrors={fieldErrors} focusRef={setFieldRef}
                      onChange={(next, raw, accepted) => applyAccessories((current) => changePeltier(current, next, temperature, baseCellCounts), raw, accepted)} />}
                  {selectedAccessory === 'fluidics' && <MethodFluidicsSection capability={fluidicCapability} sipper={sipper} stirrer={stirrer} raw={fields.sipperDrafts} exact={fields.sipperDecimalText}
                    fieldErrors={fieldErrors} focusRef={setFieldRef}
                    onSipperChange={(value, raw, accepted) => applyFluidics({ sipper: value }, raw, accepted)}
                    onStirrerChange={(value) => applyFluidics({ stirrer: value })} />}
                </Box>
              </Stack>
            )}

            {section === 'output' && (
              <FormSection title="报告与归档">
                <Stack spacing={1}>
                  <Alert severity="info" role="status">
                    报告模板目录和交付服务尚未接入。报告模板版本、打印或导出频率、打印到数据库暂不可配置。
                  </Alert>
                  <Typography variant="body2" color="text.secondary">保存方法草稿不会生成或交付报告。</Typography>
                </Stack>
              </FormSection>
            )}

            {section === 'samples' && (
              <MethodSampleInfoSection active={visible} value={fields.sampleTemplate} methodType={detail.methodType ?? detail.configuration.methodType}
                registerPendingEdit={registerPendingEdit}
                onEditingChange={setSampleGridEditing}
                effectiveConcentrations={calibrationResult?.effectiveSampleConcentrations ?? undefined}
                inspectorDock={{ target: sampleInspectorTarget, selected: sampleDockTab === 'inspector',
                  open: () => setSampleDockTab('inspector') }}
                groupAppend={{ blockedReason: sampleAppendBlock, apply: (base, selected) => {
                  if (!visible || sampleAppendBlock) return;
                  controller.session.commitPendingEdit();
                  const current = controller.store.getState();
                  if (current.loadState !== 'ready' || current.busy !== null || current.editSeq !== state.editSeq
                      || current.fields.sampleTemplate !== base || current.formatTable || current.equationText
                      || current.conflictDialogOpen || current.fields.accessories?.linearCellChanger?.enabled
                      || current.fields.accessories?.legacyAutoSampler?.enabled) return;
                  const appended = appendOrdinarySampleMember(base, selected);
                  if (appended) controller.setField('sampleTemplate', appended.template);
                  return appended?.row;
                } }}
                resize={{ editSeq: state.editSeq, blockedReason: sampleResizeBlock, apply: (next, base, editSeq) => {
                  const current = controller.store.getState();
                  if (!visible || sampleResizeBlock || current.loadState !== 'ready' || current.busy !== null
                      || current.editSeq !== editSeq || current.fields.sampleTemplate !== base) return false;
                  controller.setField('sampleTemplate', next);
                  return true;
                } }}
                onOpenFormat={archived ? undefined : (columnId) => {
                  if (visible) controller.openFormatTable(columnId ? { columnId, editSeq: state.editSeq } : undefined);
                }}
                formatButtonRef={formatButtonRef}
                cellSlots={cellChanger?.enabled ? cellChanger.enabledSlots : undefined}
                sipper={activeSipperSettings}
                autoSampler={activeSamplerLayout}
                targetTemperature={routineTarget(peltier)}
                onChange={archived ? undefined : (template) => controller.setField('sampleTemplate', template)}
                fieldErrors={fieldErrors} locate={locateIssue?.sectionId === 'samples' ? locateIssue : undefined} />
            )}

            {section === 'history' && (
              <Stack spacing={1.5}>
                <Typography variant="h2">版本历史</Typography>

                {detail.revisions.length === 0 ? (
                  <Alert severity="info">
                    暂无已发布修订。
                  </Alert>
                ) : (
                  <Table
                    size="small"
                    aria-label="已发布版本列表"
                    sx={{ border: '1px solid var(--wb-rule)' }}
                  >
                    <TableHead>
                      <TableRow>
                        <TableCell>修订版本</TableCell>
                        <TableCell>来源草稿版本</TableCell>
                        <TableCell>发布时间</TableCell>
                        <TableCell align="right">操作</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {detail.revisions.map((rev) => (
                        <TableRow key={rev.revisionId} hover>
                          <TableCell sx={{ ...typography.code }}>
                            V{rev.revisionNumber}
                          </TableCell>
                          <TableCell sx={{ ...typography.code }}>
                            草稿 {rev.draftVersion}
                          </TableCell>
                          <TableCell>
                            {dateFormat.format(new Date(rev.publishedAtUtc))}
                          </TableCell>
                          <TableCell align="right">
                            <Button
                              size="small"
                              variant="outlined"
                              aria-label={`查看 V${rev.revisionNumber} 只读修订`}
                              onClick={() => onOpenRevision(rev)}
                            >
                              查看只读版本
                            </Button>
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                )}
              </Stack>
            )}
          </Stack>
        </Box>
        <MethodIssuesInspector issues={issues} onLocate={focusIssue}
          samples={section === 'samples'
            ? { tab: sampleDockTab, onTabChange: setSampleDockTab, inspectorRef: setSampleInspectorTarget } : undefined}
          preview={section === 'samples' ? (samplePreviewSelected ? renderSamplePreview() : undefined)
            : timeDrive && (section === 'acquisition' || section === 'rate')
            ? <TimeDriveSchedulePreview fields={timeDrive} native={model === nativeScanModel}
              onChange={section === 'rate' ? (value => controller.setField('timeDrive', value)) : undefined} />
            : section === 'acquisition' ? (wavelengthProgram ? <WavelengthProgramPreview rows={fields.wavelengthRows ?? []} />
              : scan ? <MethodScanPreviewCard preview={scanPreview} multiple={multipleCycles} />
              : renderScanningQuantPreview()) : undefined}
          canLocate={({ sectionId }) => stagedPreparedClone ? sectionId === 'general' : sectionId !== 'global'} />
      </Box>

      <Dialog
        open={confirmPublishOpen && Boolean(native)}
        onClose={() => { if (busy !== 'publish') setConfirmPublishOpen(false); }}
        fullWidth
        maxWidth="sm"
      >
        <DialogTitle>确认发布方法修订</DialogTitle>
        <DialogContent>
          <Stack spacing={1.5}>
            <Box
              sx={{
                p: 1.5,
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
                bgcolor: 'var(--wb-subtle)',
              }}
            >
              <Stack spacing={0.5}>
                <Typography variant="body2">
                  目标方法：{detail.name}（{detail.methodCode}）
                </Typography>
                <Typography variant="body2">
                  拟发布版本：V{nextRevisionNumber}（来源草稿版本 {detail.draftVersion}）
                </Typography>
                <Typography variant="body2" sx={{ ...typography.code }}>
                  波长：{native?.startWavelengthNm} → {native?.endWavelengthNm} nm · 间隔 {native?.intervalNm} nm
                </Typography>
                <Typography variant="body2" sx={{ ...typography.code }}>
                  速度：{selectedSpeed?.label ?? native?.scanSpeedCode} · 狭缝：{native?.slitBandwidthNm} nm · 模式：{capabilities.measurementModes.find((m) => m.value === native?.measurementMode)?.label ?? native?.measurementMode}
                </Typography>
                <Typography variant="body2">
                  光源：{native?.uvLampEnabled ? 'UV 开' : 'UV 关'} / {native?.visibleLampEnabled ? '可见光 开' : '可见光 关'}
                  {native?.uvLampEnabled && native?.visibleLampEnabled
                    ? ` · 切换波长 ${native?.lampSwitchWavelengthNm} nm`
                    : ' · 单灯模式下切换点不生效'}
                </Typography>
              </Stack>
            </Box>
            <Typography variant="body2" color="text.secondary">
              已发布修订不可修改。
            </Typography>
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button disabled={busy === 'publish'} onClick={() => setConfirmPublishOpen(false)}>
            取消
          </Button>
          <Button variant="contained" disabled={busy === 'publish'} onClick={() => void handleConfirmPublish()}>
            {busy === 'publish' ? '发布中…' : '确认发布'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={visible && Boolean(pendingSampler)} onClose={() => setPendingSampler(undefined)}
        fullWidth maxWidth="sm" aria-labelledby="method-autosampler-adjustment-title">
        <DialogTitle id="method-autosampler-adjustment-title">确认重新分配进样位置</DialogTitle>
        <DialogContent dividers>
          {pendingSampler && <Stack spacing={1}>
            {pendingSampler.editSeq !== state.editSeq && <Alert severity="warning">草稿已变化。取消后请重新选择配置并核对位置。</Alert>}
            <Typography variant="body2">
              {pendingSampler.next.model} · {pendingSampler.next.trayPositions} 位 · Autozero {pendingSampler.next.autozeroPosition}
              {' · '}{pendingSampler.next.flush ? '冲洗' : '归位'}
            </Typography>
            {pendingSampler.autozeroChange && <Typography variant="body2">Autozero：{pendingSampler.autozeroChange.join(' → ')}</Typography>}
            <Typography variant="body2">{pendingSampler.replacements.length
              ? `将调整 ${pendingSampler.replacements.length} 行已设置的位置。仍适用的值不会改变。` : '样品行位置不变。'}</Typography>
            <Box component="ul" sx={{ my: 0, pl: 3, overflowWrap: 'anywhere' }}>
              {pendingSampler.replacements.slice(0, 6).map(row => <li key={row.rowId}>
                {row.name}{row.position ? '：进样 ' + row.position.join(' → ') : ''}
                {row.returnPosition ? ' · 归位 ' + row.returnPosition.join(' → ') : ''}
              </li>)}
            </Box>
            {pendingSampler.replacements.length > 6 && <Typography variant="caption">另有 {pendingSampler.replacements.length - 6} 行。</Typography>}
          </Stack>}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setPendingSampler(undefined)}>取消</Button>
          <Button variant="contained" disabled={!pendingSampler || pendingSampler.editSeq !== state.editSeq}
            onClick={confirmSamplerChange}>应用配置和位置</Button>
        </DialogActions>
      </Dialog>
      {copyOpen && methodFolderApi && <SaveMethodCopyDialog api={methodFolderApi} detail={detail} open={visible}
        firstSaveDestination={unsaved ? firstSaveDestination : undefined}
        manualDormantCopy={!unsaved && isManualDormantConcentration(copySource.sampleTemplate)}
        includeManualDormantAnalyte={copySource.methodType === 'WavelengthQuant' && capabilities.quantManualDormantAnalyteSaveAsVersion === 1}
        includeManualDormantScanSample={copySource.methodType === 'ScanningQuant' && capabilities.quantManualDormantScanSampleSaveAsVersion === 1}
        includeManualDormantSampleOptics={copySource.methodType === 'WavelengthQuant' && capabilities.quantManualDormantSampleOpticsSaveAsVersion === 1}
        preparedSampleOnly={copyPreparation && !unsaved && !isCleanManualConcentration(copySource.sampleTemplate) &&
          !isManualDormantConcentration(copySource.sampleTemplate)}
        includePreparedCalibration={Boolean(preparedResponseCopyIds?.size)}
        includePreparedQuant={capabilities.quantPreparedQuantFieldsSaveAsVersion === 3}
        includePreparedComposition={capabilities.quantPreparedCompositionSaveAsVersion === 4}
        includePreparedStandardControl={capabilities.quantPreparedStandardControlSaveAsVersion === 5}
        includePreparedWorkingCopy={capabilities.quantPreparedWorkingCopySaveAsVersion === 6}
        includePreparedSampleDisplay={capabilities.quantPreparedSampleDisplayEditsVersion === 1}
        includePreparedSampleText={capabilities.quantPreparedSampleTextEditsVersion === 1}
        allowOmitCalibrationResponses={!unsaved && isQuant(copySource.methodType) &&
          !hasSamplePreparation(copySource.sampleTemplate) && !hasSamplePreparation(fields.sampleTemplate)}
        allowOmitScanBaselines={!unsaved && copySource.methodType === 'Scan' && (fields.use100Baseline || fields.use0Baseline)}
        retryOriginal={pendingCopyRecovery}
        workingName={fields.name} workingDescription={fields.description} busy={busy === 'saveAsNew'} error={state.actionError}
        onClose={() => setCopyOpen(false)} onSave={input => {
          if (unsaved) {
            if (controller.setFirstSaveDestination({ folderId: input.folderId, newFolder: input.newFolder })) setCopyOpen(false);
            return;
          }
          void controller.saveMethodCopy(input).then(created => {
            if (!created) return;
            setCopyOpen(false);
            void queryClient.invalidateQueries({ queryKey: methodFoldersKey });
            onOpenMethod?.({ methodId: created.methodId, name: created.name });
          });
        }} />}
      {equationText && <EquationTextDialog draft={equationText} active={visible}
        methodType={copySource.methodType}
        sampleColumns={projectSampleColumns(samplePasteColumns(fields.sampleTemplate ?? EMPTY_SAMPLE_TEMPLATE,
          isQuant(copySource.methodType), !isQuant(copySource.methodType) && copySource.methodType !== 'TimeDrive',
          cellChanger?.enabled ? cellChanger.enabledSlots : undefined, routineTarget(peltier), activeSamplerLayout, !!activeSipperSettings),
        fields.sampleTemplate?.display).map(({ id, title, custom, aliases }) => ({ id, title: custom ? title : aliases?.[0] ?? title }))}
        onEdit={(change) => controller.stageEquationText(equationText, change)}
        onFinish={(apply) => controller.finishEquationText(equationText, apply)} />}
      <MethodVersionConflictDialog
        open={visible && conflictDialogOpen}
        conflict={conflict}
        workingFields={fields}
        capabilities={capabilities}
        busy={busy}
        actionError={conflictActionError}
        onCancelAndKeep={handleCancelConflict}
        onConfirmReload={reviewedVersion => void handleConfirmReload(reviewedVersion)}
        copyUnavailable={copyPreparation || hasSamplePreparation(conflict?.serverDraft.configuration.sampleTemplate)
          ? samplePreparationCopyUnavailable : undefined}
        onSaveAsNewDraft={() => void handleSaveAsNewDraft()}
        onExited={handleConflictDialogExited}
      />
    </Box>
  );
}
