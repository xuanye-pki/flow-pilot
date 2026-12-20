import { ApiError, ProtocolError, requireData, TransportError } from '../../infrastructure/http/apiError';
import { createApiClient, type ApiHttpClient } from '../../infrastructure/http/client';
import type { components, operations } from '../../infrastructure/http/generated/schema';
import { serializeScanningQuantDraft } from './scanningQuantDraft';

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

async function runMethodCommand<T>(request: Promise<{ data?: T }>): Promise<T> {
  try {
    const { data } = await request;
    return requireData(data);
  } catch (error) {
    if (error instanceof ApiError) {
      const extensions = error.problem?.extensions;
      if (error.status === 409 && typeof extensions?.currentDraftVersion === 'number') {
        const currentDraft = isRecord(extensions.currentDraft)
          ? (extensions.currentDraft as unknown as WavelengthScanMethodDetail)
          : undefined;
        throw new MethodCommandError(
          error.status,
          error.code,
          `草稿版本已过期（服务器当前草稿版本 ${extensions.currentDraftVersion}）。当前编辑已保留，请先核对服务器版本或重新打开后再操作。`,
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

export function createMethodApiClient(http: ApiHttpClient = createApiClient()) {
  const getCreateReceipt = (requestId: string) =>
    runMethodCommand(http.GET('/api/methods/commands/create/{requestId}', { headers: preparationHeaders, params: { path: { requestId } } }));
  const getPublishReceipt = (requestId: string) =>
    runMethodCommand(http.GET('/api/methods/commands/publish/{requestId}', { params: { path: { requestId } } }));

  return {
    getCreateReceipt,
    getPublishReceipt,
    getCapabilities: async (): Promise<Lambda35PeakCapabilities> => {
      const { data } = await http.GET('/api/methods/capabilities/lambda35-peak');
      return requireData(data);
    },
    getReferenceScanProfile: async (instrumentModel: string): Promise<ReferenceScanProfile> =>
      runMethodCommand(http.GET('/api/methods/capabilities/reference-scan', { params: { query: { instrumentModel } } })),
    list: async (query?: string): Promise<WavelengthScanMethodSummary[]> => {
      const trimmed = query?.trim();
      const { data } = await http.GET('/api/methods', trimmed ? { params: { query: { query: trimmed } } } : undefined);
      return requireData(data);
    },
    browseLibrary: async (query: MethodLibraryQuery): Promise<MethodLibraryPage> =>
      runMethodCommand(http.GET('/api/methods/library', { params: { query } })),
    setFavorite: async (methodId: string, isFavorite: boolean): Promise<void> => {
      await http.PUT('/api/methods/{methodId}/favorite', { params: { path: { methodId } }, body: { isFavorite } });
    },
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
    getMethodArchivePreview: async (methodId: string): Promise<MethodArchivePreview> =>
      runMethodCommand(http.GET('/api/methods/{methodId}/archive-preview', { params: { path: { methodId } } })),
    archiveMethod: async (methodId: string, body: ArchiveMethodRequest): Promise<Schemas['MethodArchiveReceipt']> =>
      runMethodCommand(http.DELETE('/api/methods/{methodId}', { params: { path: { methodId } }, body })),
    moveMethod: async (methodId: string, folderId: string | null, expectedLibraryVersion: number): Promise<WavelengthScanMethodSummary> =>
      runMethodCommand(http.PUT('/api/methods/{methodId}/folder', { params: { path: { methodId } }, body: { folderId, expectedLibraryVersion } })),
    create: async (payload: CreateMethodPayload): Promise<WavelengthScanMethodDetail> =>
      withReceipt(
        () => runMethodCommand(http.POST('/api/methods', { headers: preparationHeaders, body: payload, bodySerializer: () => serializeScanningQuantDraft(payload) })),
        () => getCreateReceipt(payload.requestId),
      ),
    getMethod: async (methodId: string): Promise<WavelengthScanMethodDetail> => {
      const { data } = await http.GET('/api/methods/{methodId}', { headers: preparationHeaders, params: { path: { methodId } } });
      return requireData(data);
    },
    saveDraft: async (methodId: string, payload: SaveMethodDraftPayload): Promise<WavelengthScanMethodDetail> =>
      runMethodCommand(http.PUT('/api/methods/{methodId}/draft', {
        headers: preparationHeaders, params: { path: { methodId } },
        body: payload, bodySerializer: () => serializeScanningQuantDraft(payload),
      })),
    validate: async (methodId: string, payload: ValidateMethodPayload): Promise<MethodValidationResult> =>
      methodId
        ? runMethodCommand(http.POST('/api/methods/{methodId}/validate', {
            headers: preparationHeaders, params: { path: { methodId } }, body: payload, bodySerializer: () => serializeScanningQuantDraft(payload),
          }))
        : runMethodCommand(http.POST('/api/methods/validate', { headers: preparationHeaders, body: payload, bodySerializer: () => serializeScanningQuantDraft(payload) })),
    previewScan: async (payload: ValidateMethodPayload, signal: AbortSignal): Promise<MethodValidationResult> =>
      runMethodCommand(http.POST('/api/methods/validate', { body: payload, signal, bodySerializer: () => serializeScanningQuantDraft(payload) })),
    previewCalibration: async (payload: ValidateMethodPayload, signal: AbortSignal): Promise<MethodValidationResult> =>
      runMethodCommand(http.POST('/api/methods/validate', { headers: preparationHeaders, body: payload, signal, bodySerializer: () => serializeScanningQuantDraft(payload) })),
    publish: async (methodId: string, expectedDraftVersion: number, requestId: string): Promise<WavelengthScanMethodRevision> =>
      withReceipt(
        () => runMethodCommand(http.POST('/api/methods/{methodId}/revisions', {
          headers: preparationHeaders, params: { path: { methodId } }, body: { expectedDraftVersion, requestId },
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
  };
}

type FullMethodApiClient = ReturnType<typeof createMethodApiClient>;
type OptionalMethodCommands = 'getCreateReceipt' | 'getPublishReceipt' | 'browseLibrary' | 'setFavorite' | 'listFolders' | 'createFolder' | 'renameFolder' | 'moveFolder' | 'getFolderPermissions' | 'getFolderDeleteImpact' | 'deleteFolder' | 'moveMethod' | 'getReferenceScanProfile' | 'getMethodArchivePreview' | 'archiveMethod' | 'previewScan' | 'previewCalibration';
export type MethodApiClient = Omit<FullMethodApiClient, OptionalMethodCommands> & Partial<Pick<FullMethodApiClient, OptionalMethodCommands>>;
