import { z } from 'zod';
import { ApiError, ProtocolError, requireData } from '../../../infrastructure/http/apiError';
import { createApiClient, type ApiHttpClient } from '../../../infrastructure/http/client';
import type { components } from '../../../infrastructure/http/generated/schema';
import { i18n } from '../../../shared/i18n';
import { chiantiDefinition, type WorkflowDefinition, type WorkflowNode } from './workflowSchema';

type Schemas = components['schemas'];
export type WorkflowIssue = Schemas['WorkflowIssue'];
export type WorkflowRevisionSummary = Schemas['WorkflowRevisionSummary'];
export type WorkflowRevision = Schemas['WorkflowRevision'];
export type MethodRevisionSummary = Schemas['WavelengthScanMethodRevisionSummary'];
export type PublishedProcessingConfigSummary = Schemas['PublishedProcessingConfigSummary'];
export type WorkflowContent = Pick<Schemas['WorkflowDraft'], 'positions'> & { definition: WorkflowDefinition };
export type WorkflowDraftResponse = Omit<Schemas['WorkflowDraft'], 'definition'> & WorkflowContent;

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

const isNumber = (value: unknown): value is number =>
  typeof value === 'number' && Number.isFinite(value);

const formulaSchema = z.strictObject({
  spectrumName: z.string().default('Spectrum'),
  numericVariables: z.array(z.strictObject({
    name: z.string(), type: z.literal('number'), unit: z.string().nullish(),
  })),
  steps: z.array(z.strictObject({
    name: z.string(), expression: z.string(), unit: z.string().nullish(), registerResult: z.boolean(),
  })),
});

function readNode(nodeData: Schemas['WorkflowNode']): WorkflowNode {
  const { typeId, config: raw, ...node } = nodeData;
  const config: unknown = raw;
  if (isRecord(config)) {
    switch (typeId) {
      case 'manual.confirm': {
        const { instruction, role } = config;
        if (typeof instruction === 'string' && (role === undefined || role === 'preparation' || role === 'review')) {
          return { ...node, typeId, config: role === undefined ? { instruction } : { instruction, role } };
        }
        break;
      }
      case 'measurement.scan': {
        const { methodRevisionId } = config;
        if (methodRevisionId === null || typeof methodRevisionId === 'string') {
          return { ...node, typeId, config: { methodRevisionId } };
        }
        break;
      }
      case 'processing.scientific': {
        const formula = formulaSchema.safeParse(config);
        if (formula.success) return { ...node, typeId, config: formula.data };
        const { configId, pathlengthMm } = config;
        if (Object.keys(config).length === 2 && (configId === null || typeof configId === 'string') && isNumber(pathlengthMm)) {
          return { ...node, typeId, config: { configId, pathlengthMm } };
        }
        break;
      }
      case 'result.register':
        return { ...node, typeId, config: {} };
    }
  }
  throw new ProtocolError('Unsupported workflow node configuration');
}

function readDraft(draft: Schemas['WorkflowDraft']): WorkflowDraftResponse {
  const { definition } = draft;
  if (definition.schemaVersion !== 1 || definition.definitionId !== chiantiDefinition.definitionId) {
    throw new ProtocolError('Unsupported workflow definition');
  }
  return {
    ...draft,
    definition: { ...definition, schemaVersion: 1, nodes: definition.nodes.map(readNode) },
  };
}

function readPort(value: unknown): Schemas['WorkflowPortReference'] | undefined {
  if (isRecord(value) && typeof value.nodeId === 'string' && typeof value.portId === 'string') {
    return { nodeId: value.nodeId, portId: value.portId };
  }
  return undefined;
}

function readIssues(value: unknown): WorkflowIssue[] {
  if (!Array.isArray(value)) return [];
  const issues: WorkflowIssue[] = [];
  for (const issue of value) {
    if (!isRecord(issue) || typeof issue.code !== 'string' || typeof issue.message !== 'string') continue;
    const from = isRecord(issue.binding) ? readPort(issue.binding.from) : undefined;
    const to = isRecord(issue.binding) ? readPort(issue.binding.to) : undefined;
    issues.push({
      code: issue.code,
      message: issue.message,
      nodeId: typeof issue.nodeId === 'string' ? issue.nodeId : undefined,
      edgeId: typeof issue.edgeId === 'string' ? issue.edgeId : undefined,
      binding: from && to ? { from, to } : undefined,
      stepNumber: isNumber(issue.stepNumber) ? issue.stepNumber : undefined,
      variableRow: isNumber(issue.variableRow) ? issue.variableRow : undefined,
      field: typeof issue.field === 'string' ? issue.field : undefined,
      start: isNumber(issue.start) ? issue.start : undefined,
      length: isNumber(issue.length) ? issue.length : undefined,
    });
  }
  return issues;
}

export class WorkflowCommandError extends Error {
  readonly issues: WorkflowIssue[];

  constructor(issues: WorkflowIssue[], currentVersion?: number) {
    super(currentVersion === undefined
      ? i18n.t('workflows:client.definitionNeedsFix')
      : i18n.t('workflows:client.draftVersionConflict', { version: currentVersion }));
    this.issues = issues;
  }
}

async function workflowCommand<T>(request: Promise<{ data?: T }>): Promise<T> {
  try {
    const { data } = await request;
    return requireData(data);
  } catch (error) {
    if (error instanceof ApiError) {
      const extensions = error.problem?.extensions;
      if (error.status === 409 && error.code === 'WorkflowDraftVersionConflict' && isNumber(extensions?.currentVersion)) {
        throw new WorkflowCommandError([], extensions.currentVersion);
      }
      if (error.status === 400 && error.code === 'InvalidWorkflowDefinition') {
        throw new WorkflowCommandError(readIssues(extensions?.issues));
      }
    }
    throw error;
  }
}

export function createWorkflowClient(http: ApiHttpClient = createApiClient()) {
  return {
    getDraft: async () => {
      const { data } = await http.GET('/api/workflows/chianti/draft');
      return readDraft(requireData(data));
    },
    saveDraft: async (content: WorkflowContent, expectedVersion: number) =>
      readDraft(await workflowCommand(http.PUT('/api/workflows/chianti/draft', { body: { ...content, expectedVersion } }))),
    validate: (definition: WorkflowDefinition) =>
      workflowCommand(http.POST('/api/workflows/chianti/validate', { body: definition })),
    publish: (expectedVersion: number) =>
      workflowCommand(http.POST('/api/workflows/chianti/revisions', { body: { expectedVersion } })),
    listRevisions: () => workflowCommand(http.GET('/api/workflows/chianti/revisions')),
    getRevision: (revisionId: string) => workflowCommand(http.GET('/api/workflows/chianti/revisions/{revisionId}', {
      params: { path: { revisionId } },
    })),
    listMethodRevisions: async () => {
      const { data } = await http.GET('/api/methods/revisions');
      return requireData(data);
    },
    listProcessingConfigs: async () => {
      const { data } = await http.GET('/api/scientific-calculations/configs');
      return requireData(data);
    },
  };
}

type Client = ReturnType<typeof createWorkflowClient>;
export type WorkflowClient = Omit<Client, 'listRevisions' | 'getRevision'> & Partial<Pick<Client, 'listRevisions' | 'getRevision'>>;
