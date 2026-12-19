import { rememberFolder, type FolderId } from './methodFolderPreferences';
import { createStore } from 'zustand/vanilla';
import { ApiError } from '../../infrastructure/http/apiError';
import { parseNumberDraft } from '../../shared/ui/inputs/numberDraft';
import type { DocumentSession } from '../../workbench/sessions/useDocumentSessions';
import {
  MethodCommandError,
  type CreateMethodPayload,
  type Lambda35PeakCapabilities,
  type MethodApiClient,
  type MethodValidationIssue,
  type MethodValidationResult,
  type MpWavelengthScanParameters,
  type ScanConfiguration,
  type WavelengthScanMethodDetail,
  type WavelengthScanMethodRevision,
} from './methodApi';

export type ScanMethodDetail = WavelengthScanMethodDetail & { configuration: ScanConfiguration };

export function scanConfiguration(acquisition: MpWavelengthScanParameters): ScanConfiguration {
  return { methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 35 Peak', acquisition };
}

function readScanDetail(detail: WavelengthScanMethodDetail): ScanMethodDetail {
  if (detail.configuration.methodType === 'Scan' && detail.configuration.instrumentModel === 'Lambda 35 Peak')
    return { ...detail, configuration: { ...detail.configuration, methodType: 'Scan' } };
  throw new UnsupportedMethodEditorError();
}

class UnsupportedMethodEditorError extends Error {
  constructor() { super('此型号或方法类型的编辑器尚不可用。'); }
}

export interface MethodFormFields {
  name: string;
  description: string;
  startWavelengthInput: string;
  endWavelengthInput: string;
  intervalInput: string;
  scanSpeedCode: number;
  measurementMode: string;
  slitBandwidthNm: number;
  uvLampEnabled: boolean;
  visibleLampEnabled: boolean;
  lampSwitchWavelengthInput: string;
}

export interface MethodVersionConflict {
  operation: 'save' | 'publish';
  methodId: string;
  submittedDraftVersion: number;
  localBase: ScanMethodDetail;
  serverDraft: ScanMethodDetail;
}

export interface MethodEditorState {
  methodId: string;
  loadState: 'idle' | 'loading' | 'ready' | 'error';
  loadError: string;
  detail: ScanMethodDetail | null;
  capabilities: Lambda35PeakCapabilities | null;
  fields: MethodFormFields;
  editSeq: number;
  busy: 'save' | 'validate' | 'publish' | 'reload' | 'saveAsNew' | null;
  actionError: string;
  actionNotice: string;
  currentValidation: MethodValidationResult | null;
  fieldErrors: Record<string, string>;
  conflict: MethodVersionConflict | null;
  conflictDialogOpen: boolean;
  conflictActionError: string;
}

export interface NewMethodDraft {
  methodType: 'Scan';
  name: string;
  folderId?: FolderId;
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

function unsavedDetail(draft: NewMethodDraft, capabilities: Lambda35PeakCapabilities): ScanMethodDetail {
  return {
    methodId: '',
    methodCode: '',
    name: draft.name,
    description: null,
    acquisitionType: capabilities.acquisitionType,
    methodType: 'Scan',
    draftVersion: 0,
    configuration: scanConfiguration(defaultParameters),
    effectiveLampSwitchWavelengthNm: null,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    createdAtUtc: '',
    updatedAtUtc: '',
  };
}

export const isUnsavedMethod = (detail: WavelengthScanMethodDetail) => detail.methodId === '';

const emptyFields: MethodFormFields = {
  name: '',
  description: '',
  startWavelengthInput: '600',
  endWavelengthInput: '400',
  intervalInput: '1',
  scanSpeedCode: 7,
  measurementMode: 'Absorbance',
  slitBandwidthNm: 2,
  uvLampEnabled: true,
  visibleLampEnabled: true,
  lampSwitchWavelengthInput: '340',
};

export function fieldsFromDetail(detail: ScanMethodDetail): MethodFormFields {
  const p = detail.configuration.acquisition;
  return {
    name: detail.name,
    description: detail.description ?? '',
    startWavelengthInput: String(p.startWavelengthNm),
    endWavelengthInput: String(p.endWavelengthNm),
    intervalInput: String(p.intervalNm),
    scanSpeedCode: p.scanSpeedCode,
    measurementMode: p.measurementMode,
    slitBandwidthNm: p.slitBandwidthNm,
    uvLampEnabled: p.uvLampEnabled,
    visibleLampEnabled: p.visibleLampEnabled,
    lampSwitchWavelengthInput: p.lampSwitchWavelengthNm === null || p.lampSwitchWavelengthNm === undefined
      ? ''
      : String(p.lampSwitchWavelengthNm),
  };
}

function parseStrictFiniteNumber(raw: string): number | null {
  return parseNumberDraft(raw, { allowScientificNotation: true }).status === 'valid' ? Number(raw) : null;
}

function parseStrictInteger(raw: string): number | null {
  if (parseNumberDraft(raw, { integer: true }).status !== 'valid') return null;
  const parsed = Number(raw);
  return Number.isSafeInteger(parsed) ? parsed : null;
}

function parseDraftInputs(fields: MethodFormFields): {
  name: string;
  description: string | null;
  parameters: MpWavelengthScanParameters | null;
  issues: MethodValidationIssue[];
} {
  const issues: MethodValidationIssue[] = [];
  const trimmedName = fields.name.trim();
  if (!trimmedName) {
    issues.push({ severity: 'error', field: 'name', code: 'InvalidMethodName', message: '方法名称不能为空。' });
  }

  const start = parseStrictFiniteNumber(fields.startWavelengthInput);
  if (start === null) {
    issues.push({ severity: 'error', field: 'startWavelengthNm', code: 'InvalidNumber', message: '起始波长必须为有效数值。' });
  }

  const end = parseStrictFiniteNumber(fields.endWavelengthInput);
  if (end === null) {
    issues.push({ severity: 'error', field: 'endWavelengthNm', code: 'InvalidNumber', message: '结束波长必须为有效数值。' });
  }

  const interval = parseStrictFiniteNumber(fields.intervalInput);
  if (interval === null) {
    issues.push({ severity: 'error', field: 'intervalNm', code: 'InvalidNumber', message: '采点间隔必须为有效数值。' });
  }

  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  let lampSwitch: number | null = null;
  if (fields.lampSwitchWavelengthInput !== '') {
    const parsedSwitch = parseStrictInteger(fields.lampSwitchWavelengthInput);
    if (parsedSwitch === null) {
      if (dualLamp) {
        issues.push({ severity: 'error', field: 'lampSwitchWavelengthNm', code: 'InvalidLampSwitchWavelength', message: '灯切换波长必须为整数。' });
      }
    } else {
      lampSwitch = parsedSwitch;
    }
  }

  if (issues.length > 0 || start === null || end === null || interval === null) {
    return {
      name: trimmedName,
      description: fields.description.trim() || null,
      parameters: null,
      issues,
    };
  }

  return {
    name: trimmedName,
    description: fields.description.trim() || null,
    parameters: {
      startWavelengthNm: start,
      endWavelengthNm: end,
      intervalNm: interval,
      scanSpeedCode: fields.scanSpeedCode,
      measurementMode: fields.measurementMode,
      slitBandwidthNm: fields.slitBandwidthNm,
      uvLampEnabled: fields.uvLampEnabled,
      visibleLampEnabled: fields.visibleLampEnabled,
      lampSwitchWavelengthNm: lampSwitch,
    },
    issues: [],
  };
}

export function isMethodDirty(detail: ScanMethodDetail | null, fields: MethodFormFields): boolean {
  if (!detail) return false;
  // A new method exists only locally until its first save.
  if (isUnsavedMethod(detail)) return true;
  const savedFields = fieldsFromDetail(detail);

  return (
    fields.name.trim() !== savedFields.name.trim()
    || fields.description.trim() !== savedFields.description.trim()
    || (parseStrictFiniteNumber(fields.startWavelengthInput) ?? fields.startWavelengthInput) !== detail.configuration.acquisition.startWavelengthNm
    || (parseStrictFiniteNumber(fields.endWavelengthInput) ?? fields.endWavelengthInput) !== detail.configuration.acquisition.endWavelengthNm
    || (parseStrictFiniteNumber(fields.intervalInput) ?? fields.intervalInput) !== detail.configuration.acquisition.intervalNm
    || fields.scanSpeedCode !== savedFields.scanSpeedCode
    || fields.measurementMode !== savedFields.measurementMode
    || fields.slitBandwidthNm !== savedFields.slitBandwidthNm
    || fields.uvLampEnabled !== savedFields.uvLampEnabled
    || fields.visibleLampEnabled !== savedFields.visibleLampEnabled
    || (parseStrictInteger(fields.lampSwitchWavelengthInput) ?? fields.lampSwitchWavelengthInput)
      !== (detail.configuration.acquisition.lampSwitchWavelengthNm ?? '')
  );
}

function toFieldErrorMap(issues: readonly MethodValidationIssue[]): Record<string, string> {
  const map: Record<string, string> = {};
  for (const issue of issues) {
    if (!map[issue.field]) {
      map[issue.field] = issue.message;
    }
  }
  return map;
}

function buildCopyDraftName(baseName: string): string {
  const trimmed = baseName.trim() || '新建波长扫描方法';
  const suffix = '（副本）';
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
) {
  let methodId = typeof target === 'string' ? target : '';
  let pendingPublication: { methodId: string; draftVersion: number; requestId: string } | undefined;
  let pendingFirstSave: { payload: CreateMethodPayload; editSeq: number } | undefined;
  let pendingSaveAs: { payload: CreateMethodPayload; editSeq: number; base: ScanMethodDetail } | undefined;
  const store = createStore<MethodEditorState>()(() => ({
    methodId,
    loadState: 'idle',
    loadError: '',
    detail: null,
    capabilities: null,
    fields: emptyFields,
    editSeq: 0,
    busy: null,
    actionError: '',
    actionNotice: '',
    currentValidation: null,
    fieldErrors: {},
    conflict: null,
    conflictDialogOpen: false,
    conflictActionError: '',
  }));

  function notifyMeta() {
    const state = store.getState();
    if (!state.detail) return;
    const dirty = state.loadState === 'ready' && isMethodDirty(state.detail, state.fields);
    const title = state.fields.name.trim() || state.detail.name;
    onMetaChange?.({ title, dirty });
  }

  async function load(force = false) {
    const { loadState } = store.getState();
    if (loadState === 'loading' || (!force && loadState === 'ready')) return;
    store.setState({ loadState: 'loading', loadError: '', actionError: '' });
    try {
      const [loaded, capabilities] = await Promise.all([
        methodId ? api.getMethod(methodId) : Promise.resolve(null),
        store.getState().capabilities ? Promise.resolve(store.getState().capabilities!) : api.getCapabilities(),
      ]);
      const detail = loaded ? readScanDetail(loaded) : unsavedDetail(target as NewMethodDraft, capabilities);
      const fields = fieldsFromDetail(detail);
      store.setState((prev) => ({
        loadState: 'ready',
        loadError: '',
        detail,
        capabilities,
        fields,
        editSeq: prev.editSeq + 1,
        currentValidation: null,
        fieldErrors: {},
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
      }));
      notifyMeta();
    } catch (error) {
      const message = error instanceof ApiError || error instanceof UnsupportedMethodEditorError ? error.message : '无法加载方法详情，请确认 Server 可达后重试。';
      store.setState({ loadState: 'error', loadError: message });
    }
  }

  function setField<K extends keyof MethodFormFields>(key: K, value: MethodFormFields[K]) {
    const state = store.getState();
    if (state.loadState !== 'ready') return;
    const nextFields: MethodFormFields = { ...state.fields, [key]: value };
    store.setState((prev) => ({
      fields: nextFields,
      editSeq: prev.editSeq + 1,
      currentValidation: null,
      fieldErrors: {},
      actionError: '',
      actionNotice: '',
      conflictActionError: '',
    }));
    notifyMeta();
  }

  async function saveDraft(): Promise<boolean> {
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || state.busy !== null) return false;
    const parsed = parseDraftInputs(state.fields);
    if (!parsed.parameters && !pendingFirstSave) {
      store.setState({
        fieldErrors: toFieldErrorMap(parsed.issues),
        actionError: parsed.issues[0]?.message ?? '请修正草稿输入后再保存。',
      });
      return false;
    }

    // Capture target, base version, and edit sequence at submit time for isolation across tab switches/concurrent edits.
    const submittedDetail = state.detail;
    const submittedDraftVersion = submittedDetail.draftVersion;
    const submittedEditSeq = pendingFirstSave?.editSeq ?? state.editSeq;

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
      if (!pendingFirstSave && isUnsavedMethod(submittedDetail) && parsed.parameters) {
        pendingFirstSave = {
          editSeq: state.editSeq,
          payload: {
            requestId: crypto.randomUUID(),
            ...(typeof target !== 'string' && target.folderId !== undefined ? { folderId: target.folderId } : {}),
            name: parsed.name,
            description: parsed.description,
            configuration: scanConfiguration(parsed.parameters),
          },
        };
      }
      const saved = readScanDetail(pendingFirstSave
        ? await api.create(pendingFirstSave.payload)
        : await api.saveDraft(methodId, {
            expectedDraftVersion: submittedDraftVersion,
            name: parsed.name,
            description: parsed.description,
            configuration: scanConfiguration(parsed.parameters!),
          }));
      pendingFirstSave = undefined;
      if (!methodId) {
        if (typeof target !== 'string' && target.folderId !== undefined) rememberFolder(target.folderId);
        methodId = saved.methodId;
        store.setState({ methodId });
        onPersisted?.(saved);
      }
      if (store.getState().methodId !== methodId) return false;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      store.setState((prev) => ({
        detail: saved,
        fields: hasNewerEdits ? prev.fields : fieldsFromDetail(saved),
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
        fieldErrors: hasNewerEdits ? prev.fieldErrors : {},
        actionNotice: hasNewerEdits
          ? `已保存提交时的草稿（草稿版本 ${saved.draftVersion}），当前工作副本仍包含后续未保存修改。`
          : `草稿已保存（草稿版本 ${saved.draftVersion}）。`,
      }));
      notifyMeta();
      return true;
    } catch (error) {
      if ((error instanceof MethodCommandError || error instanceof ApiError) && error.status === 400)
        pendingFirstSave = undefined;
      if (store.getState().methodId !== methodId) return false;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      if (error instanceof MethodCommandError && error.status === 409 && error.currentDraft) {
        store.setState({
          actionError: error.message,
          conflict: {
            operation: 'save',
            methodId,
            submittedDraftVersion,
            localBase: submittedDetail,
            serverDraft: readScanDetail(error.currentDraft),
          },
          conflictDialogOpen: true,
          conflictActionError: '',
        });
      } else if (error instanceof MethodCommandError) {
        store.setState((prev) => ({
          actionError: error.message,
          fieldErrors: hasNewerEdits ? prev.fieldErrors : toFieldErrorMap(error.issues),
        }));
      } else {
        store.setState({
          actionError: error instanceof ApiError ? error.message : pendingFirstSave
            ? '未确认首存结果。再次保存将核对本次提交，后续编辑会保留。'
            : '保存草稿失败，当前工作副本已保留。',
        });
      }
      notifyMeta();
      return false;
    } finally {
      store.setState({ busy: null });
    }
  }

  async function validate(): Promise<MethodValidationResult | null> {
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || state.busy !== null) return null;
    const parsed = parseDraftInputs(state.fields);
    if (!parsed.parameters) {
      const result: MethodValidationResult = {
        isValid: false,
        expectedPointCount: null,
        effectiveLampSwitchWavelengthNm: null,
        issues: parsed.issues,
      };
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
        configuration: scanConfiguration(parsed.parameters),
      });
      if (store.getState().editSeq === submittedEditSeq) {
        store.setState({
          currentValidation: result,
          fieldErrors: toFieldErrorMap(result.issues),
        });
      }
      return result;
    } catch (error) {
      store.setState({
        actionError: error instanceof ApiError ? error.message : '无法执行参数校验，请检查 Server 连接。',
      });
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  async function publish(): Promise<WavelengthScanMethodRevision | null> {
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || state.busy !== null) return null;
    if (isMethodDirty(state.detail, state.fields)) {
      store.setState({ actionError: '存在未保存的草稿更改，请先保存草稿后再执行显式发布。' });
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
      const revision = await api.publish(methodId, submittedDraftVersion, pendingPublication.requestId);
      const refreshed = readScanDetail(await api.getMethod(methodId));
      pendingPublication = undefined;
      if (store.getState().methodId !== methodId) return revision;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      const draftAdvanced = refreshed.draftVersion !== submittedDraftVersion;
      store.setState((prev) => ({
        // Edits based on the earlier draft must keep its expected version for the next save.
        detail: hasNewerEdits && draftAdvanced ? {
          ...submittedDetail,
          latestPublishedRevision: refreshed.latestPublishedRevision,
          revisions: refreshed.revisions,
          hasUnpublishedChanges: true,
        } : refreshed,
        fields: hasNewerEdits ? prev.fields : fieldsFromDetail(refreshed),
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
        actionNotice: hasNewerEdits
          ? `已发布版本 V${revision.revisionNumber}，当前工作副本仍包含后续未保存修改。`
          : `已发布版本 V${revision.revisionNumber}。`,
      }));
      notifyMeta();
      return revision;
    } catch (error) {
      if ((error instanceof MethodCommandError || error instanceof ApiError) && [400, 404, 409].includes(error.status))
        pendingPublication = undefined;
      if (store.getState().methodId !== methodId) return null;
      const hasNewerEdits = store.getState().editSeq !== submittedEditSeq;
      if (error instanceof MethodCommandError && error.status === 409 && error.currentDraft) {
        store.setState({
          actionError: error.message,
          conflict: {
            operation: 'publish',
            methodId,
            submittedDraftVersion,
            localBase: submittedDetail,
            serverDraft: readScanDetail(error.currentDraft),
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
          actionError: error instanceof ApiError ? error.message : '未确认发布结果。可再次确认发布以核对原请求，或查看修订历史。',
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
    if (store.getState().conflict) {
      store.setState({ conflictDialogOpen: true, conflictActionError: '' });
    }
  }

  async function reloadFromServer(): Promise<boolean> {
    const state = store.getState();
    if (state.loadState !== 'ready' || state.busy !== null) return false;
    store.setState({ busy: 'reload', conflictActionError: '', actionError: '' });
    try {
      const latest = readScanDetail(await api.getMethod(methodId));
      store.setState((prev) => ({
        detail: latest,
        fields: fieldsFromDetail(latest),
        editSeq: prev.editSeq + 1,
        currentValidation: null,
        fieldErrors: {},
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
        actionError: '',
        actionNotice: `已重载服务端草稿版本 ${latest.draftVersion}。`,
      }));
      notifyMeta();
      return true;
    } catch (error) {
      store.setState({
        conflictActionError: error instanceof ApiError ? error.message : '无法重载服务端版本，请确认 Server 可达后重试。',
      });
      return false;
    } finally {
      store.setState({ busy: null });
    }
  }

  async function saveAsNewDraft(customName?: string): Promise<WavelengthScanMethodDetail | null> {
    const state = store.getState();
    if (state.loadState !== 'ready' || !state.detail || state.busy !== null) return null;
    const parsed = parseDraftInputs(state.fields);
    if (!parsed.parameters && !pendingSaveAs) {
      store.setState({
        fieldErrors: toFieldErrorMap(parsed.issues),
        conflictActionError: parsed.issues[0]?.message ?? '当前工作副本存在无效输入，请先修正后再另存为新草稿。',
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
            configuration: scanConfiguration(parsed.parameters!),
            requestId: crypto.randomUUID(),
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
        currentValidation: null,
        fieldErrors: {},
        conflict: null,
        conflictDialogOpen: false,
        conflictActionError: '',
        actionError: '',
        actionNotice: `已将冲突的工作副本另存为独立草稿「${created.name}」（${created.methodCode}）。`,
      }));
      notifyMeta();
      return created;
    } catch (error) {
      if ((error instanceof MethodCommandError || error instanceof ApiError) && error.status === 400)
        pendingSaveAs = undefined;
      store.setState({
        conflictActionError: error instanceof MethodCommandError || error instanceof ApiError
          ? error.message
          : pendingSaveAs
            ? '未确认另存结果。再次另存将核对本次提交，后续编辑会保留。'
            : '另存为新草稿失败，当前工作副本已保留。',
      });
      return null;
    } finally {
      store.setState({ busy: null });
    }
  }

  const session: DocumentSession = {
    commitPendingEdit: () => undefined,
    closeState: () => {
      const state = store.getState();
      if (state.busy !== null || state.loadState === 'loading') return 'saving';
      return state.loadState === 'ready' && isMethodDirty(state.detail, state.fields) ? 'dirty' : 'clean';
    },
    save: () => {
      const state = store.getState();
      if (state.loadState !== 'ready' || !state.detail) return Promise.resolve(false);
      if (!isMethodDirty(state.detail, state.fields)) return Promise.resolve(true);
      return saveDraft();
    },
    release: () => {
      onReleased?.();
    },
  };

  return {
    store,
    session,
    load,
    setField,
    saveDraft,
    validate,
    publish,
    dismissConflictDialog,
    reopenConflictDialog,
    reloadFromServer,
    saveAsNewDraft,
  };
}

export type MethodEditorController = ReturnType<typeof createMethodEditorController>;
