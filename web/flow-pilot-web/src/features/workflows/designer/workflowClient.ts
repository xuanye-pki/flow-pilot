import { createJsonRequester } from '../../../infrastructure/http/jsonRequest';
import type { WorkflowBinding, WorkflowDefinition } from './workflowSchema';

export interface WorkflowIssue {
  code: string;
  message: string;
  nodeId?: string | null;
  edgeId?: string | null;
  binding?: WorkflowBinding | null;
}

export interface WorkflowRevisionSummary {
  revisionId: string;
  definitionId: string;
  revisionNumber: number;
  draftVersion: number;
  publishedAtUtc: string;
}

export interface WorkflowContent {
  definition: WorkflowDefinition;
  positions: Record<string, { x: number; y: number }>;
}

export interface WorkflowDraftResponse extends WorkflowContent {
  version: number;
  latestRevision: WorkflowRevisionSummary | null;
}

export class WorkflowCommandError extends Error {
  readonly issues: WorkflowIssue[];
  readonly currentVersion?: number;

  constructor(issues: WorkflowIssue[], currentVersion?: number) {
    super(currentVersion === undefined
      ? '工作流定义需要修正。'
      : '草稿版本冲突。服务器已有版本 ' + currentVersion + '，本页修改已保留。');
    this.issues = issues;
    this.currentVersion = currentVersion;
  }
}

export function createWorkflowClient(fetchImpl: typeof fetch = fetch) {
  const request = createJsonRequester(async (input, init) => {
    const response = await fetchImpl(input, init);
    if (response.status === 400 || response.status === 409) {
      const body = await response.clone().json().catch(() => undefined) as {
        code?: string;
        issues?: WorkflowIssue[];
        currentVersion?: number;
      } | undefined;
      if (body?.code === 'InvalidWorkflowDefinition' || body?.code === 'WorkflowDraftVersionConflict') {
        throw new WorkflowCommandError(body.issues ?? [], body.currentVersion);
      }
    }
    return response;
  });

  const base = '/api/workflows/chianti';
  return {
    getDraft: () => request<WorkflowDraftResponse>(base + '/draft'),
    saveDraft: (content: WorkflowContent, expectedVersion: number) =>
      request<WorkflowDraftResponse>(base + '/draft', { method: 'PUT', body: JSON.stringify({ ...content, expectedVersion }) }),
    validate: (definition: WorkflowDefinition) =>
      request<{ issues: WorkflowIssue[] }>(base + '/validate', { method: 'POST', body: JSON.stringify(definition) }),
    publish: (expectedVersion: number) =>
      request<WorkflowRevisionSummary>(base + '/revisions', { method: 'POST', body: JSON.stringify({ expectedVersion }) }),
  };
}

export type WorkflowClient = ReturnType<typeof createWorkflowClient>;
