import { i18n } from '../../../shared/i18n';
import { rememberFolder } from '../domain/methodFolderPreferences';
import { hasSamplePreparation, isCleanManualConcentration, samplePreparationCopyUnavailable } from '../domain/methodSampleTemplate';
import type {
  CreateMethodPayload,
  WavelengthScanMethodDetail,
  WavelengthScanMethodRevision,
} from '../api/methodContractTypes';
import {
  currentCalibrationSnapshot,
  isDirectCommandIdentityError,
  isUnsavedMethod,
  preparedSampleSaveAsRetryNotice,
  UnsupportedMethodEditorError,
  type MethodEditorPort,
  type SaveMethodCopyInput,
} from './methodEditorTypes';
import { accessoryPrecisionIssue, adaptConfigurationForModel, fieldsFromDetail, preserveManualCopyCalibration, readEditableDetail } from './methodEditorDraft';
import { buildCopyDraftName, diagnostics, isMethodDirty, parseDraftInputs, toFieldErrorMap } from './methodEditorValidation';
import { preparedSampleSaveAs } from './methodEditorCopy';
import type { MethodEditorStore } from './methodEditorStore';
import type { MethodEditorWorkingCopy } from './methodEditorWorkingCopy';
import type { MethodEditorPersistence, MethodEditorSessionRefs } from './methodEditorPersistence';

export interface MethodEditorConflictActionsContext {
  store: MethodEditorStore;
  port: MethodEditorPort;
  refs: MethodEditorSessionRefs;
  workingCopy: MethodEditorWorkingCopy;
  persistence: MethodEditorPersistence;
  notifyMeta: () => void;
  onSaved?: () => void;
}

export function createMethodEditorConflictActions(ctx: MethodEditorConflictActionsContext) {
  const { store, port, refs, workingCopy, persistence, notifyMeta, onSaved } = ctx;
  const { guardStagedEditors, commitPendingEdit } = workingCopy;
  const { tryReadConflictServerDraft, accessoryCommandText } = persistence;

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
      if (refs.pendingPublication?.methodId !== refs.methodId || refs.pendingPublication.draftVersion !== submittedDraftVersion)
        refs.pendingPublication = { methodId: refs.methodId, draftVersion: submittedDraftVersion, requestId: crypto.randomUUID() };
      const revision = await port.publish(refs.methodId, submittedDraftVersion, refs.pendingPublication.requestId, submittedDetail.libraryVersion);
      const refreshed = readEditableDetail(await port.getMethod(refs.methodId));
      refs.pendingPublication = undefined;
      if (store.getState().methodId !== refs.methodId) return revision;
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
      const normalized = port.normalizeError(error);
      if (normalized && ([400, 404, 409].includes(normalized.status) || isDirectCommandIdentityError(normalized)))
        refs.pendingPublication = undefined;
      if (store.getState().methodId !== refs.methodId) return null;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      if (normalized?.kind === 'command' && normalized.status === 409 && normalized.currentDraft) {
        const precisionIssue = accessoryPrecisionIssue(normalized.currentDraft);
        if (precisionIssue) {
          store.setState({ actionError: i18n.t('methods:store.editsPreserved', { message: precisionIssue }) });
          notifyMeta();
          return null;
        }
        const serverDraft = tryReadConflictServerDraft(normalized.currentDraft);
        if (!serverDraft) return null;
        store.setState({
          actionError: normalized.message,
          conflict: {
            operation: 'publish',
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
          actionError: normalized.message,
          fieldErrors: hasNewerEdits ? prev.fieldErrors : toFieldErrorMap(normalized.issues),
          currentValidation: !hasNewerEdits && normalized.issues.length > 0
            ? {
                isValid: false,
                expectedPointCount: null,
                effectiveLampSwitchWavelengthNm: null,
                issues: normalized.issues,
              }
            : prev.currentValidation,
        }));
      } else {
        store.setState({
          actionError: normalized?.kind === 'api' ? normalized.message : i18n.t('methods:store.publishUncertain'),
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
        !conflict || conflict.methodId !== refs.methodId || conflict.serverDraft.draftVersion !== reviewedVersion) return false;

    function ownsReload() {
      const current = store.getState();
      return current.busy === 'reload' && current.loadState === 'ready' && current.methodId === refs.methodId &&
        current.conflictDialogOpen && current.conflict === conflict && current.detail === state.detail;
    }

    store.setState({ busy: 'reload', conflictActionError: '' });
    try {
      const response = await port.getMethod(refs.methodId);
      if (!ownsReload()) return false;
      const latest = readEditableDetail(response);
      const reviewed = conflict.serverDraft;
      if (latest.methodId !== refs.methodId || latest.methodId !== reviewed.methodId || latest.archivedAtUtc ||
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
        const normalized = port.normalizeError(error);
        const message = normalized?.kind === 'api' ? normalized.message
          : error instanceof UnsupportedMethodEditorError ? error.message : i18n.t('methods:store.reloadFailed');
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
    const retryingPreparedCopy = hasSamplePreparation(refs.pendingOrdinaryCopy?.payload.configuration.sampleTemplate);
    if (!refs.pendingOrdinaryCopy) {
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
      refs.pendingOrdinaryCopy = {
        payload: prepared || isCleanManualConcentration(configuration.sampleTemplate) ? structuredClone(copy) : copy,
        preparedCopyVersion: prepared?.preparedCopyVersion,
      };
    }
    const { payload: submitted, preparedCopyVersion } = refs.pendingOrdinaryCopy;
    store.setState({ busy: 'saveAsNew', actionError: '', actionNotice: '' });
    try {
      const created = await (preparedCopyVersion ? port.create(submitted, undefined, preparedCopyVersion) : port.create(submitted));
      refs.pendingOrdinaryCopy = undefined;
      rememberFolder(created.folderId ?? null);
      store.setState({ actionNotice: i18n.t('methods:store.savedCopy', { name: created.name }) });
      onSaved?.();
      return created;
    } catch (error) {
      const normalized = port.normalizeError(error);
      if (normalized && (normalized.status === 400 || (normalized.status === 409 && normalized.code !== 'MethodCreateRequestConflict') || isDirectCommandIdentityError(normalized))) refs.pendingOrdinaryCopy = undefined;
      store.setState({
        actionError: refs.pendingOrdinaryCopy
          ? hasSamplePreparation(refs.pendingOrdinaryCopy.payload.configuration.sampleTemplate) ? preparedSampleSaveAsRetryNotice
            : i18n.t('methods:store.saveCopyUncertain')
          : hasSamplePreparation(submitted.configuration.sampleTemplate) && (retryingPreparedCopy || store.getState().editSeq !== state.editSeq)
            ? i18n.t('methods:store.saveCopyPreparedFailed')
            : normalized ? normalized.message : i18n.t('methods:store.saveCopyFailed'),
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
    if (!refs.pendingSaveAs && (hasSamplePreparation(state.fields.sampleTemplate) || hasSamplePreparation(localBase.configuration.sampleTemplate) ||
        hasSamplePreparation(state.conflict?.serverDraft.configuration.sampleTemplate))) {
      store.setState({ conflictActionError: samplePreparationCopyUnavailable });
      return null;
    }
    const parsed = parseDraftInputs(state.fields, localBase.configuration);
    if (!parsed.configuration && !refs.pendingSaveAs) {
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
      if (!refs.pendingSaveAs) {
        refs.pendingSaveAs = {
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
      const { payload, editSeq: submittedEditSeq, base: serverSnapshot } = refs.pendingSaveAs;
      const created = await port.create(payload);
      refs.pendingSaveAs = undefined;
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
      const normalized = port.normalizeError(error);
      if (normalized && (normalized.status === 400 || (normalized.status === 409 && normalized.code !== 'MethodCreateRequestConflict') || isDirectCommandIdentityError(normalized))) refs.pendingSaveAs = undefined;
      store.setState({
        conflictActionError: normalized ? normalized.message
          : i18n.t(refs.pendingSaveAs ? 'methods:store.saveNewDraftUncertain' : 'methods:store.saveNewDraftFailed'),
      });
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  return {
    publish,
    dismissConflictDialog,
    reopenConflictDialog,
    reloadFromServer,
    saveMethodCopy,
    saveAsNewDraft,
  };
}
