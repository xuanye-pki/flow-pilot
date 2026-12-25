import { createStore } from 'zustand/vanilla';
import { emptyFields } from './methodEditorDraft';
import type { MethodEditorState, NewMethodDraft } from './methodEditorTypes';

/**
 * Explicit C6 exception (FE-5):
 * Server read-only queries (library list, folders, revisions, lifecycle events, capabilities)
 * live in TanStack Query (api/methodQueries.ts). This Zustand store intentionally owns only
 * active editor session state: unsaved local Method Draft fields, undo/redo stacks,
 * staged inline editors, and 409 conflict three-way comparison snapshots (localBase vs serverDraft).
 *
 * It must never import @tanstack/react-query, *Api modules, or infrastructure/http/**.
 */
export function createInitialMethodEditorState(
  target: string | NewMethodDraft,
): MethodEditorState {
  const methodId = typeof target === 'string' ? target : '';
  return {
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
  };
}

export function createMethodEditorStore(target: string | NewMethodDraft) {
  return createStore<MethodEditorState>()(() => createInitialMethodEditorState(target));
}

export type MethodEditorStore = ReturnType<typeof createMethodEditorStore>;

export {
  currentCalibrationSnapshot,
  defaultBaselineCorrection,
  defaultOutputOptions,
  formatOutputNumber,
  isEnergyMode,
  isNewMethodModel,
  isUnsavedMethod,
  nativeScanModel,
  newMethodModels,
  preparedSampleSaveAsRetryNotice,
  scanConfiguration,
  type DraftDestination,
  type EditableMethodConfiguration,
  type EditableMethodDetail,
  type EquationTextChange,
  type EquationTextDraft,
  type MethodEditorErrorInfo,
  type MethodEditorPort,
  type MethodEditorState,
  type MethodFormFields,
  type MethodVersionConflict,
  type NewMethodDraft,
  type SaveMethodCopyInput,
  type ScanMethodDetail,
} from './methodEditorTypes';
export { adaptConfigurationForModel, defaultOpticsForModel, fieldsFromDetail } from './methodEditorDraft';
export { getMethodDraftIssues, isMethodDirty } from './methodEditorValidation';
export {
  isStagedPreparedClone,
  methodLibraryCloneUnavailableReason,
  ordinaryPreparedSaveAsUnavailableReason,
  readMethodLibraryClone,
} from './methodEditorCopy';
export { createMethodEditorController, type MethodEditorController } from './methodEditorController';
