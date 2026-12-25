import { hasSamplePreparation, isQuant } from '../domain/methodSampleTemplate';
import type { DocumentSession } from '../../../workbench/sessions/useDocumentSessions';
import type { WavelengthScanMethodDetail } from '../api/methodContractTypes';
import { createMethodEditorConflictActions } from './methodEditorConflictActions';
import { createMethodEditorPersistence, type MethodEditorSessionRefs } from './methodEditorPersistence';
import { createMethodEditorStore } from './methodEditorStore';
import {
  currentCalibrationSnapshot,
  type MethodEditorPort,
  type NewMethodDraft,
} from './methodEditorTypes';
import { isMethodDirty } from './methodEditorValidation';
import { createMethodEditorWorkingCopy } from './methodEditorWorkingCopy';

export function createMethodEditorController(
  target: string | NewMethodDraft,
  port: MethodEditorPort,
  onMetaChange?: (meta: { title: string; dirty: boolean }) => void,
  onReleased?: () => void,
  onPersisted?: (detail: WavelengthScanMethodDetail) => void,
  onSaved?: () => void,
) {
  const refs: MethodEditorSessionRefs = {
    methodId: typeof target === 'string' ? target : '',
  };
  const store = createMethodEditorStore(target);

  function notifyMeta() {
    const state = store.getState();
    if (!state.detail) return;
    const dirty = state.loadState === 'ready' && isMethodDirty(
      state.detail,
      state.fields,
      currentCalibrationSnapshot(state)?.result?.effectiveSampleConcentrations ?? undefined,
    );
    const title = state.fields.name.trim() || state.detail.name;
    onMetaChange?.({ title, dirty });
  }

  const workingCopy = createMethodEditorWorkingCopy({
    store,
    getMethodId: () => refs.methodId,
    hasPendingFirstSave: () => Boolean(refs.pendingFirstSave),
    clearBlockedLocalSave: () => { refs.blockedLocalSave = undefined; },
    setBlockedLocalSave: (value) => { refs.blockedLocalSave = value; },
    notifyMeta,
  });

  const persistence = createMethodEditorPersistence({
    target,
    store,
    port,
    refs,
    workingCopy,
    notifyMeta,
    onPersisted,
    onSaved,
  });

  const conflictActions = createMethodEditorConflictActions({
    store,
    port,
    refs,
    workingCopy,
    persistence,
    notifyMeta,
    onSaved,
  });

  const session: DocumentSession = {
    commitPendingEdit: workingCopy.commitPendingEdit,
    requestSaveAs: () => {
      if (store.getState().equationText) workingCopy.guardStagedEditors();
      else workingCopy.getSaveAsAction()?.();
    },
    undo: workingCopy.undo,
    redo: workingCopy.redo,
    closeState: () => {
      const state = store.getState();
      if (state.busy !== null || state.loadState === 'loading') return 'saving';
      if (state.equationText || state.formatTable?.dirty) return 'resolve-edit';
      return state.loadState === 'ready' && isMethodDirty(
        state.detail,
        state.fields,
        currentCalibrationSnapshot(state)?.result?.effectiveSampleConcentrations ?? undefined,
      ) ? 'dirty' : 'clean';
    },
    save: () => {
      if (!workingCopy.guardStagedEditors()) return Promise.resolve(false);
      const state = store.getState();
      if (state.loadState !== 'ready' || !state.detail) return Promise.resolve(false);
      if (!isMethodDirty(
        state.detail,
        state.fields,
        currentCalibrationSnapshot(state)?.result?.effectiveSampleConcentrations ?? undefined,
      )) return Promise.resolve(true);
      return persistence.saveDraft();
    },
    release: () => {
      workingCopy.resetSessionRefs();
      onReleased?.();
    },
  };

  return {
    store,
    session,
    load: persistence.load,
    setField: workingCopy.setField,
    setFirstSaveDestination: workingCopy.setFirstSaveDestination,
    applyFields: workingCopy.applyFields,
    registerPendingEdit: workingCopy.registerPendingEdit,
    registerSaveAsAction: workingCopy.registerSaveAsAction,
    beginEquationText: workingCopy.beginEquationText,
    setEquationTextVisible: workingCopy.setEquationTextVisible,
    invalidateEquationText: workingCopy.invalidateEquationText,
    stageEquationText: workingCopy.stageEquationText,
    finishEquationText: workingCopy.finishEquationText,
    openFormatTable: workingCopy.openFormatTable,
    setFormatTableDirty: workingCopy.setFormatTableDirty,
    finishFormatTable: workingCopy.finishFormatTable,
    saveDraft: () => {
      workingCopy.commitPendingEdit();
      return persistence.saveDraft();
    },
    validate: persistence.validate,
    requestScanPreview: persistence.requestScanPreview,
    requestCalibrationPreview: persistence.requestCalibrationPreview,
    publish: conflictActions.publish,
    transitionLifecycle: persistence.transitionLifecycle,
    dismissConflictDialog: conflictActions.dismissConflictDialog,
    reopenConflictDialog: conflictActions.reopenConflictDialog,
    reloadFromServer: conflictActions.reloadFromServer,
    saveAsNewDraft: conflictActions.saveAsNewDraft,
    saveMethodCopy: conflictActions.saveMethodCopy,
    hasPendingPreparedSampleCopy: () => hasSamplePreparation(refs.pendingOrdinaryCopy?.payload.configuration.sampleTemplate),
    hasPendingOrdinaryCopyOptions: () => {
      const configuration = refs.pendingOrdinaryCopy?.payload.configuration;
      return !!configuration && (configuration.methodType === 'Scan' || isQuant(configuration.methodType)) &&
        !hasSamplePreparation(configuration.sampleTemplate);
    },
  };
}

export type MethodEditorController = ReturnType<typeof createMethodEditorController>;
