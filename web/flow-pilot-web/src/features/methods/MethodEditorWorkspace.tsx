import { isControlledMethod } from './methodLifecycle';
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { getActiveLocale } from '../../shared/i18n';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Divider from '@mui/material/Divider';
import IconButton from '@mui/material/IconButton';
import List from '@mui/material/List';
import ListItemButton from '@mui/material/ListItemButton';
import ListItemText from '@mui/material/ListItemText';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { Panel } from 'react-resizable-panels';
import {
  AlertTriangle,
  ArrowLeft,
  CheckCircle2,
  Lock,
  Play,
  Redo2,
  Save,
  SaveAll,
  ShieldCheck,
  Undo2,
  Unlock,
} from 'lucide-react';
import { useQueryClient } from '@tanstack/react-query';
import { useStore } from 'zustand';
import { spacing, typography } from '../../shared/tokens/designTokens';
import { FormCardGrid, FormInput, FormSectionCard } from '../../shared/ui/form';
import { PanelToggle, ResizeGroup, ResizeHandle, useWorkspacePanels } from '../../shared/ui/layout/ResizePanels';
import { saveDocumentSession } from '../../workbench/sessions/useDocumentSessions';
import { ApiError, TransportError } from '../../infrastructure/http/apiError';
import type { components } from '../../infrastructure/http/generated/schema';
import type { AutoZeroInstrumentRequest, AutoZeroInstrumentResponse } from '../instruments/instrumentApi';
import type { MethodApiClient, MethodLifecycleEvent, WavelengthScanMethodRevisionSummary } from './methodApi';
import { MethodESignDialog, type MethodESignRequest } from './MethodESignDialog';
import { MethodSectionPreview } from './MethodSectionPreview';
import { MethodStatusBadge } from './MethodStatusBadge';
import { methodFoldersKey } from './methodFolderUi';
import { SaveMethodCopyDialog } from './SaveMethodCopyDialog';
import { currentCalibrationSnapshot, getMethodDraftIssues, isMethodDirty, isStagedPreparedClone, isUnsavedMethod, nativeScanModel, ordinaryPreparedSaveAsUnavailableReason, type MethodEditorController, type MethodFormFields } from './methodEditorStore';
import { MethodIssuesInspector, methodIssueAnchor, resolveMethodIssueTarget, type MethodEditorIssue, type SampleDockTab } from './MethodIssuesInspector';
import { methodsListKey } from './MethodLibraryWorkspace';
import { methodTypeLabel } from './methodTypes';
import { assignSampleCells, type MethodAccessories } from './methodAccessories';
import { changePeltier, changeTemperatureHolder, routineTarget, type TemperatureDraftInputs } from './methodTemperature';
import { changeSamplerRows, samplerLayout, type AutoSampler, type SamplerDraftInputs } from './methodAutoSampler';
import { activeSipper, type SipperDrafts } from './methodFluidics';
import { MethodAccessoriesWorkspace, type AccessoryPane } from './MethodAccessoriesWorkspace';
import { MethodCorrectionsSection, MethodOutputOptionsSection } from './MethodSecondarySections';
import { MethodSampleInfoSection } from './MethodSampleInfoSection';
import { MethodSampleDisplayWorkspace } from './MethodSampleDisplayWorkspace';
import { canGrowPreparedSampleGroups, EMPTY_SAMPLE_TEMPLATE, hasSamplePreparation, isCleanManualConcentration, isManualDormantConcentration, isMultiSampleTemplate, isQuant, manualSampleResizeUnavailable, SAMPLE_PATH, samplePreparationCopyUnavailable, supportsDilutionPreparation, usesPreparedConcentration } from './methodSampleTemplate';
import { WavelengthProgramPreview, WavelengthProgramSection, WavelengthQuantPreview, type WavelengthBatchDraft } from './WavelengthProgramSection';
import { wavelengthPath } from './wavelengthProgram';
import { TimeDriveSection } from './TimeDriveSection';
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

import { ScanDataCollectionSection } from './ScanDataCollectionSection';
import { ScanSpectrumPreview } from './ScanSpectrumPreview';
import { cyclePaths, parseCycleDraft } from './scanCycleDraft';
import { compareNumberDrafts } from '../../shared/ui/inputs/numberDraft';
import { ScanningQuantAcquisition, ScanningQuantAcquisitionPreview, ScanningQuantSection, ScanningQuantSignalPreview } from './ScanningQuantSection';
import { estimateScanningQuantAcquisition, legacyAnalyticalPath, quantPaths } from './scanningQuantDraft';
import { analyticalIdPath, defaultWavelengthQuantSettings, referencedWavelengthIds } from './wavelengthQuantDraft';
import { WavelengthQuantSection } from './WavelengthQuantSection';
import { calibrationFields, calibrationSection, needsPreparedResponseProjection } from './calibrationDraft';
import { CalibrationModel, MethodCalibrationSection } from './MethodCalibrationSection';

type EditorSection = 'general' | 'acquisition' | 'ramp' | 'rate' | 'quant' | 'calibration' | 'samples' | 'accessories' | 'corrections' | 'output' | 'history' | ChainKey;

const paneMin = { sections: 175, editor: 390, dock: 260 };

function accessoryPaneForIssue(path: string): AccessoryPane | undefined {
  const part = /^configuration\.accessories\.([^.[\]]+)/u.exec(path)?.[1];
  if (part === 'linearCellChanger') return 'cellChanger';
  if (part === 'legacyAutoSampler') return 'autoSampler';
  if (part === 'peltier') return 'peltier';
  if (part === 'sipper') return 'sipper';
  if (part === 'stirrer') return 'stirrer';
}


interface PendingSamplerChange {
  editSeq: number;
  patch: Partial<MethodFormFields>;
  replacements: ReturnType<typeof changeSamplerRows>['replacements'];
  next: AutoSampler;
  autozeroChange?: [number, number];
}

const formatEditorDate = (value: string) =>
  new Intl.DateTimeFormat(getActiveLocale(), { dateStyle: 'short', timeStyle: 'medium' }).format(new Date(value));

const acquisitionFields = new Set([
  ...timeFields.map(timePath), timePath('durationDisplayUnit'),
  'startWavelengthNm', 'endWavelengthNm', 'intervalNm', 'scanSpeedCode', 'speedNmPerMin',
  'measurementMode', 'slitBandwidthNm', 'uvLampEnabled', 'visibleLampEnabled',
  'lampSwitchWavelengthNm', ...Object.values(cyclePaths),
]);

function fieldSection(field: string): EditorSection | 'global' {
  if (
    field === 'use100Baseline' ||
    field === 'use0Baseline' ||
    field === 'configuration.baselineCorrection' ||
    field.startsWith('configuration.baselineCorrection.')
  ) return 'corrections';
  if (field === 'configuration.outputOptions' || field.startsWith('configuration.outputOptions.')) return 'output';
  if (field === 'configuration.optics' || field.startsWith('configuration.optics.')) return 'acquisition';
  if (field === 'configuration.cycles' || field.startsWith('configuration.cycles.')) return 'acquisition';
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
  instrumentId?: string;
  visible?: boolean;
  editorFocusRequest?: number;
  onOpenRevision: (revision: WavelengthScanMethodRevisionSummary) => void;
  onOpenMethod?: (method: { methodId: string; name: string }) => void;
  onBackToLibrary?: () => void;
  onAutoZero?: (request: AutoZeroInstrumentRequest) => Promise<AutoZeroInstrumentResponse>;
  onStartAcquisition?: (
    payload: components['schemas']['StartAcquisitionHttpRequest'],
  ) => Promise<Pick<components['schemas']['AcquisitionRecord'], 'acquisitionId'>>;
  methodFolderApi?: Pick<MethodApiClient, 'listFolders' | 'getMethod'> & Partial<Pick<MethodApiClient, 'listLifecycleEvents' | 'editRevision' | 'discardDraft'>>;
  onRestartClone?: () => void;
}

export function MethodEditorWorkspace({
  previewPorts,
  controller,
  instrumentReadiness,
  instrumentId,
  visible = true,
  editorFocusRequest,
  onOpenRevision,
  onOpenMethod,
  onBackToLibrary,
  onAutoZero,
  onStartAcquisition,
  methodFolderApi,
  onRestartClone,
}: MethodEditorWorkspaceProps) {
  const { t } = useTranslation('methods');
  const { t: tCommon } = useTranslation('common');
  const queryClient = useQueryClient();
  const state = useStore(controller.store);
  const { registerPendingEdit } = controller;
  const [requestedSection, setSection] = useState<EditorSection>('general');
  const stagedPreparedClone = isStagedPreparedClone(state.detail);
  const section = stagedPreparedClone ? 'general' : requestedSection;
  const [accessoryPane, setAccessoryPane] = useState<AccessoryPane>();
  const [dockTab, setDockTab] = useState<SampleDockTab>('preview');
  const [rightDockOpen, setRightDockOpen] = useState(true);
  const [sampleInspectorTarget, setSampleInspectorTarget] = useState<HTMLDivElement | null>(null);
  const [processingPreviewTarget, setProcessingPreviewTarget] = useState<HTMLDivElement | null>(null);
  const [sampleGridEditing, setSampleGridEditing] = useState(false);
  const [wavelengthBatch, setWavelengthBatch] = useState<WavelengthBatchDraft>({ input: '', error: '', notice: '' });
  const [entityLocate, setEntityLocate] = useState<{ issue: MethodEditorIssue; editSeq: number }>();
  const [copyOpen, setCopyOpen] = useState(false);
  const { firstSaveRecovery, firstSaveDestination } = state;
  const [pendingSampler, setPendingSampler] = useState<PendingSamplerChange>();
  const [draftChange, setDraftChange] = useState<{ revision?: WavelengthScanMethodRevisionSummary; version: number }>();
  const [changingDraft, setChangingDraft] = useState(false);
  const [draftChangeError, setDraftChangeError] = useState('');
  const [confirmPublishOpen, setConfirmPublishOpen] = useState(false);
  const [eSignRequest, setESignRequest] = useState<MethodESignRequest | null>(null);
  const [autoZeroBusy, setAutoZeroBusy] = useState(false);
  const [startBusy, setStartBusy] = useState(false);
  const [commandAlert, setCommandAlert] = useState<{ severity: 'error' | 'warning' | 'info' | 'success'; message: string } | null>(null);
  const [lifecycleEvents, setLifecycleEvents] = useState<MethodLifecycleEvent[] | null>(null);
  const [lifecycleEventsError, setLifecycleEventsError] = useState('');
  const panels = useWorkspacePanels('editor', rightDockOpen, !state.formatTable);
  const autoZeroRequestRef = useRef(0);
  const activeInstrumentRef = useRef(instrumentId);
  const activeMethodIdRef = useRef(state.methodId);
  const mountedRef = useRef(true);
  activeInstrumentRef.current = instrumentId;
  activeMethodIdRef.current = state.methodId;
  useEffect(() => {
    mountedRef.current = true;
    return () => { mountedRef.current = false; };
  }, []);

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
    if (!visible || section !== 'history' || !state.detail?.methodId || !methodFolderApi?.listLifecycleEvents) return;
    let disposed = false;
    setLifecycleEventsError('');
    void methodFolderApi.listLifecycleEvents(state.detail.methodId)
      .then((events) => { if (!disposed) setLifecycleEvents(events); })
      .catch((error: unknown) => {
        if (!disposed) {
          setLifecycleEventsError(error instanceof ApiError ? error.message : t('lifecycle.failed'));
        }
      });
    return () => { disposed = true; };
  }, [visible, section, state.detail?.methodId, state.detail?.methodVersion, state.detail?.lifecycleStatus, methodFolderApi, t]);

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
    if (!visible || !methodFolderApi || copyOpen || confirmPublishOpen || pendingSampler || eSignRequest ||
      current.conflictDialogOpen || current.formatTable || current.equationText || current.busy !== null ||
      current.loadState !== 'ready' || !current.detail || !current.capabilities || current.detail.archivedAtUtc ||
      isUnsavedMethod(current.detail)) return;
    controller.session.commitPendingEdit();
    if (!controller.hasPendingPreparedSampleCopy() && !controller.hasPendingOrdinaryCopyOptions() &&
        ordinaryPreparedSaveAsUnavailableReason(controller.store.getState())) return;
    setCopyOpen(true);
  }, [controller, copyOpen, confirmPublishOpen, eSignRequest, methodFolderApi, pendingSampler, visible]);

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

  const startAcquisitionRef = useRef<() => void>(() => undefined);
  useEffect(() => {
    if (!visible) return;
    function handleKeyDown(event: KeyboardEvent) {
      if (event.key !== 'F5' || event.defaultPrevented || event.isComposing || event.altKey || event.ctrlKey || event.metaKey) return;
      const target = event.target instanceof Element ? event.target : document.activeElement;
      if (target?.closest('[role="dialog"], [role="alertdialog"]')) return;
      if (eSignRequest || copyOpen || confirmPublishOpen || pendingSampler || state.conflictDialogOpen || state.formatTable || state.equationText) {
        event.preventDefault();
        return;
      }
      event.preventDefault();
      event.stopPropagation();
      startAcquisitionRef.current();
    }
    window.addEventListener('keydown', handleKeyDown, true);
    return () => window.removeEventListener('keydown', handleKeyDown, true);
  }, [visible, eSignRequest, copyOpen, confirmPublishOpen, pendingSampler, state.conflictDialogOpen, state.formatTable, state.equationText]);

  if (state.loadState === 'idle' || state.loadState === 'loading') {
    return (
      <Box sx={{ p: 'var(--wb-workspace-inset)' }}>
        <Typography role="status" color="text.secondary">
          {t('editor.loading')}
        </Typography>
      </Box>
    );
  }

  if (state.loadState === 'error' || !state.detail || !state.capabilities) {
    return (
      <Stack spacing={1.5} sx={{ p: 'var(--wb-workspace-inset)', alignItems: 'flex-start' }}>
        <Alert severity="error">{state.loadError || t('editor.loadErrorFallback')}</Alert>
        <Button variant="outlined" onClick={() => void controller.load(true)}>
          {t('editor.reload')}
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
  const readOnly = archived || isControlledMethod(detail);
  const editableSectionActive = section !== 'history' && section !== 'samples' && section !== 'accessories';
  const sampleEditPending = visible && section === 'samples' && sampleGridEditing;
  const unsaved = isUnsavedMethod(detail);
  const multipleCycles = parseCycleDraft(fields).multiple;
  const methodType = methodTypeLabel(detail.methodType);
  const chains = processingSections(detail.configuration.methodType);
  const scan = detail.configuration.methodType === 'Scan';
  const quant = detail.configuration.methodType === 'ScanningQuant' ? fields.scanningQuant : undefined;
  const samplePreviewSelected = visible && section === 'samples' && dockTab === 'preview';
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
    { key: 'quant' as const, label: t('editor.quant') },
    { key: 'calibration' as const, label: t('editor.calibration') },
    ...chains.filter(({ key }) => key === 'postProcessChain'),
  ] : detail.configuration.methodType === 'TimeDrive' ? [
    ...chains.filter(({ key }) => key === 'preProcessChain'),
    { key: 'rate' as const, label: t('editor.rate') },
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
  function issueDescription(section: EditorSection) {
    const count = sectionIssueCount(section);
    return count ? t('editor.issueCountAria', { count }) : undefined;
  }
  const errorCount = issues.filter(({ severity }) => severity === 'error').length;
  const locateIssue = entityLocate?.editSeq === state.editSeq ? entityLocate.issue : undefined;
  const processingExecutionUnavailable = hasActiveProcessing(fields.processing);
  const latestPublishedRevNumber = detail.latestPublishedRevision?.revisionNumber ?? null;
  const prevUndoFields = undoStack.at(-1);
  const adjustedInterval = prevUndoFields && prevUndoFields.scanSpeedCode !== fields.scanSpeedCode && prevUndoFields.intervalInput !== fields.intervalInput
    ? { from: prevUndoFields.intervalInput, to: fields.intervalInput }
    : null;
  const scanOrdinate = fields.measurementMode === 'Absorbance' ? 'A'
    : fields.measurementMode === 'PercentTransmittance' ? '%T' : undefined;
  const model = detail.configuration.instrumentModel;
  const wavelengthProgram = detail.configuration.methodType === 'WavelengthProgram' || detail.configuration.methodType === 'WavelengthQuant';
  const timeDrive = fields.timeDrive;
  const timeSchedule = timeDrive && readTimeSchedule(timeDrive, model === nativeScanModel);
  const thermal = detail.configuration.methodType === 'ThermalDenaturation';
  const native = detail.configuration.methodType === 'Scan' ? detail.configuration.acquisition : undefined;
  const speeds = referenceProfile
    ? referenceProfile.speeds.map((speed) => ({
        ...speed, code: speed.speedNmPerMin, label: `${speed.speedNmPerMin} nm/min`,
      }))
    : capabilities.speeds;
  const selectedSpeed = speeds.find((speed) => speed.code === fields.scanSpeedCode);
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
  const availableAccessories: AccessoryPane[] = [];
  if (samplerCapability || legacyAutoSampler) availableAccessories.push('autoSampler');
  if (baseCellCounts.length || cellChanger) availableAccessories.push('cellChanger');
  if (temperature) availableAccessories.push('peltier');
  if (fluidicCapability?.sipperAvailable || sipper) availableAccessories.push('sipper');
  if (fluidicCapability?.stirrerSpeeds?.length || stirrer) availableAccessories.push('stirrer');
  const accessoryEnabledMap: Record<AccessoryPane, boolean> = {
    cellChanger: cellChanger?.enabled === true,
    autoSampler: legacyAutoSampler?.enabled === true,
    peltier: peltier?.enabled === true,
    sipper: sipper?.enabled === true,
    stirrer: stirrer?.enabled === true,
  };
  const selectedAccessory = (accessoryPane && availableAccessories.includes(accessoryPane) ? accessoryPane : undefined) ??
    availableAccessories.find((item) => accessoryEnabledMap[item]) ??
    availableAccessories[0];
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
  const preparedResizeAllowed = canGrowPreparedSampleGroups(fields.sampleTemplate, detail.configuration.methodType)
    && (fields.sampleTemplate?.preparationMode !== 'Concentration' ||
      Object.values(fields.accessories ?? {}).every(value => value == null));
  const sampleResizeBlock = preparationPresent && !preparedResizeAllowed
    ? fields.sampleTemplate?.preparationMode === 'Concentration' ? manualSampleResizeUnavailable : t('editor.sampleResizeBlocked.preparation')
    : busy !== null ? t('editor.sampleResizeBlocked.busy')
    : invalidResizeHolder || invalidResizeSampler ? t('editor.sampleResizeBlocked.invalidAccessory') : undefined;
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
  const alreadyPublishedUnchanged = !dirty && !detail.hasUnpublishedChanges && latestPublishedRevNumber !== null;
  const startDraftRestriction = sipper?.enabled || stirrer?.enabled
    ? t('editor.publishDisabled.fluidics')
    : accessoryExecutionUnavailable
      ? t('editor.publishDisabled.accessories')
      : multipleCycles
        ? t('editor.publishDisabled.multipleCycles')
        : processingHasPeakThresholdPair(fields.processing)
          ? t('editor.publishDisabled.peakThresholdPair')
          : processingExecutionUnavailable
            ? t('editor.publishDisabled.processingActive')
            : '';
  const publishDisabledReason = archived
    ? t('editor.publishDisabled.archived')
    : dirty
      ? t('editor.publishDisabled.dirty')
      : alreadyPublishedUnchanged
        ? t('editor.publishDisabled.alreadyPublished', { version: latestPublishedRevNumber })
        : '';

  const thermalRows = fields.wavelengthRows ?? (fields.thermalWavelengthInput !== undefined
    ? [{ id: '00000000-0000-0000-0000-000000000001', input: fields.thermalWavelengthInput }]
    : []);

  function renderScanningQuantPreview(showChart = false) {
    const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
    const lampSwitch = dualLamp && fields.lampSwitchWavelengthInput.trim()
      ? Number(fields.lampSwitchWavelengthInput)
      : null;
    return quant && (
      <ScanningQuantAcquisitionPreview
        plan={quantPlan}
        analyte={fieldFeedback(quantPaths.componentName).error ? '' : quant.componentName.trim()}
        concentrationUnit={fieldFeedback(quantPaths.concentrationUnit).error ? undefined : quant.concentrationUnit}
        measurementMode={fields.measurementMode}
        slitBandwidthNm={fields.slitBandwidthNm}
        intervalInput={fields.intervalInput}
        uvLampEnabled={fields.uvLampEnabled}
        visibleLampEnabled={fields.visibleLampEnabled}
        lampSwitchWavelengthNm={lampSwitch !== null && Number.isFinite(lampSwitch) ? lampSwitch : null}
        showChart={showChart}
      />
    );
  }

  // Sample Preview uses MethodSectionPreview (Sequence summary) for all 6 method types, matching spectrum-uv.
  function renderSamplePreview() {
    return undefined;
  }

  function pulseElement(el: HTMLElement | null | undefined) {
    if (!el) return;
    el.focus?.();
    el.scrollIntoView?.({ behavior: 'smooth', block: 'center' });
    el.classList.add('pulse-error');
    window.setTimeout(() => el.classList.remove('pulse-error'), 1700);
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
        const opened = !readOnly && visible && controller.openFormatTable(
          issue.target.kind === 'displayColumn' ? { columnId: issue.target.id, editSeq: state.editSeq } : undefined,
        );
        if (!opened) {
          setDockTab('inspector');
          setEntityLocate({ issue: { ...issue }, editSeq: state.editSeq });
        }
        setSection(nextSection);
        return;
      }
      setDockTab('inspector');
      // A repeated click on the same Issue is a new focus request.
      setEntityLocate({ issue: { ...issue }, editSeq: state.editSeq });
      setSection(nextSection);
    } else if (nextSection === 'preProcessChain' || nextSection === 'postProcessChain') {
      setEntityLocate({ issue, editSeq: state.editSeq });
      setSection(nextSection);
    } else if (nextSection === 'accessories') {
      const targetAccessory = accessoryPaneForIssue(issue.path);
      if (targetAccessory && availableAccessories.includes(targetAccessory) &&
          (section !== nextSection || targetAccessory !== selectedAccessory)) {
        pendingFieldFocus.current = { anchor: field, editSeq: state.editSeq };
        setAccessoryPane(targetAccessory);
        setSection(nextSection);
      } else if (section === nextSection) {
        pulseElement(fieldRefs.current[field] ?? fieldRefs.current[nextSection]);
      } else {
        pendingFieldFocus.current = { anchor: field, editSeq: state.editSeq };
        setSection(nextSection);
      }
    } else if (nextSection === section) {
      pulseElement(fieldRefs.current[field] ?? fieldRefs.current[nextSection]);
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

  async function applyDraftChange() {
    if (!draftChange || changingDraft || readOnly || dirty || busy || !detail.libraryVersion ||
      detail.libraryVersion !== draftChange.version) return;
    setChangingDraft(true);
    try {
      const expectedLibraryVersion = draftChange.version;
      if (draftChange.revision && methodFolderApi?.editRevision) {
        await methodFolderApi.editRevision(detail.methodId, {
          expectedLibraryVersion, revisionId: draftChange.revision.revisionId,
          replaceDraftVersion: detail.hasUnpublishedChanges ? detail.draftVersion : null,
        });
      } else if (!draftChange.revision && methodFolderApi?.discardDraft) {
        await methodFolderApi.discardDraft(detail.methodId, { expectedLibraryVersion, expectedDraftVersion: detail.draftVersion });
      } else return;
      await controller.load(true);
      void queryClient.invalidateQueries({ queryKey: methodsListKey });
      setDraftChange(undefined);
    } catch (error) {
      setDraftChangeError(error instanceof Error ? error.message : t('editor.reload'));
    } finally {
      setChangingDraft(false);
    }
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

  const lifecycleStatus = detail.lifecycleStatus ?? 'draft';
  const methodVersion = detail.methodVersion ?? 1;
  const instrumentReady = Boolean(
    instrumentReadiness.serverReachable &&
    instrumentReadiness.canAcceptNewWork &&
    instrumentReadiness.canExecuteNewScan,
  );
  const instrumentSummary = !instrumentReadiness.serverReachable
    ? t('editor.serverDisconnected')
    : !instrumentReadiness.linkState
      ? t('editor.readinessUnknown')
      : instrumentReady
        ? t('editor.readinessReady', { state: instrumentReadiness.linkState })
        : t('editor.readinessBlocked', { state: instrumentReadiness.linkState });

  const autoZeroBlockReason = !onAutoZero
    ? t('workbench.blocks.autoZeroUnavailable')
    : autoZeroBusy
      ? t('workbench.blocks.autoZeroInProgress')
      : !instrumentReadiness.serverReachable || !instrumentReadiness.linkState
        ? t('workbench.blocks.connectForAutoZero')
        : !instrumentReady
          ? t('workbench.blocks.instrumentBlocked', { state: instrumentReadiness.linkState })
          : null;

  const multiSampleUnsupported = isMultiSampleTemplate(fields.sampleTemplate);
  const startAcquisitionBlockReason = !onStartAcquisition
    ? t('workbench.blocks.acquisitionUnavailable')
    : !detail.acquisitionType
      ? t('workbench.blocks.offlineOnly')
      : unsaved
        ? t('workbench.blocks.unsavedMethod')
        : dirty
          ? t('workbench.blocks.saveBeforeStart')
          : multiSampleUnsupported
            ? t('run.multiSampleNotSupported')
            : startDraftRestriction
              ? startDraftRestriction
              : !instrumentReady
                ? instrumentSummary
                : null;

  const openLifecycleDialog = (action: MethodESignRequest['action']) => {
    if (action === 'lock' && (dirty || unsaved)) {
      setCommandAlert({ severity: 'warning', message: t('workbench.es.saveBeforeLock') });
      return;
    }
    setCommandAlert(null);
    const nextVersion = action === 'unlock' ? methodVersion + 1 : methodVersion;
    const labelMap = {
      lock: t('workbench.es.lockAction'),
      unlock: t('workbench.es.unlockAction'),
      review: t('workbench.es.reviewAction'),
      approve: t('workbench.es.approveAction'),
    } as const;
    const descMap = {
      lock: t('workbench.es.lockDesc', { name: detail.name, version: methodVersion }),
      unlock: t('workbench.es.unlockDesc', { name: detail.name, version: nextVersion }),
      review: t('workbench.es.reviewDesc', { name: detail.name, version: methodVersion }),
      approve: t('workbench.es.approveDesc', { name: detail.name, version: methodVersion }),
    } as const;
    setESignRequest({
      action,
      actionLabel: labelMap[action],
      description: descMap[action],
      methodName: detail.name,
      methodVersion,
    });
  };

  async function handleAutoZero() {
    if (!onAutoZero || autoZeroBlockReason) return;
    const idempotencyKey = crypto.randomUUID();
    const targetInstrumentId = instrumentId;
    const targetMethodId = state.methodId;
    const requestToken = ++autoZeroRequestRef.current;
    const isStale = () =>
      !mountedRef.current ||
      requestToken !== autoZeroRequestRef.current ||
      targetInstrumentId !== activeInstrumentRef.current ||
      targetMethodId !== activeMethodIdRef.current;
    setAutoZeroBusy(true);
    setCommandAlert(null);
    try {
      const response = await onAutoZero({
        ...(targetInstrumentId ? { instrumentId: targetInstrumentId } : {}),
        mode: 'Percent100',
        idempotencyKey,
      });
      const opRef = response.operationId ?? idempotencyKey;
      if (isStale()) {
        if (mountedRef.current) {
          setCommandAlert({
            severity: 'info',
            message: t('autoZero.staleResponse', { operationId: opRef }),
          });
        }
        return;
      }
      if (response.status === 'Unknown' || response.executionState === 'Unknown') {
        setCommandAlert({
          severity: 'error',
          message: response.operationId
            ? t('autoZero.unknownWarning', { operationId: response.operationId })
            : t('autoZero.unknownNoIdWarning', { idempotencyKey }),
        });
      } else if (response.status === 'Completed') {
        setCommandAlert({
          severity: 'success',
          message: t('autoZero.completed', { operationId: opRef }),
        });
      } else if (response.status === 'IdempotentReplay') {
        setCommandAlert({
          severity: 'info',
          message: t('autoZero.replay', { operationId: opRef }),
        });
      } else if (response.executionState === 'InFlight' || response.executionState === 'PreInvokeJournaled') {
        setCommandAlert({
          severity: 'info',
          message: t('autoZero.pending', {
            state: response.executionState,
            operationId: opRef,
          }),
        });
      } else {
        setCommandAlert({
          severity: 'error',
          message: t('autoZero.failed', { detail: `${response.detail || response.status} (operation ${opRef})` }),
        });
      }
    } catch (error) {
      if (isStale()) {
        if (mountedRef.current) {
          setCommandAlert({
            severity: 'info',
            message: t('autoZero.staleResponse', { operationId: idempotencyKey }),
          });
        }
        return;
      }
      if (error instanceof TransportError && (error.kind === 'timeout' || error.kind === 'network')) {
        // NEVER auto-retry an uncertain physical command.
        setCommandAlert({
          severity: 'error',
          message: t('autoZero.unknownNoIdWarning', { idempotencyKey }),
        });
      } else {
        setCommandAlert({
          severity: 'error',
          message: t('autoZero.failed', {
            detail: `${error instanceof ApiError ? error.message : String(error)} (key ${idempotencyKey})`,
          }),
        });
      }
    } finally {
      if (mountedRef.current && requestToken === autoZeroRequestRef.current) {
        setAutoZeroBusy(false);
      }
    }
  }

  async function handleStartAcquisition() {
    if (!onStartAcquisition || startBusy || busy !== null) return;
    if (dirty || unsaved) {
      setCommandAlert({
        severity: 'warning',
        message: t(unsaved ? 'workbench.blocks.unsavedMethod' : 'workbench.blocks.saveBeforeStart'),
      });
      return;
    }
    if (errorCount > 0) {
      setRightDockOpen(true);
      setDockTab('issues');
      return;
    }
    if (startAcquisitionBlockReason) {
      setCommandAlert({ severity: 'warning', message: startAcquisitionBlockReason });
      return;
    }

    setStartBusy(true);
    setCommandAlert(null);
    try {
      let revision = !detail.hasUnpublishedChanges && detail.latestPublishedRevision
        ? detail.latestPublishedRevision
        : null;
      if (!revision) {
        setCommandAlert({ severity: 'info', message: t('run.publishRequired') });
        const published = await controller.publish();
        if (!published) {
          setRightDockOpen(true);
          setDockTab('issues');
          setCommandAlert(null);
          return;
        }
        revision = published;
        void queryClient.invalidateQueries({ queryKey: methodsListKey });
      }

      const params = revision.parameters;
      if (!params || revision.acquisitionType !== 'MpWavelengthScan') {
        setCommandAlert({ severity: 'error', message: t('editor.offlineExecutionMessage') });
        return;
      }
      const record = await onStartAcquisition({
        methodRevisionId: revision.revisionId,
        startWavelengthNm: params.startWavelengthNm,
        endWavelengthNm: params.endWavelengthNm,
        intervalNm: params.intervalNm,
        scanSpeedCode: params.scanSpeedCode,
        ...(instrumentId ? { instrumentId } : {}),
        idempotencyKey: crypto.randomUUID(),
      });
      setCommandAlert({
        severity: 'success',
        message: t('run.started', { acquisitionId: record.acquisitionId }),
      });
    } catch (error) {
      if (error instanceof ApiError && error.code === 'MultiSampleAcquisitionNotSupported') {
        setCommandAlert({
          severity: 'error',
          message: t('run.multiSampleServerRejected', { code: error.code, message: error.message }),
        });
      } else {
        setCommandAlert({
          severity: 'error',
          message: t('run.failed', {
            message: error instanceof ApiError ? error.message : String(error),
          }),
        });
      }
    } finally {
      setStartBusy(false);
    }
  }

  startAcquisitionRef.current = () => {
    void handleStartAcquisition();
  };

  const enabledAccessoryCount = [
    cellChanger?.enabled,
    legacyAutoSampler?.enabled,
    peltier?.enabled,
    sipper?.enabled,
    stirrer?.enabled,
  ].filter(Boolean).length;
  const sampleRowCount = fields.sampleTemplate?.rows.length ?? 0;

  const navGroups: Array<{
    id: string;
    title: string;
    items: Array<{ id: EditorSection; label: string; badge?: number; onSelect?: () => void }>;
  }> = [
    {
      id: 'method',
      title: t('workbench.navGroups.method'),
      items: [{ id: 'general', label: t('editor.general') }],
    },
    {
      id: 'samples',
      title: t('workbench.navGroups.samplesAndSequence'),
      items: [
        {
          id: 'samples',
          label: t('editor.samples'),
          badge: sampleRowCount,
          onSelect: () => {
            setEntityLocate(undefined);
            if (section !== 'samples') setDockTab('preview');
            setSection('samples');
          },
        },
      ],
    },
    {
      id: 'acquisition',
      title: t('workbench.navGroups.instrumentAndAcquisition'),
      items: [
        { id: 'acquisition', label: t('editor.acquisition') },
        ...(thermal ? [{ id: 'ramp' as const, label: t('editor.ramp') }] : []),
        {
          id: 'accessories',
          label: t('editor.accessories'),
          badge: enabledAccessoryCount,
          onSelect: () => {
            setAccessoryPane(selectedAccessory);
            setSection('accessories');
          },
        },
        { id: 'corrections', label: t('editor.corrections') },
      ],
    },
    {
      id: 'analysis',
      title: t('workbench.navGroups.analysisAndProcessing'),
      items: analysisSections.map(({ key, label }) => ({
        id: key,
        label,
        badge: key === 'preProcessChain' || key === 'postProcessChain'
          ? fields.processing?.[key].filter((step) => step.enabled).length ?? 0
          : undefined,
        onSelect: () => {
          setEntityLocate(undefined);
          setSection(key);
        },
      })),
    },
    {
      id: 'reporting',
      title: t('workbench.navGroups.reporting'),
      items: [
        {
          id: 'output',
          label: t('editor.output'),
          onSelect: () => {
            setEntityLocate(undefined);
            setSection('output');
          },
        },
      ],
    },
    {
      id: 'revisions',
      title: t('workbench.navGroups.revisions'),
      items: [{ id: 'history', label: t('editor.historyCount'), badge: detail.revisions.length }],
    },
  ];

  const undoCount = undoStack.length;
  const redoCount = redoStack.length;
  const lifecycleBusy = busy === 'lifecycle';

  return (
    <Box
      sx={{ height: '100%', minHeight: 0, display: 'flex', flexDirection: 'column', overflow: 'hidden' }}
      onFocusCapture={(event) => {
        const focused = Object.keys(fieldRefs.current).find((field) => fieldRefs.current[field] === event.target);
        if (focused) lastFocusedField.current = focused;
      }}
    >
      {/* Compact Workspace Command Bar */}
      <Box
        sx={{
          minHeight: 'var(--wb-toolbar)',
          px: 'var(--wb-inset)',
          py: 0.75,
          bgcolor: 'var(--wb-surface)',
          borderBottom: '1px solid var(--wb-rule-header)',
          display: 'flex',
          flexWrap: 'wrap',
          alignItems: 'center',
          justifyContent: 'space-between',
          gap: 1.25,
        }}
      >
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center', minWidth: 0, flex: '1 1 330px' }}>
          {!stagedPreparedClone && (
            <PanelToggle
              side="left"
              name={t('workbench.panelSectionsName')}
              open={panels.leftOpen}
              onToggle={panels.toggleLeft}
            />
          )}
          {onBackToLibrary && (
            <Tooltip title={t('workbench.backToMethods')}>
              <IconButton aria-label={t('workbench.backToMethods')} onClick={onBackToLibrary}>
                <ArrowLeft size={16} />
              </IconButton>
            </Tooltip>
          )}
          <Typography variant="h2" component="h1" noWrap title={detail.name} sx={{ maxWidth: 240, fontSize: 16 }}>
            {detail.name}
          </Typography>
          <Typography variant="body2" sx={{ color: 'var(--wb-muted)' }} className="tabular-nums wb-mono">
            v{methodVersion}
          </Typography>
          <Typography variant="body2" noWrap sx={{ color: 'var(--wb-muted)', flexShrink: 0 }}>
            {methodType}
          </Typography>
          <MethodStatusBadge status={lifecycleStatus} />
          {!instrumentReady && detail.acquisitionType && (
            <Tooltip title={instrumentSummary}>
              <Box
                component="span"
                role="status"
                aria-label={instrumentSummary}
                sx={{ display: 'inline-flex', alignItems: 'center', color: 'var(--wb-warning)', flexShrink: 0 }}
              >
                <AlertTriangle size={14} aria-hidden="true" />
              </Box>
            </Tooltip>
          )}
        </Stack>

        <Stack direction="row" spacing={0.75} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap', ml: 'auto', justifyContent: 'flex-end' }}>
          <Tooltip title={t('workbench.undoTooltip')}>
            <span>
              <Button
                variant="text"
                aria-label={t('workbench.undo')}
                color="inherit"
                disabled={readOnly || undoCount === 0 || busy === 'reload'}
                onClick={controller.session.undo}
                sx={{ minWidth: 36, px: 0.75 }}
              >
                <Undo2 size={14} />
                {undoCount > 0 && (
                  <Box component="span" sx={{ ml: 0.5, fontSize: 11 }} className="tabular-nums">
                    {undoCount}
                  </Box>
                )}
              </Button>
            </span>
          </Tooltip>
          <Tooltip title={t('workbench.redoTooltip')}>
            <span>
              <Button
                variant="text"
                aria-label={t('workbench.redo')}
                color="inherit"
                disabled={readOnly || redoCount === 0 || busy === 'reload'}
                onClick={controller.session.redo}
                sx={{ minWidth: 32, px: 0.75 }}
              >
                <Redo2 size={14} />
              </Button>
            </span>
          </Tooltip>

          <Divider orientation="vertical" flexItem sx={{ mx: 0.25 }} />

          <Button
            ref={saveButtonRef}
            variant="outlined"
            color="primary"
            startIcon={<Save size={14} />}
            disabled={readOnly || busy !== null || (!dirty && !sampleEditPending) || Boolean(firstSaveRecovery)}
            onPointerDown={event => {
              if (sampleEditPending && event.button === 0) controller.session.commitPendingEdit();
            }}
            onClick={() => void handleSave()}
          >
            {busy === 'save' ? t('common.saving') : t('workbench.saveDraft')}
          </Button>
          {methodFolderApi && !isUnsavedMethod(detail) && (
            <Tooltip title={preparedCopyUnavailable ?? ''}>
              <span>
                <Button
                  variant="text"
                  color="inherit"
                  startIcon={<SaveAll size={14} />}
                  disabled={archived || busy !== null || Boolean(preparedCopyUnavailable)}
                  aria-describedby={preparedCopyUnavailable ? preparedCopyReasonId : undefined}
                  onClick={requestSaveAs}
                >
                  {t('workbench.saveAs')}
                </Button>
              </span>
            </Tooltip>
          )}
          {!stagedPreparedClone && (
            <Button
              variant="text"
              color="inherit"
              disabled={busy !== null}
              onClick={() => {
                void controller.validate().then((result) => {
                  if (result && result.issues.length > 0) {
                    setRightDockOpen(true);
                    setDockTab('issues');
                  }
                });
              }}
            >
              {busy === 'validate' ? t('common.validating') : t('workbench.validate')}
            </Button>
          )}

          {!stagedPreparedClone && !archived && !unsaved && (
            !readOnly ? (
              <Button
                variant="text"
                color="inherit"
                startIcon={<Lock size={13} />}
                disabled={busy !== null || lifecycleBusy}
                onClick={() => openLifecycleDialog('lock')}
              >
                {t('workbench.lockEs')}
              </Button>
            ) : (
              <>
                <Button
                  variant="text"
                  color="inherit"
                  startIcon={<Unlock size={13} />}
                  disabled={busy !== null || lifecycleBusy}
                  onClick={() => openLifecycleDialog('unlock')}
                >
                  {t('workbench.unlock')}
                </Button>
                {lifecycleStatus === 'locked' && (
                  <Button
                    variant="text"
                    color="inherit"
                    startIcon={<CheckCircle2 size={13} />}
                    disabled={busy !== null || lifecycleBusy}
                    onClick={() => openLifecycleDialog('review')}
                  >
                    {t('workbench.review')}
                  </Button>
                )}
                {(lifecycleStatus === 'locked' || lifecycleStatus === 'reviewed') && (
                  <Button
                    variant="text"
                    color="success"
                    startIcon={<ShieldCheck size={13} />}
                    disabled={busy !== null || lifecycleBusy}
                    onClick={() => openLifecycleDialog('approve')}
                  >
                    {t('workbench.approve')}
                  </Button>
                )}
              </>
            )
          )}

          {!stagedPreparedClone && (
            <>
              <Divider orientation="vertical" flexItem sx={{ mx: 0.25 }} />
              <Tooltip title={autoZeroBlockReason ?? ''}>
                <span>
                  <Button
                    variant="outlined"
                    color="inherit"
                    disabled={Boolean(autoZeroBlockReason)}
                    onClick={() => void handleAutoZero()}
                  >
                    {t('workbench.autoZero')}
                  </Button>
                </span>
              </Tooltip>
              <Tooltip title={startAcquisitionBlockReason ?? ''}>
                <span>
                  <Button
                    variant="contained"
                    startIcon={<Play size={14} />}
                    disabled={Boolean(startAcquisitionBlockReason) || startBusy || busy !== null}
                    onClick={() => void handleStartAcquisition()}
                  >
                    {t('workbench.startAcquisition')}
                  </Button>
                </span>
              </Tooltip>
            </>
          )}

          <PanelToggle
            side="right"
            name={t('workbench.panelDockName')}
            open={rightDockOpen}
            onToggle={() => setRightDockOpen((open) => !open)}
          />
        </Stack>
      </Box>

      {archived && (
        <Alert severity="warning" role="status" sx={{ borderRadius: 0, py: 0.25, borderBottom: '1px solid var(--wb-rule-header)' }}>
          {t('editor.archivedBanner')}
        </Alert>
      )}
      {readOnly && !archived && (
        <Alert
          severity="info"
          icon={<Lock size={15} />}
          sx={{
            borderRadius: 0,
            py: 0.25,
            borderBottom: '1px solid var(--wb-rule-header)',
            bgcolor: 'var(--wb-info-bg)',
            color: 'var(--wb-text)',
            '& .MuiAlert-icon': { color: 'var(--wb-info)' },
          }}
        >
          {t('workbench.readOnlyBanner', { status: tCommon(`methodStatus.${lifecycleStatus}`, { defaultValue: lifecycleStatus }) })}
        </Alert>
      )}

      {/* Resizable 3-Pane Workbench Body */}
      <Box sx={{ flex: 1, minHeight: 0, display: 'flex', overflowX: 'auto', overflowY: 'hidden' }}>
        <ResizeGroup
          {...panels.groupProps}
          style={{
            minWidth: paneMin.editor
              + (!stagedPreparedClone && panels.leftOpen ? paneMin.sections + spacing.shell.splitterLine : 0)
              + (rightDockOpen ? paneMin.dock + spacing.shell.splitterLine : 0),
            width: '100%',
            height: '100%',
          }}
        >
          {!stagedPreparedClone && panels.leftOpen && (
            <>
              <Panel
                panelRef={panels.left}
                groupResizeBehavior="preserve-pixel-size"
                defaultSize={spacing.shell.navigationWidth}
                minSize={paneMin.sections}
                maxSize={300}
              >
                <Box
                  component="nav"
                  aria-label={t('editor.navAria')}
                  sx={{ height: '100%', bgcolor: 'var(--wb-surface)', display: 'flex', flexDirection: 'column', overflow: 'hidden' }}
                >
                  <Box
                    sx={{
                      minHeight: spacing.shell.muiTabMin + spacing.border,
                      px: 'var(--wb-inset)',
                      display: 'flex',
                      alignItems: 'center',
                      borderBottom: '1px solid var(--wb-rule-header)',
                    }}
                  >
                    <Typography variant="h3">{t('workbench.methodSectionsHeading')}</Typography>
                  </Box>
                  <Box sx={{ flex: 1, p: 'var(--wb-inset)', overflowY: 'auto' }}>
                    <Stack spacing={1.5}>
                      {navGroups.map((group) => (
                        <Box key={group.id}>
                          <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 600, px: 1, display: 'block', mb: 0.5 }}>
                            {group.title}
                          </Typography>
                          <List dense disablePadding>
                            {group.items.map((item) => {
                              const selected = section === item.id;
                              const secIssues = sectionIssueCount(item.id);
                              return (
                                <ListItemButton
                                  key={item.id}
                                  selected={selected}
                                  aria-current={selected ? 'page' : undefined}
                                  aria-description={issueDescription(item.id)}
                                  onClick={() => (item.onSelect ? item.onSelect() : setSection(item.id))}
                                  sx={{
                                    position: 'relative',
                                    borderRadius: 'var(--wb-radius)',
                                    mb: 0.25,
                                    py: 0.5,
                                    px: 1,
                                    color: selected ? 'var(--wb-accent)' : 'var(--wb-text)',
                                    '&.Mui-selected': {
                                      bgcolor: 'var(--wb-selection)',
                                      color: 'var(--wb-accent)',
                                      '&:hover': { bgcolor: 'var(--wb-selection)' },
                                    },
                                    '&::before': selected
                                      ? {
                                          content: '""',
                                          position: 'absolute',
                                          left: 0,
                                          top: 5,
                                          bottom: 5,
                                          width: 2,
                                          borderRadius: 1,
                                          bgcolor: 'var(--wb-accent)',
                                        }
                                      : undefined,
                                  }}
                                >
                                  <ListItemText
                                    primary={item.label}
                                    slotProps={{ primary: { sx: { overflowWrap: 'anywhere', fontSize: 13, fontWeight: selected ? 600 : 400 } } }}
                                  />
                                  <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
                                    {secIssues > 0 && (
                                      <Box
                                        title={t('workbench.sectionIssuesTooltip', { count: secIssues })}
                                        sx={{ width: 7, height: 7, borderRadius: '50%', bgcolor: 'var(--wb-danger)' }}
                                      />
                                    )}
                                    {item.badge !== undefined && (
                                      <Box
                                        className="tabular-nums"
                                        sx={{
                                          px: 0.75,
                                          borderRadius: 'var(--wb-radius)',
                                          fontSize: 11,
                                          fontWeight: 500,
                                          border: '1px solid',
                                          borderColor: selected ? 'var(--wb-selection-border)' : 'var(--wb-rule)',
                                          bgcolor: selected ? 'var(--wb-surface)' : 'var(--wb-subtle)',
                                          color: selected ? 'var(--wb-accent)' : 'var(--wb-muted)',
                                        }}
                                      >
                                        {item.badge}
                                      </Box>
                                    )}
                                  </Stack>
                                </ListItemButton>
                              );
                            })}
                          </List>
                        </Box>
                      ))}
                    </Stack>
                  </Box>
                </Box>
              </Panel>
              <ResizeHandle />
            </>
          )}

          {/* Central Main Editor Canvas */}
          <Panel minSize={paneMin.editor}>
            <Box sx={{
              height: '100%',
              overflowY: 'auto',
              p: 'var(--wb-workspace-inset)',
              bgcolor: 'var(--wb-bg)',
              ...(section === 'samples' || currentChain ? { display: 'flex', flexDirection: 'column' } : {}),
            }}>
              {methodFolderApi && !unsaved && preparedCopyUnavailable && (
                <Typography
                  id={preparedCopyReasonId}
                  component="span"
                  variant="caption"
                  color="text.secondary"
                  sx={{
                    position: 'fixed',
                    top: 0,
                    left: 0,
                    width: 1,
                    height: 1,
                    p: 0,
                    overflow: 'hidden',
                    clipPath: 'inset(50%)',
                    whiteSpace: 'nowrap',
                    pointerEvents: 'none',
                  }}
                >
                  {preparedCopyUnavailable}
                </Typography>
              )}
              <Stack spacing={2} sx={{
                ...(section === 'samples' || currentChain ? { flex: 1, minHeight: 0, height: '100%' } : {}),
                maxWidth: section === 'samples' || section === 'ramp' || section === 'calibration' || currentChain
                  ? 'none'
                  : section === 'accessories'
                    ? 1160
                    : section === 'acquisition' || section === 'quant' || section === 'rate'
                      ? 1080
                      : 960,
              }}>
                {commandAlert && (
                  <Alert severity={commandAlert.severity} role="alert" onClose={() => setCommandAlert(null)}>
                    {commandAlert.message}
                  </Alert>
                )}
                {conflict && !conflictDialogOpen && (
                  <Alert
                    severity="warning"
                    action={
                      <Button color="inherit" size="small" onClick={() => controller.reopenConflictDialog()}>
                        {t('editor.viewConflict')}
                      </Button>
                    }
                  >
                    {t('editor.conflictBanner', { version: conflict.serverDraft.draftVersion })}
                  </Alert>
                )}
                {firstSaveRecovery && <Alert severity="error"
                  action={firstSaveRecovery.kind === 'destination' && methodFolderApi
                    ? <Button onClick={() => setCopyOpen(true)}>{t('editor.changeLocation')}</Button>
                    : firstSaveRecovery.kind === 'clone-source' && onRestartClone
                      ? <Button onClick={onRestartClone}>{t('editor.returnToLibraryClone')}</Button>
                      : undefined}>{firstSaveRecovery.message}</Alert>}
                {actionError && !issues.some(({ message }) => message === actionError) && <Alert severity="error">{actionError}</Alert>}
                {actionNotice && <Alert severity="success" role="status">{actionNotice}</Alert>}
                {stagedPreparedClone && <Alert severity="info">
                  {t('editor.stagedCloneBanner', { version: detail.origin?.sourceDraftVersion })}
                </Alert>}

                {editableSectionActive && <Box component="fieldset" disabled={readOnly} sx={{ border: 0, p: 0, m: 0, minWidth: 0, ...(currentChain ? { display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 } : {}) }}>
                {section === 'general' && (
                  <FormSectionCard title={t('editor.generalSection')}>
                    <FormCardGrid minTwoColWidth={560}>
                      <FormInput
                        label={t('editor.nameLabel')}
                        inputRef={setFieldRef('name')}
                        required
                        disabled={readOnly}
                        value={fields.name}
                        error={fieldErrors.name}
                        onChange={(event) => controller.setField('name', event.target.value)}
                      />
                      <FormInput
                        label={t('editor.modelLabel')}
                        readOnly
                        disabled
                        value={model}
                        onChange={() => undefined}
                      />
                      <FormInput
                        label={t('editor.typeLabel')}
                        readOnly
                        disabled
                        value={methodType}
                        onChange={() => undefined}
                      />
                      {!unsaved && (
                        <FormInput
                          label="Method Code"
                          readOnly
                          disabled
                          mono
                          value={detail.methodCode}
                          onChange={() => undefined}
                        />
                      )}
                    </FormCardGrid>
                    <FormInput
                      label={t('editor.descriptionLabel')}
                      inputRef={setFieldRef('description')}
                      disabled={readOnly}
                      multiline
                      minRows={3}
                      value={fields.description}
                      error={fieldErrors.description}
                      onChange={(event) => controller.setField('description', event.target.value)}
                    />
                  </FormSectionCard>
                )}

            {section === 'acquisition' && wavelengthProgram && (
              <WavelengthProgramSection
                rows={fields.wavelengthRows ?? []}
                referencedIds={discreteQuant ? referencedWavelengthIds(discreteQuant) : undefined}
                onChange={rows => controller.setField('wavelengthRows', rows)}
                batch={wavelengthBatch}
                onBatchChange={setWavelengthBatch}
                fieldErrors={fieldErrors}
                batchInputRef={setFieldRef(wavelengthPath)}
                rowInputRef={id => setFieldRef(methodIssueAnchor({ path: wavelengthPath,
                  target: { kind: 'wavelength', id, field: 'wavelengthNm' } }))}
                showCycles
                readOnly={readOnly}
                opticsFields={fields}
                capabilities={capabilities}
                referenceProfile={referenceProfile}
                onFieldChange={controller.setField}
                inputRef={setFieldRef}
              />
            )}

            {timeDrive && (section === 'acquisition' || section === 'rate') && (
              <TimeDriveSection
                fields={timeDrive}
                group={section}
                native={model === nativeScanModel}
                readOnly={readOnly}
                opticsFields={fields}
                capabilities={capabilities}
                referenceProfile={referenceProfile}
                onOpticsChange={controller.setField}
                setFieldRef={setFieldRef}
                errors={fieldErrors}
                onChange={value => controller.setField('timeDrive', value)}
              />
            )}

            {section === 'acquisition' && quant && (
              <ScanningQuantAcquisition
                fields={fields}
                value={quant}
                plan={quantPlan}
                readOnly={readOnly}
                opticsFields={fields}
                capabilities={capabilities}
                referenceProfile={referenceProfile}
                preview={scanPreview}
                fieldErrors={fieldErrors}
                inputRef={setFieldRef}
                feedback={fieldFeedback}
                onChange={controller.setField}
                onFieldChange={controller.setField}
                onSpeedChange={speedInput => controller.setField('scanningQuant', { ...quant, speedInput })}
              />
            )}
            {section === 'quant' && calibration && (
              <>
                {quant && (
                  <ScanningQuantSection
                    value={quant}
                    range={quantRange}
                    readOnly={readOnly}
                    inputRef={setFieldRef}
                    feedback={fieldFeedback}
                    onChange={(key, raw) => controller.setField('scanningQuant', { ...quant, [key]: raw })}
                    calibrationCards={
                      <CalibrationModel
                        value={calibration}
                        readOnly={readOnly}
                        inputRef={setFieldRef}
                        feedback={fieldFeedback}
                        onOpenCalibration={() => setSection('calibration')}
                        onChange={next => controller.setField('calibration', next)}
                      />
                    }
                  />
                )}
                {discreteQuant && (
                  <WavelengthQuantSection
                    value={discreteQuant}
                    rows={fields.wavelengthRows ?? []}
                    readOnly={readOnly}
                    inputRef={setFieldRef}
                    feedback={fieldFeedback}
                    onChange={next => controller.setField('wavelengthQuant', next)}
                    calibrationCards={
                      <CalibrationModel
                        value={calibration}
                        readOnly={readOnly}
                        inputRef={setFieldRef}
                        feedback={fieldFeedback}
                        onOpenCalibration={() => setSection('calibration')}
                        onChange={next => controller.setField('calibration', next)}
                      />
                    }
                  />
                )}
              </>
            )}
            {section === 'calibration' && calibration && (
              <MethodCalibrationSection
                value={calibration}
                readOnly={readOnly}
                inputRef={setFieldRef}
                feedback={fieldFeedback}
                onOpenSamples={() => setSection('samples')}
                onChange={next => controller.setField('calibration', next)}
                template={fields.sampleTemplate}
                units={concentrationUnit}
                preview={calibrationResult?.calibrationPreview}
                previewReady={!!currentCalibration}
                effective={calibrationResult?.effectiveSampleConcentrations ?? undefined}
                preserveEmptyResponseIds={preparedResponseCopyIds}
                explicitPreparedLevel={explicitPreparedLevel}
              />
            )}
            {thermal && section === 'acquisition' && (
              <WavelengthProgramSection
                title={t('wavelengthProgram.titleThermal')}
                rows={thermalRows}
                onChange={rows => controller.setField('wavelengthRows', rows)}
                batch={wavelengthBatch}
                onBatchChange={setWavelengthBatch}
                fieldErrors={fieldErrors}
                batchInputRef={setFieldRef(wavelengthPath)}
                rowInputRef={id => setFieldRef(methodIssueAnchor({ path: wavelengthPath,
                  target: { kind: 'wavelength', id, field: 'wavelengthNm' } }))}
                showCycles={false}
                readOnly={readOnly}
                opticsFields={fields}
                capabilities={capabilities}
                referenceProfile={referenceProfile}
                onFieldChange={controller.setField}
                inputRef={setFieldRef}
              />
            )}

            {detail.configuration.methodType === 'ThermalDenaturation' && section === 'ramp' && (
              <MethodThermalRampSection
                rows={fields.thermalRows ?? []}
                storedStages={detail.configuration.ramp}
                readOnly={readOnly}
                onChange={rows => controller.setField('thermalRows', rows)}
                fieldErrors={fieldErrors}
                addRef={setFieldRef(thermalPath)}
                inputRef={(id, field) => setFieldRef(methodIssueAnchor({ path: thermalPath, target: { kind: 'ramp', id, field } }))}
              />
            )}

            {section === 'acquisition' && scan && (
              <ScanDataCollectionSection
                fields={fields}
                capabilities={capabilities}
                referenceProfile={referenceProfile}
                preview={scanPreview}
                fieldErrors={fieldErrors}
                readOnly={readOnly}
                setField={controller.setField}
                inputRef={setFieldRef}
                adjustedInterval={adjustedInterval}
              />
            )}

            {section === 'corrections' && (
              <MethodCorrectionsSection
                fields={fields}
                scan={scan}
                readOnly={readOnly}
                fieldErrors={fieldErrors}
                inputRef={setFieldRef}
                setField={controller.setField}
                applyFields={controller.applyFields}
              />
            )}

            {section === 'output' && (
              <MethodOutputOptionsSection
                fields={fields}
                readOnly={readOnly}
                setField={controller.setField}
              />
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
              previewDock={{ open: rightDockOpen, target: processingPreviewTarget }}
              timeAxisUnit={timeDrive ? timeDrive.durationDisplayUnit ?? 's' : undefined}
              scanOrdinate={scan ? scanOrdinate : undefined}
              discreteWavelengths={(wavelengthProgram || copySource.methodType === 'WavelengthQuant')
                ? fields.wavelengthRows?.map((row) => Number(row.input)).filter((val) => Number.isFinite(val))
                : undefined}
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
              <MethodAccessoriesWorkspace
                available={availableAccessories}
                selected={selectedAccessory}
                onSelect={setAccessoryPane}
                accessories={fields.accessories}
                cellCounts={cellCounts}
                samplerCapability={samplerCapability}
                temperature={temperature}
                fluidicCapability={fluidicCapability}
                samplerDraftInputs={fields.samplerDraftInputs}
                autoSamplerDecimalText={fields.autoSamplerDecimalText}
                temperatureDraftInputs={fields.temperatureDraftInputs}
                temperatureDecimalInputs={fields.temperatureDecimalInputs}
                sipperDrafts={fields.sipperDrafts}
                sipperDecimalText={fields.sipperDecimalText}
                readOnly={readOnly}
                fieldErrors={fieldErrors}
                focusRef={setFieldRef}
                onCellChangerChange={(holder) => applyAccessories((current) => changeTemperatureHolder(current, holder, baseCellCounts))}
                onAutoSamplerChange={updateAutoSampler}
                onPeltierChange={(next, raw, accepted) =>
                  applyAccessories((current) => changePeltier(current, next, temperature!, baseCellCounts), raw, accepted)
                }
                onSipperChange={(value, raw, accepted) => applyFluidics({ sipper: value }, raw, accepted)}
                onStirrerChange={(value) => applyFluidics({ stirrer: value })}
              />
            )}

            {section === 'samples' && (
              <MethodSampleInfoSection active={visible} value={fields.sampleTemplate} methodType={detail.methodType ?? detail.configuration.methodType}
                registerPendingEdit={registerPendingEdit}
                onEditingChange={setSampleGridEditing}
                effectiveConcentrations={calibrationResult?.effectiveSampleConcentrations ?? undefined}
                inspectorDock={{ target: sampleInspectorTarget, selected: dockTab === 'inspector',
                  open: () => setDockTab('inspector') }}
                resize={{ editSeq: state.editSeq, blockedReason: sampleResizeBlock, apply: (next, base, editSeq) => {
                  const current = controller.store.getState();
                  if (!visible || sampleResizeBlock || current.loadState !== 'ready' || current.busy !== null
                      || current.editSeq !== editSeq || current.fields.sampleTemplate !== base) return false;
                  controller.setField('sampleTemplate', next);
                  return true;
                } }}
                onOpenFormat={readOnly ? undefined : (columnId) => {
                  if (visible) controller.openFormatTable(columnId ? { columnId, editSeq: state.editSeq } : undefined);
                }}
                formatButtonRef={formatButtonRef}
                cellSlots={cellChanger?.enabled ? cellChanger.enabledSlots : undefined}
                sipper={activeSipperSettings}
                autoSampler={activeSamplerLayout}
                targetTemperature={routineTarget(peltier)}
                onChange={readOnly ? undefined : (template) => controller.setField('sampleTemplate', template)}
                fieldErrors={fieldErrors} locate={locateIssue?.sectionId === 'samples' ? locateIssue : undefined} />
            )}

            {section === 'history' && (
              <Stack spacing={1.5}>
                <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 1 }}>
                  <Typography variant="h2">{t('editor.versionHistory')}</Typography>
                  {methodFolderApi?.discardDraft && !readOnly && detail.hasUnpublishedChanges && detail.revisions.length > 0 && (
                    <Button color="error" disabled={dirty || !!busy || !detail.libraryVersion}
                      onClick={() => { setDraftChangeError(''); setDraftChange({ version: detail.libraryVersion! }); }}>
                      {t('editor.discardDraft')}
                    </Button>
                  )}
                  {!stagedPreparedClone && (
                    <Tooltip title={publishDisabledReason}>
                      <span>
                        <Button
                          ref={publishButtonRef}
                          variant="contained"
                          size="small"
                          disabled={busy !== null || Boolean(publishDisabledReason)}
                          onClick={() => setConfirmPublishOpen(true)}
                        >
                          {busy === 'publish' ? t('common.publishing') : t('editor.publish')}
                        </Button>
                      </span>
                    </Tooltip>
                  )}
                </Stack>

                {detail.revisions.length === 0 ? (
                  <Alert severity="info">
                    {t('editor.noRevisions')}
                  </Alert>
                ) : (
                  <Table
                    size="small"
                    aria-label={t('editor.revisionsTableLabel')}
                    sx={{ border: '1px solid var(--wb-rule)' }}
                  >
                    <TableHead>
                      <TableRow>
                        <TableCell>{t('editor.colRevision')}</TableCell>
                        <TableCell>{t('editor.colSourceDraft')}</TableCell>
                        <TableCell>{t('editor.colPublishedAt')}</TableCell>
                        <TableCell align="right">{t('editor.colActions')}</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {detail.revisions.map((rev) => (
                        <TableRow key={rev.revisionId} hover>
                          <TableCell sx={{ ...typography.code }}>
                            V{rev.revisionNumber}
                          </TableCell>
                          <TableCell sx={{ ...typography.code }}>
                            {t('editor.sourceDraftValue', { version: rev.draftVersion })}
                          </TableCell>
                          <TableCell>
                            {formatEditorDate(rev.publishedAtUtc)}
                          </TableCell>
                          <TableCell align="right">
                            {methodFolderApi?.editRevision && !readOnly && (
                              <Button size="small" disabled={dirty || !!busy || !detail.libraryVersion}
                                onClick={() => { setDraftChangeError(''); setDraftChange({ revision: rev, version: detail.libraryVersion! }); }}>
                                {t('editor.editRevision')}
                              </Button>
                            )}
                            <Button
                              size="small"
                              variant="outlined"
                              aria-label={t('editor.viewRevisionAria', { revision: rev.revisionNumber })}
                              onClick={() => onOpenRevision(rev)}
                            >
                              {t('editor.viewRevision')}
                            </Button>
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                )}
                {lifecycleEventsError && (
                  <Alert severity="error">{lifecycleEventsError}</Alert>
                )}
                {lifecycleEvents && lifecycleEvents.length > 0 && (
                  <Stack spacing={1} sx={{ mt: 1 }}>
                    <Typography variant="h3">Lifecycle Audit</Typography>
                    <Table size="small" aria-label="Lifecycle audit events" sx={{ border: '1px solid var(--wb-rule)' }}>
                      <TableHead>
                        <TableRow>
                          <TableCell>Action</TableCell>
                          <TableCell>Transition</TableCell>
                          <TableCell>Actor</TableCell>
                          <TableCell>Reason</TableCell>
                          <TableCell>Timestamp</TableCell>
                        </TableRow>
                      </TableHead>
                      <TableBody>
                        {lifecycleEvents.map((ev) => (
                          <TableRow key={ev.eventId} hover>
                            <TableCell>{ev.action}</TableCell>
                            <TableCell sx={{ ...typography.code }}>
                              {ev.fromStatus} v{ev.fromVersion} → {ev.toStatus} v{ev.toVersion}
                            </TableCell>
                            <TableCell>{ev.actorName}</TableCell>
                            <TableCell>{ev.reason}</TableCell>
                            <TableCell>{formatEditorDate(ev.createdAtUtc)}</TableCell>
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  </Stack>
                )}
              </Stack>
            )}
              </Stack>
            </Box>
          </Panel>

          {rightDockOpen && (
            <>
              <ResizeHandle />
              <Panel
                panelRef={panels.right}
                groupResizeBehavior="preserve-pixel-size"
                defaultSize={320}
                minSize={paneMin.dock}
                maxSize={460}
              >
                <MethodIssuesInspector
                  issues={issues}
                  onLocate={focusIssue}
                  tab={dockTab}
                  onTabChange={setDockTab}
                  inspectorRef={setSampleInspectorTarget}
                  inspectorActive={section === 'samples'}
                  processingPreviewRef={setProcessingPreviewTarget}
                  processingPreviewActive={Boolean(currentChain) && rightDockOpen}
                  sop={fields.sop}
                  onSopChange={(next) => controller.setField('sop', next)}
                  readOnly={readOnly}
                  fallbackPreview={
                    <MethodSectionPreview
                      section={section}
                      detail={detail}
                      fields={fields}
                      issueCount={issues.length}
                      availableAccessories={availableAccessories}
                      temperature={temperature}
                      fluidicCapability={fluidicCapability}
                      calibrationPreview={calibrationResult?.calibrationPreview}
                      analyteName={quant?.componentName ?? discreteQuant?.quant?.componentName}
                    />
                  }
                  preview={section === 'samples' ? (samplePreviewSelected ? renderSamplePreview() : undefined)
                    : timeDrive && section === 'rate'
                    ? <MethodSectionPreview section="rate" detail={detail} fields={fields} />
                    : timeDrive && section === 'acquisition'
                    ? (
                      <Box className="tabular-nums" sx={{ pt: 1.5, borderTop: '1px solid var(--wb-rule)' }}>
                        <Stack spacing={0.75}>
                          <Stack direction="row" sx={{ justifyContent: 'space-between' }}>
                            <Typography variant="body2" color="text.secondary">{t('rightDock.spectrum.wavelength')}</Typography>
                            <Typography variant="body2" sx={{ fontWeight: 600 }}>
                              {timeDrive.values.wavelengthNm ? `${timeDrive.values.wavelengthNm} nm` : '—'}
                            </Typography>
                          </Stack>
                          <Stack direction="row" sx={{ justifyContent: 'space-between' }}>
                            <Typography variant="body2" color="text.secondary">{t('rightDock.spectrum.ordinate')}</Typography>
                            <Typography variant="body2" sx={{ fontWeight: 600 }}>
                              {fields.measurementMode === 'PercentTransmittance' ? 'Transmittance' : fields.measurementMode === 'PercentReflectance' ? 'Reflectance' : fields.measurementMode}
                            </Typography>
                          </Stack>
                          <Stack direction="row" sx={{ justifyContent: 'space-between' }}>
                            <Typography variant="body2" color="text.secondary">{t('rightDock.spectrum.slitInterval')}</Typography>
                            <Typography variant="body2" sx={{ fontWeight: 600 }}>
                              {fields.slitBandwidthNm} nm / {timeDrive.values.intervalSeconds} s
                            </Typography>
                          </Stack>
                        </Stack>
                      </Box>
                    )
                    : section === 'quant' && quant
                    ? (
                      <ScanningQuantSignalPreview
                        startWavelengthInput={fields.startWavelengthInput}
                        endWavelengthInput={fields.endWavelengthInput}
                        value={quant}
                        measurementMode={fields.measurementMode}
                        slitBandwidthNm={fields.slitBandwidthNm}
                        intervalInput={fields.intervalInput}
                        invalidQuant={issues.some(i => i.sectionId === 'quant' || i.path.startsWith('configuration.acquisition.'))}
                      />
                    )
                    : section === 'quant' && discreteQuant
                    ? (
                      <WavelengthQuantPreview
                        rows={fields.wavelengthRows ?? []}
                        analyticalWavelengthId={discreteQuant.analyticalWavelengthId}
                        signalEndWavelengthId={discreteQuant.quant?.signalEndWavelengthId}
                        basePoint1WavelengthId={discreteQuant.quant?.basePoint1WavelengthId}
                        basePoint2WavelengthId={discreteQuant.quant?.basePoint2WavelengthId}
                        ordinateMode={discreteQuant.quant?.ordinateMode}
                        baselineMode={discreteQuant.quant?.baselineMode}
                        measurementMode={fields.measurementMode}
                        slitBandwidthNm={fields.slitBandwidthNm}
                        analyte={discreteQuant.quant?.componentName}
                        concentrationUnit={discreteQuant.quant?.concentrationUnit}
                      />
                    )
                    : section === 'acquisition' ? (
                      thermal ? (
                        <WavelengthProgramPreview
                          rows={thermalRows}
                          measurementMode={fields.measurementMode}
                          slitBandwidthNm={fields.slitBandwidthNm}
                          showChart={false}
                        />
                      ) : wavelengthProgram ? (
                        <WavelengthProgramPreview
                          rows={fields.wavelengthRows ?? []}
                          measurementMode={fields.measurementMode}
                          slitBandwidthNm={fields.slitBandwidthNm}
                          analyte={discreteQuant?.quant?.componentName}
                          concentrationUnit={discreteQuant?.quant?.concentrationUnit}
                          showChart
                        />
                      ) : scan ? <ScanSpectrumPreview
                        preview={scanPreview}
                        measurementMode={fields.measurementMode}
                        slitBandwidthNm={fields.slitBandwidthNm}
                        intervalInput={fields.intervalInput}
                        startWavelengthInput={fields.startWavelengthInput}
                        endWavelengthInput={fields.endWavelengthInput}
                        uvLampEnabled={fields.uvLampEnabled}
                        visibleLampEnabled={fields.visibleLampEnabled}
                        multiple={multipleCycles}
                      />
                      : renderScanningQuantPreview(true)
                    ) : undefined}
                  canLocate={({ sectionId }) => stagedPreparedClone ? sectionId === 'general' : sectionId !== 'global'}
                />
              </Panel>
            </>
          )}
        </ResizeGroup>
      </Box>

      <MethodESignDialog
        request={eSignRequest}
        busy={lifecycleBusy}
        serverError={actionError}
        onClose={() => setESignRequest(null)}
        onConfirm={async ({ actorName, reason, requestId }) => {
          if (!eSignRequest) return false;
          const result = await controller.transitionLifecycle(eSignRequest.action, actorName, reason, requestId);
          if (result) {
            void queryClient.invalidateQueries({ queryKey: methodsListKey });
            if (section === 'history' && methodFolderApi?.listLifecycleEvents) {
              setLifecycleEvents((prev) => [result.event, ...(prev ?? [])]);
            }
          }
          return Boolean(result);
        }}
      />

      <Dialog open={Boolean(draftChange)} onClose={() => { if (!changingDraft) setDraftChange(undefined); }}>
        <DialogTitle>{draftChange?.revision
          ? t('editor.editVersion', { version: draftChange.revision.revisionNumber })
          : t('editor.discardDraft')}</DialogTitle>
        {detail.hasUnpublishedChanges && <DialogContent>{t('editor.discardWarning')}</DialogContent>}
        {draftChangeError && <Alert severity="error">{draftChangeError}</Alert>}
        <DialogActions>
          <Button disabled={changingDraft} onClick={() => setDraftChange(undefined)}>{t('common.cancel')}</Button>
          <Button disabled={changingDraft || dirty || !!busy || detail.libraryVersion !== draftChange?.version}
            onClick={() => void applyDraftChange()}>{t(draftChange?.revision ? 'editor.editRevision' : 'editor.discardDraft')}</Button>
        </DialogActions>
      </Dialog>

      <Dialog
        open={confirmPublishOpen}
        onClose={() => { if (busy !== 'publish') setConfirmPublishOpen(false); }}
        fullWidth
        maxWidth="sm"
      >
        <DialogTitle>{t('editor.confirmPublish.title')}</DialogTitle>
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
                  {t('editor.confirmPublish.target', { name: detail.name, code: detail.methodCode })}
                </Typography>
                <Typography variant="body2">
                  {t('editor.confirmPublish.version', { next: nextRevisionNumber, draft: detail.draftVersion })}
                </Typography>
                <Typography variant="body2">{detail.configuration.instrumentModel} · {detail.methodType}</Typography>
                {native && <>
                  <Typography variant="body2" sx={{ ...typography.code }}>
                    {t('editor.confirmPublish.wavelengths', { start: native?.startWavelengthNm, end: native?.endWavelengthNm, interval: native?.intervalNm })}
                  </Typography>
                  <Typography variant="body2" sx={{ ...typography.code }}>
                    {t('editor.confirmPublish.optics', {
                      speed: selectedSpeed?.label ?? native?.scanSpeedCode,
                      slit: native?.slitBandwidthNm,
                      mode: capabilities.measurementModes.find((m) => m.value === native?.measurementMode)?.label ?? native?.measurementMode,
                    })}
                  </Typography>
                  <Typography variant="body2">
                    {t('editor.confirmPublish.lamps', {
                      uv: t(native?.uvLampEnabled ? 'editor.confirmPublish.uvOn' : 'editor.confirmPublish.uvOff'),
                      vis: t(native?.visibleLampEnabled ? 'editor.confirmPublish.visOn' : 'editor.confirmPublish.visOff'),
                      switch: native?.uvLampEnabled && native?.visibleLampEnabled
                        ? t('editor.confirmPublish.switchAt', { wavelength: native?.lampSwitchWavelengthNm })
                        : t('editor.confirmPublish.switchInactive'),
                    })}
                  </Typography>
                </>}
              </Stack>
            </Box>
            <Typography variant="body2" color="text.secondary">
              {t('editor.confirmPublish.immutable')}
            </Typography>
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button disabled={busy === 'publish'} onClick={() => setConfirmPublishOpen(false)}>
            {t('common.cancel')}
          </Button>
          <Button variant="contained" disabled={busy === 'publish'} onClick={() => void handleConfirmPublish()}>
            {busy === 'publish' ? t('common.publishing') : t('editor.confirmPublish.confirm')}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={visible && Boolean(pendingSampler)} onClose={() => setPendingSampler(undefined)}
        fullWidth maxWidth="sm" aria-labelledby="method-autosampler-adjustment-title">
        <DialogTitle id="method-autosampler-adjustment-title">{t('editor.confirmSampler.title')}</DialogTitle>
        <DialogContent dividers>
          {pendingSampler && <Stack spacing={1}>
            {pendingSampler.editSeq !== state.editSeq && <Alert severity="warning">{t('editor.confirmSampler.stale')}</Alert>}
            <Typography variant="body2">
              {t('editor.confirmSampler.summary', {
                model: pendingSampler.next.model,
                tray: pendingSampler.next.trayPositions,
                zero: pendingSampler.next.autozeroPosition,
                mode: t(pendingSampler.next.flush ? 'editor.confirmSampler.flush' : 'editor.confirmSampler.return'),
              })}
            </Typography>
            {pendingSampler.autozeroChange && <Typography variant="body2">{t('editor.confirmSampler.autozeroChange', { from: pendingSampler.autozeroChange[0], to: pendingSampler.autozeroChange[1] })}</Typography>}
            <Typography variant="body2">{pendingSampler.replacements.length
              ? t('editor.confirmSampler.replacementsCount', { count: pendingSampler.replacements.length }) : t('editor.confirmSampler.noReplacements')}</Typography>
            <Box component="ul" sx={{ my: 0, pl: 3, overflowWrap: 'anywhere' }}>
              {pendingSampler.replacements.slice(0, 6).map(row => <li key={row.rowId}>
                {row.name}{row.position ? `: ${t('editor.confirmSampler.rowPosition', { from: row.position[0], to: row.position[1] })}` : ''}
                {row.returnPosition ? ` · ${t('editor.confirmSampler.rowReturn', { from: row.returnPosition[0], to: row.returnPosition[1] })}` : ''}
              </li>)}
            </Box>
            {pendingSampler.replacements.length > 6 && <Typography variant="caption">{t('editor.confirmSampler.moreRows', { count: pendingSampler.replacements.length - 6 })}</Typography>}
          </Stack>}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setPendingSampler(undefined)}>{t('common.cancel')}</Button>
          <Button variant="contained" disabled={!pendingSampler || pendingSampler.editSeq !== state.editSeq}
            onClick={confirmSamplerChange}>{t('editor.confirmSampler.apply')}</Button>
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
        previewPorts={timeDrive || thermal ? undefined : previewPorts}
        discreteWavelengths={(wavelengthProgram || copySource.methodType === 'WavelengthQuant')
          ? fields.wavelengthRows?.map((row) => Number(row.input)).filter((val) => Number.isFinite(val))
          : undefined}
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
        busy={busy === 'lifecycle' ? null : busy}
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
