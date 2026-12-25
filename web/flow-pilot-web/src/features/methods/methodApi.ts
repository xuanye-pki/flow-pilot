import { i18n } from '../../shared/i18n';
import { ApiError, ProtocolError, requireData, TransportError } from '../../infrastructure/http/apiError';
import { createApiClient, type ApiHttpClient } from '../../infrastructure/http/client';
import type { components, operations } from '../../infrastructure/http/generated/schema';
import { hasSamplePreparation, isManualDormantConcentration } from './methodSampleTemplate';
import { serializeScanningQuantDraft } from './scanningQuantDraft';
import { peakThresholdHeaders, peakThresholdVersionHeader, processingHasPeakThresholdPair } from './processing/peakThresholdPair';

type Schemas = components['schemas'];

export type MpWavelengthScanParameters = Schemas['MpWavelengthScanParameters'];
export type MethodValidationIssue = Schemas['MethodValidationIssue'];
export type MethodValidationResult = Schemas['MethodValidationResult'];
export type ScanCycleSettings = Schemas['ScanCycleSettings'];
export type MethodScanPreview = Schemas['MethodScanPreview'];
export type WavelengthScanMethodSummary = Schemas['WavelengthScanMethodSummary'];
export type WavelengthScanMethodRevisionSummary = Schemas['WavelengthScanMethodRevisionSummary'];
export type WavelengthScanMethodDetail = Schemas['WavelengthScanMethodDetail'];
export type WavelengthScanMethodRevision = Schemas['WavelengthScanMethodRevision'];
export type ScanConfiguration = Schemas['MethodConfigurationScanMethodConfiguration'] & { methodType: 'Scan' };
export type ReferenceScanProfile = Schemas['ReferenceScanProfile'];
export type Lambda35PeakCapabilities = Schemas['Lambda35PeakCapabilities'];
export type CreateMethodPayload = Schemas['CreateMethodDraftRequest'];
export type SaveMethodDraftPayload = Schemas['SaveMethodDraftRequest'];
export type ValidateMethodPayload = Schemas['ValidateMethodDraftRequest'];
export type MethodFolder = Schemas['MethodFolderSummary'];
export type MethodLibraryPage = Schemas['MethodLibraryPage'];
export type MethodLibraryQuery = NonNullable<operations['BrowseMethodLibrary']['parameters']['query']>;
export type MethodFolderPermissions = Schemas['MethodFolderPermissions'];
export type MethodFolderDeleteImpact = Schemas['MethodFolderDeleteImpact'];
export type MethodArchivePreview = Schemas['MethodArchivePreview'];
export type ArchiveMethodRequest = Schemas['ArchiveMethodRequest'];
export type MethodLifecycleAction = 'lock' | 'unlock' | 'review' | 'approve';
export type MethodLifecycleEvent = Schemas['MethodLifecycleEvent'];
export type MethodLifecycleTransitionRequest = Schemas['MethodLifecycleTransitionRequest'];
export type MethodLifecycleTransitionResponse = Schemas['MethodLifecycleTransitionResponse'];
export type MethodLifecycleConflict = Schemas['MethodLifecycleConflict'];
export type MethodBaselineCorrectionSettings = Schemas['MethodBaselineCorrectionSettings'];
export type MethodOpticsSettings = Schemas['MethodOpticsSettings'];
export type MethodOutputOptionsSettings = Schemas['MethodOutputOptionsSettings'];
export type MethodSopSettings = Schemas['MethodSopSettings'];

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

function readIssues(value: unknown): MethodValidationIssue[] {
  if (!Array.isArray(value)) return [];
  const issues: MethodValidationIssue[] = [];
  for (const item of value) {
    if (
      isRecord(item) &&
      typeof item.field === 'string' &&
      typeof item.code === 'string' &&
      typeof item.message === 'string'
    ) {
      issues.push({ field: item.field, code: item.code, message: item.message, severity: typeof item.severity === 'string' ? item.severity : 'error' });
    }
  }
  return issues;
}

export class MethodCommandError extends Error {
  readonly code: string;
  readonly status: number;
  readonly issues: MethodValidationIssue[];
  readonly currentDraftVersion?: number;
  readonly currentDraft?: WavelengthScanMethodDetail;

  constructor(
    status: number,
    code: string,
    message: string,
    issues: MethodValidationIssue[] = [],
    currentDraftVersion?: number,
    currentDraft?: WavelengthScanMethodDetail,
  ) {
    super(message);
    this.name = 'MethodCommandError';
    this.status = status;
    this.code = code;
    this.issues = issues;
    this.currentDraftVersion = currentDraftVersion;
    this.currentDraft = currentDraft;
  }
}

function readAcknowledgedMethod(
  { data, response }: { data?: WavelengthScanMethodDetail; response?: Response }, requiresPair = false,
): WavelengthScanMethodDetail {
  const detail = requireData(data);
  if ((requiresPair || processingHasPeakThresholdPair(detail.configuration?.processing)) &&
      response?.headers.get(peakThresholdVersionHeader) !== '1') {
    throw new ProtocolError('This server cannot confirm support for separate peak thresholds.');
  }
  return detail;
}

async function runMethodCommand<T>(
  request: Promise<{ data?: T; response?: Response }>,
  read: (result: { data?: T; response?: Response }) => T = ({ data }) => requireData(data),
): Promise<T> {
  try {
    return read(await request);
  } catch (error) {
    if (error instanceof ApiError) {
      const extensions = error.problem?.extensions;
      if (error.status === 409 && typeof extensions?.currentDraftVersion === 'number') {
        const currentDraft = isRecord(extensions.currentDraft)
          ? (extensions.currentDraft as unknown as WavelengthScanMethodDetail)
          : isRecord(extensions.currentMethod)
            ? (extensions.currentMethod as unknown as WavelengthScanMethodDetail)
            : undefined;
        throw new MethodCommandError(
          error.status,
          error.code,
          error.problem?.message ?? i18n.t('methods:api.draftVersionConflict', { version: extensions.currentDraftVersion }),
          [],
          extensions.currentDraftVersion,
          currentDraft,
        );
      }

      if (error.status === 400) {
        const issues = readIssues(extensions?.issues);
        if (issues.length > 0) {
          throw new MethodCommandError(
            error.status,
            error.code,
            issues[0].message,
            issues,
          );
        }
      }
    }
    throw error;
  }
}

async function withReceipt<T>(write: () => Promise<T>, readOriginal: () => Promise<T>): Promise<T> {
  try {
    return await write();
  } catch (error) {
    // A network loss or unreadable success body leaves the server outcome unknown.
    // Never re-POST here. The document can still retry the same request ID if lookup is unavailable.
    const uncertain = error instanceof ProtocolError || error instanceof TransportError &&
      (error.kind === 'network' || error.kind === 'timeout');
    if (uncertain) {
      try { return await readOriginal(); } catch { /* no confirmed outcome */ }
    }
    throw error;
  }
}

const preparationHeaders = { 'X-FlowPilot-Quant-Preparation': '1', 'X-FlowPilot-Quant-Dilution': '1' };
const methodEditorHeaders = { ...preparationHeaders, ...peakThresholdHeaders };

export function createMethodApiClient(http: ApiHttpClient = createApiClient()) {
  const getCreateReceipt = (requestId: string, requiresPair = false) =>
    runMethodCommand(http.GET('/api/methods/commands/create/{requestId}', { headers: methodEditorHeaders, params: { path: { requestId } } }),
      (result) => readAcknowledgedMethod(result, requiresPair));
  const getPublishReceipt = (requestId: string) =>
    runMethodCommand(http.GET('/api/methods/commands/publish/{requestId}', { params: { path: { requestId } } }));

  const getCapabilities = async (): Promise<Lambda35PeakCapabilities> => {
    const { data } = await http.GET('/api/methods/capabilities/lambda35-peak', { headers: peakThresholdHeaders });
    return requireData(data);
  };
  async function requirePeakThresholdCapability() {
    const capabilities = await getCapabilities();
    if (capabilities.scanPeakThresholdPairVersion !== 1) {
      throw new MethodCommandError(400, 'MethodPeakThresholdsClientUnsupported',
        'This server cannot save drafts with separate peak thresholds.');
    }
  }

  return {
    getCreateReceipt,
    getPublishReceipt,
    getCapabilities,
    getReferenceScanProfile: async (instrumentModel: string): Promise<ReferenceScanProfile> =>
      runMethodCommand(http.GET('/api/methods/capabilities/reference-scan', { params: { query: { instrumentModel } } })),
    list: async (query?: string): Promise<WavelengthScanMethodSummary[]> => {
      const trimmed = query?.trim();
      const { data } = await http.GET('/api/methods', trimmed ? { params: { query: { query: trimmed } } } : undefined);
      return requireData(data);
    },
    browseLibrary: async (query: MethodLibraryQuery): Promise<MethodLibraryPage> =>
      runMethodCommand(http.GET('/api/methods/library', { params: { query } })),
    restoreMethod: async (methodId: string, body: Schemas['RestoreMethodRequest']) => {
      await http.POST('/api/methods/{methodId}/restore', { params: { path: { methodId } }, body });
    },
    deleteUnpublished: async (methodId: string, expectedLibraryVersion: number) => {
      await http.DELETE('/api/methods/{methodId}/unpublished', { params: { path: { methodId }, query: { expectedLibraryVersion } } });
    },
    moveMethods: async (body: Schemas['MoveMethodsRequest']) => {
      await http.POST('/api/methods/move', { body });
    },
    setFavorite: async (methodId: string, isFavorite: boolean): Promise<void> => {
      await http.PUT('/api/methods/{methodId}/favorite', { params: { path: { methodId } }, body: { isFavorite } });
    },
    methodCapabilities: async (): Promise<Schemas['MethodCapability'][]> =>
      runMethodCommand(http.GET('/api/methods/capabilities')),
    listFolders: async (): Promise<MethodFolder[]> => runMethodCommand(http.GET('/api/methods/folders')),
    createFolder: async (name: string, parentFolderId: string | null): Promise<MethodFolder> =>
      runMethodCommand(http.POST('/api/methods/folders', { body: { name, parentFolderId } })),
    renameFolder: async (folderId: string, name: string, expectedLibraryVersion: number): Promise<MethodFolder> =>
      runMethodCommand(http.PUT('/api/methods/folders/{folderId}', { params: { path: { folderId } }, body: { name, expectedLibraryVersion } })),
    moveFolder: async (folderId: string, parentFolderId: string | null, expectedLibraryVersion: number): Promise<MethodFolder> =>
      runMethodCommand(http.PUT('/api/methods/folders/{folderId}/parent', { params: { path: { folderId } }, body: { parentFolderId, expectedLibraryVersion } })),
    getFolderPermissions: async (): Promise<MethodFolderPermissions> =>
      runMethodCommand(http.GET('/api/methods/folders/permissions')),
    getFolderDeleteImpact: async (folderId: string): Promise<MethodFolderDeleteImpact> =>
      runMethodCommand(http.GET('/api/methods/folders/{folderId}/deletion-preview', { params: { path: { folderId } } })),
    deleteFolder: async (folderId: string, reassignFolderId: string | null, expectedImpact: MethodFolderDeleteImpact): Promise<MethodFolderDeleteImpact> =>
      runMethodCommand(http.DELETE('/api/methods/folders/{folderId}', { params: { path: { folderId } }, body: { reassignFolderId, expectedImpact } })),
    editRevision: async (methodId: string, body: Schemas['EditRevisionRequest']): Promise<void> => {
      await http.POST('/api/methods/{methodId}/draft/from-revision', { params: { path: { methodId } }, body });
    },
    discardDraft: async (methodId: string, body: Schemas['DiscardDraftRequest']): Promise<void> => {
      await http.POST('/api/methods/{methodId}/draft/discard', { params: { path: { methodId } }, body });
    },
    getMethodArchivePreview: async (methodId: string): Promise<MethodArchivePreview> =>
      runMethodCommand(http.GET('/api/methods/{methodId}/archive-preview', { params: { path: { methodId } } })),
    archiveMethod: async (methodId: string, body: ArchiveMethodRequest): Promise<Schemas['MethodArchiveReceipt']> =>
      runMethodCommand(http.DELETE('/api/methods/{methodId}', { params: { path: { methodId } }, body })),
    moveMethod: async (methodId: string, folderId: string | null, expectedLibraryVersion: number): Promise<WavelengthScanMethodSummary> =>
      runMethodCommand(http.PUT('/api/methods/{methodId}/folder', { params: { path: { methodId } }, body: { folderId, expectedLibraryVersion } })),
    create: async (payload: CreateMethodPayload, onDirectPost?: (detail: WavelengthScanMethodDetail) => void,
      preparedCopyVersion?: 4 | 5 | 6): Promise<WavelengthScanMethodDetail> => {
      const requiresPair = processingHasPeakThresholdPair(payload.configuration?.processing);
      if (requiresPair) await requirePeakThresholdCapability();
      const template = payload.configuration.sampleTemplate;
      const copyOperation = payload.origin?.operation;
      const headers = preparedCopyVersion ? { ...methodEditorHeaders, 'X-FlowPilot-Prepared-Sample-Save-As': String(preparedCopyVersion) }
        : (copyOperation === 'Clone' || copyOperation === 'SaveAs') && isManualDormantConcentration(template)
        ? { ...methodEditorHeaders, 'X-FlowPilot-Manual-Dormant-Copy': '1' }
        : copyOperation === 'SaveAs' && hasSamplePreparation(template) && template?.preparationMode !== 'Concentration'
        ? { ...methodEditorHeaders, 'X-FlowPilot-Prepared-Sample-Save-As': payload.preparedQuantEdits ? '3' : payload.preparedCalibrationEdits ? '2' : '1' }
        : methodEditorHeaders;
      return withReceipt(
        () => runMethodCommand(http.POST('/api/methods', { headers, body: payload, bodySerializer: () => serializeScanningQuantDraft(payload) }),
          (result) => {
            const detail = readAcknowledgedMethod(result, requiresPair);
            if (result.response?.status === 201) onDirectPost?.(detail);
            return detail;
          }),
        () => getCreateReceipt(payload.requestId, requiresPair),
      );
    },
    getMethod: async (methodId: string): Promise<WavelengthScanMethodDetail> =>
      runMethodCommand(http.GET('/api/methods/{methodId}', { headers: methodEditorHeaders, params: { path: { methodId } } }),
        readAcknowledgedMethod),
    saveDraft: async (methodId: string, payload: SaveMethodDraftPayload, existingPair = false): Promise<WavelengthScanMethodDetail> => {
      const requiresPair = existingPair || processingHasPeakThresholdPair(payload.configuration?.processing);
      if (requiresPair) await requirePeakThresholdCapability();
      return runMethodCommand(http.PUT('/api/methods/{methodId}/draft', {
        headers: methodEditorHeaders, params: { path: { methodId } },
        body: payload, bodySerializer: () => serializeScanningQuantDraft(payload),
      }), (result) => readAcknowledgedMethod(result, requiresPair));
    },
    validate: async (methodId: string, payload: ValidateMethodPayload): Promise<MethodValidationResult> => {
      const options = { headers: methodEditorHeaders, body: payload, bodySerializer: () => serializeScanningQuantDraft(payload) };
      return runMethodCommand(methodId
        ? http.POST('/api/methods/{methodId}/validate', { ...options, params: { path: { methodId } } })
        : http.POST('/api/methods/validate', options), ({ data, response }) => {
          if (processingHasPeakThresholdPair(payload.configuration?.processing) &&
              response?.headers.get(peakThresholdVersionHeader) !== '1') {
            throw new ProtocolError('This server cannot validate drafts with separate peak thresholds.');
          }
          return requireData(data);
        });
    },
    previewScan: async (payload: ValidateMethodPayload, signal: AbortSignal): Promise<MethodValidationResult> =>
      runMethodCommand(http.POST('/api/methods/validate', { body: payload, signal, bodySerializer: () => serializeScanningQuantDraft(payload) })),
    previewCalibration: async (payload: ValidateMethodPayload, signal: AbortSignal): Promise<MethodValidationResult> =>
      runMethodCommand(http.POST('/api/methods/validate', { headers: methodEditorHeaders, body: payload, signal, bodySerializer: () => serializeScanningQuantDraft(payload) })),
    publish: async (methodId: string, expectedDraftVersion: number, requestId: string, expectedLibraryVersion?: number | null): Promise<WavelengthScanMethodRevision> =>
      withReceipt(
        () => runMethodCommand(http.POST('/api/methods/{methodId}/revisions', {
          headers: methodEditorHeaders, params: { path: { methodId } }, body: { expectedDraftVersion, requestId, expectedLibraryVersion },
        })),
        () => getPublishReceipt(requestId),
      ),
    listRevisions: async (): Promise<WavelengthScanMethodRevisionSummary[]> => {
      const { data } = await http.GET('/api/methods/revisions');
      return requireData(data);
    },
    getRevision: async (revisionId: string): Promise<WavelengthScanMethodRevision> => {
      const { data } = await http.GET('/api/methods/revisions/{revisionId}', {
        params: { path: { revisionId } },
      });
      return requireData(data);
    },
    transitionLifecycle: async (
      methodId: string,
      payload: MethodLifecycleTransitionRequest,
    ): Promise<MethodLifecycleTransitionResponse> =>
      runMethodCommand(http.POST('/api/methods/{methodId}/lifecycle', {
        params: { path: { methodId } },
        body: payload,
      })),
    listLifecycleEvents: async (methodId: string): Promise<MethodLifecycleEvent[]> =>
      runMethodCommand(http.GET('/api/methods/{methodId}/lifecycle-events', {
        params: { path: { methodId } },
      })),
  };
}

type FullMethodApiClient = ReturnType<typeof createMethodApiClient>;
type OptionalMethodCommands = 'restoreMethod' | 'deleteUnpublished' | 'moveMethods' | 'methodCapabilities' | 'editRevision' | 'discardDraft' | 'getCreateReceipt' | 'getPublishReceipt' | 'browseLibrary' | 'setFavorite' | 'listFolders' | 'createFolder' | 'renameFolder' | 'moveFolder' | 'getFolderPermissions' | 'getFolderDeleteImpact' | 'deleteFolder' | 'moveMethod' | 'getReferenceScanProfile' | 'getMethodArchivePreview' | 'archiveMethod' | 'previewScan' | 'previewCalibration' | 'transitionLifecycle' | 'listLifecycleEvents';
export type MethodApiClient = Omit<FullMethodApiClient, OptionalMethodCommands> & Partial<Pick<FullMethodApiClient, OptionalMethodCommands>>;
