import { vi } from 'vitest';
import type { MethodApiClient } from './methodApi';

export const defaultFakeMethodCapabilities = ['Lambda 35 Peak', 'Lambda 365+', 'Lambda 365'].flatMap(instrumentModel =>
  ['Scan', 'WavelengthProgram', 'TimeDrive', 'ScanningQuant', 'WavelengthQuant',
    ...(instrumentModel === 'Lambda 365+' ? ['ThermalDenaturation'] : [])]
    .map(methodType => ({
      instrumentModel,
      instrumentTier: instrumentModel === 'Lambda 35 Peak' ? 'peak' : 'plus',
      methodType,
      preProcess: [],
      postProcess: [],
      maxSteps: 10,
    })),
);

export function createFakeMethodApi(overrides: Partial<MethodApiClient> = {}): MethodApiClient {
  return {
    getCreateReceipt: vi.fn(),
    getPublishReceipt: vi.fn(),
    getCapabilities: vi.fn(),
    getReferenceScanProfile: vi.fn(),
    list: vi.fn(async () => []),
    browseLibrary: vi.fn(),
    restoreMethod: vi.fn(async () => undefined),
    deleteUnpublished: vi.fn(async () => undefined),
    moveMethods: vi.fn(async () => undefined),
    setFavorite: vi.fn(async () => undefined),
    methodCapabilities: vi.fn(async () => defaultFakeMethodCapabilities),
    listFolders: vi.fn(async () => []),
    createFolder: vi.fn(),
    renameFolder: vi.fn(),
    moveFolder: vi.fn(),
    getFolderPermissions: vi.fn(async () => ({ canDelete: false })),
    getFolderDeleteImpact: vi.fn(),
    deleteFolder: vi.fn(),
    editRevision: vi.fn(async () => undefined),
    discardDraft: vi.fn(async () => undefined),
    getMethodArchivePreview: vi.fn(),
    archiveMethod: vi.fn(),
    moveMethod: vi.fn(),
    create: vi.fn(),
    getMethod: vi.fn(),
    saveDraft: vi.fn(),
    validate: vi.fn(),
    previewScan: vi.fn(),
    previewCalibration: vi.fn(),
    publish: vi.fn(),
    listRevisions: vi.fn(async () => []),
    getRevision: vi.fn(),
    transitionLifecycle: vi.fn(),
    listLifecycleEvents: vi.fn(async () => []),
    ...overrides,
  };
}
