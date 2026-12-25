import { i18n } from '../../../shared/i18n';
import { parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import { isControlledMethod } from '../domain/methodLifecycle';
import { defaultCalibration, preparedInactiveResponsePaths, preserveInactiveCalibration } from '../domain/calibrationDraft';
import { parseCycleDraft } from '../domain/scanCycleDraft';
import { quantAfterSave } from '../domain/scanningQuantDraft';
import { consistentThermalProjection } from '../domain/thermalRamp';
import { peltierTextForSettings } from '../domain/methodTemperature';
import { samplerTextForSettings } from '../domain/methodAutoSampler';
import { sipperTextForSettings } from '../domain/methodFluidics';
import { rememberFolder } from '../domain/methodFolderPreferences';
import { hasSamplePreparation, isCleanManualConcentration, isQuant, requiresDilutionPreparation, samplePreparationCopyUnavailable, supportsDilutionPreparation } from '../domain/methodSampleTemplate';
import { processingHasPeakThresholdPair } from '../processing/peakThresholdPair';
import type {
  CreateMethodPayload,
  MethodLifecycleAction,
  MethodLifecycleTransitionResponse,
  MethodValidationResult,
  WavelengthScanMethodDetail,
} from '../api/methodContractTypes';
import {
  currentCalibrationSnapshot,
  isDirectCommandIdentityError,
  isUnsavedMethod,
  nativeScanModel,
  UnsupportedMethodEditorError,
  type CalibrationProjection,
  type EditableMethodDetail,
  type MethodEditorPort,
  type NewMethodDraft,
  type MethodFormFields,
} from './methodEditorTypes';
import { accessoryPrecisionIssue, fieldsFromDetail, preserveManualCopyCalibration, readEditableDetail, unsavedDetail } from './methodEditorDraft';
import { diagnostics, isMethodDirty, parseDraftInputs, toFieldErrorMap } from './methodEditorValidation';
import { canCloneStagedQuant, canCopyManualConcentration, isStagedPreparedClone } from './methodEditorCopy';
import type { MethodEditorStore } from './methodEditorStore';
import type { MethodEditorWorkingCopy } from './methodEditorWorkingCopy';

export interface MethodEditorSessionRefs {
  methodId: string;
  pendingPublication?: { methodId: string; draftVersion: number; requestId: string };
  pendingFirstSave?: { payload: CreateMethodPayload; editSeq: number };
  pendingOrdinaryCopy?: { payload: CreateMethodPayload; preparedCopyVersion?: 4 | 5 | 6 };
  pendingSaveAs?: { payload: CreateMethodPayload; editSeq: number; base: EditableMethodDetail };
  blockedLocalSave?: MethodValidationResult;
}

export interface MethodEditorPersistenceContext {
  target: string | NewMethodDraft;
  store: MethodEditorStore;
  port: MethodEditorPort;
  refs: MethodEditorSessionRefs;
  workingCopy: MethodEditorWorkingCopy;
  notifyMeta: () => void;
  onPersisted?: (detail: WavelengthScanMethodDetail) => void;
  onSaved?: () => void;
}

export function createMethodEditorPersistence(ctx: MethodEditorPersistenceContext) {
  const { target, store, port, refs, workingCopy, notifyMeta, onPersisted, onSaved } = ctx;
  const { guardStagedEditors, commitPendingEdit } = workingCopy;

  async function load(force = false) {
    const { loadState, equationText } = store.getState();
    if (loadState === 'loading' || (!force && loadState === 'ready')) return;
    if (equationText && !guardStagedEditors()) return;
    store.setState({ loadState: 'loading', loadError: '', actionError: '' });
    try {
      const [loaded, capabilities] = await Promise.all([
        refs.methodId ? port.getMethod(refs.methodId) : Promise.resolve(null),
        store.getState().capabilities ? Promise.resolve(store.getState().capabilities!) : port.getCapabilities(),
      ]);
      const model = loaded?.configuration.instrumentModel ??
        (typeof target === 'string' ? undefined : target.configuration?.instrumentModel ?? target.instrumentModel) ?? nativeScanModel;
      const methodType = loaded?.configuration.methodType ?? (typeof target === 'string' ? undefined : target.methodType);
      const referenceProfile = model !== nativeScanModel
        ? await port.getReferenceScanProfile(model) : null;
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
      const normalized = port.normalizeError(error);
      const message = normalized?.kind === 'api' ? normalized.message : error instanceof UnsupportedMethodEditorError ? error.message : i18n.t('methods:store.loadFailed');
      store.setState({ loadState: 'error', loadError: message });
    }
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
    if (preparedClone && !refs.pendingFirstSave && !canCloneStagedQuant(state.detail.configuration, state.capabilities)) {
      store.setState({ actionError: samplePreparationCopyUnavailable });
      return false;
    }
    const base = state.detail.configuration;
    // Only a fresh command uses the live fields. A receipt retry must replay its frozen body.
    if (!refs.pendingFirstSave && !preparedClone && isUnsavedMethod(state.detail) && state.detail.origin?.operation === 'Clone' &&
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
    if (!parsed.configuration && !refs.pendingFirstSave) {
      const localValidation = diagnostics(parsed.issues);
      refs.blockedLocalSave = localValidation;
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
    const submittedEditSeq = refs.pendingFirstSave?.editSeq ?? state.editSeq;
    const freshBlankScan = !refs.pendingFirstSave && !refs.methodId && isUnsavedMethod(submittedDetail) && submittedDraftVersion === 0 &&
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
      if (!refs.pendingFirstSave && isUnsavedMethod(submittedDetail) && parsed.configuration) {
        const configuration = !preparedClone && submittedDetail.origin?.operation === 'Clone'
          ? preserveManualCopyCalibration(parsed.configuration, submittedDetail.configuration, state.fields) : parsed.configuration;
        refs.pendingFirstSave = {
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
      const received = refs.pendingFirstSave
        ? await port.create(refs.pendingFirstSave.payload, ...(freshBlankScan ? [(detail: WavelengthScanMethodDetail) => { directPost = detail; }] as const : []))
        : await port.saveDraft(refs.methodId, {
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
      refs.pendingFirstSave = undefined;
      if (!refs.methodId) {
        if (state.firstSaveDestination.folderId !== undefined || state.firstSaveDestination.newFolder) rememberFolder(saved.folderId ?? null);
        refs.methodId = saved.methodId;
        store.setState({ methodId: refs.methodId });
        onPersisted?.(saved);
      }
      const current = store.getState();
      if (current.methodId !== refs.methodId) return false;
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
      const normalized = port.normalizeError(error);
      if (refs.pendingFirstSave && normalized) {
        const codes = [normalized.code, ...normalized.issues.map(issue => issue.code)];
        const recovery = codes.some(code => ['MethodCloneSourceChanged', 'MethodOriginNotFound', 'MethodCloneSourceArchived', 'MethodPreparedCloneSnapshotMismatch',
          'MethodManualDormantCopySourceUnavailable', 'MethodManualDormantCopySnapshotMismatch'].includes(code))
          ? 'clone-source'
          : codes.some(code => ['MethodDestinationFolderConflict', 'DestinationFolderNotFound', 'InvalidFolderName', 'AmbiguousMethodDestination'].includes(code))
            ? 'destination' : null;
        // Definitive rejections did not create either row. Uncertain transport still replays the same receipt.
        if (normalized.status === 400 || recovery || isDirectCommandIdentityError(normalized)) refs.pendingFirstSave = undefined;
        if (recovery) {
          store.setState({ firstSaveRecovery: {
            kind: recovery,
            message: i18n.t(recovery === 'clone-source' ? 'methods:store.cloneSourceRecovery' : 'methods:store.destinationRecovery', { message: normalized.message }),
          } });
          return false;
        }
      }
      if (store.getState().methodId !== refs.methodId) return false;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      if (normalized?.kind === 'command' && normalized.status === 409 && normalized.currentDraft) {
        const precisionIssue = accessoryPrecisionIssue(normalized.currentDraft);
        if (precisionIssue) {
          store.setState({ actionError: i18n.t('methods:store.editsPreserved', { message: precisionIssue }) });
          notifyMeta();
          return false;
        }
        if (submittedDetail.configuration.methodType === 'ThermalDenaturation' &&
            normalized.currentDraft.configuration.methodType === 'ThermalDenaturation' &&
            !consistentThermalProjection(normalized.currentDraft.configuration, normalized.currentDraft.thermalDecimalText)) {
          store.setState({ actionError: i18n.t('methods:store.conflictThermalPrecision') });
          notifyMeta();
          return false;
        }
        const serverDraft = tryReadConflictServerDraft(normalized.currentDraft);
        if (!serverDraft) return false;
        store.setState({
          actionError: normalized.message,
          conflict: {
            operation: 'save',
            methodId: refs.methodId,
            submittedDraftVersion,
            localBase: submittedDetail,
            serverDraft,
          },
          conflictDialogOpen: true,
          conflictActionError: '',
        });
      } else if (normalized?.kind === 'command') {
        store.setState((prev) => ({
          actionError: hasNewerEdits ? i18n.t('methods:store.saveFailedWithLaterEdits') : normalized.message,
          currentValidation: !hasNewerEdits && normalized.issues.length > 0 ? diagnostics(normalized.issues) : prev.currentValidation,
          fieldErrors: hasNewerEdits ? prev.fieldErrors : toFieldErrorMap(normalized.issues),
        }));
      } else {
        store.setState({
          actionError: normalized?.kind === 'api' ? normalized.message : i18n.t(refs.pendingFirstSave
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
        (methodType !== 'Scan' && methodType !== 'ScanningQuant')) return;
    const parsed = parseDraftInputs(state.fields, state.detail!.configuration, true);
    if (!parsed.configuration) {
      if (store.getState().editSeq === state.editSeq) store.setState({ scanPreview: null });
      return; // Incomplete optical text must not reach the chart.
    }
    try {
      const result = await port.previewScan({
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
    if (signal.aborted || state.equationText || isStagedPreparedClone(state.detail) || state.loadState !== 'ready' ||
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
      const localSaveIssue = validation === refs.blockedLocalSave ? refs.blockedLocalSave?.issues[0] : undefined;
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
      const result = await port.previewCalibration({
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
      const result = await port.validate(refs.methodId, {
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
          actionError: port.normalizeError(error)?.kind === 'api' ? port.normalizeError(error)!.message : i18n.t('methods:store.validateFailed'),
        });
      }
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  async function transitionLifecycle(
    action: MethodLifecycleAction,
    actorName: string,
    reason: string,
    requestId?: string,
  ): Promise<MethodLifecycleTransitionResponse | null> {
    if (!guardStagedEditors()) return null;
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
      const response = await port.transitionLifecycle(refs.methodId, {
        action,
        expectedMethodVersion,
        expectedDraftVersion,
        reason: reason.trim(),
        actorName: actorName.trim() || null,
        requestId: requestId ?? crypto.randomUUID(),
      });
      const updated = readEditableDetail(response.method);
      if (store.getState().methodId !== refs.methodId) return response;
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
      if (store.getState().methodId !== refs.methodId) return null;
      const normalized = port.normalizeError(error);
      const message = normalized ? normalized.message : i18n.t('methods:lifecycle.failed');
      store.setState({ actionError: message });
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  return {
    load,
    saveDraft,
    validate,
    requestScanPreview,
    requestCalibrationPreview,
    transitionLifecycle,
    tryReadConflictServerDraft,
    accessoryCommandText,
  };
}

export type MethodEditorPersistence = ReturnType<typeof createMethodEditorPersistence>;
