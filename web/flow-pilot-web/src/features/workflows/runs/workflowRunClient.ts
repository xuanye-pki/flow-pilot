import { requireData } from '../../../infrastructure/http/apiError';
import { createApiClient } from '../../../infrastructure/http/client';
import type { components } from '../../../infrastructure/http/generated/schema';

type Schemas = components['schemas'];
export type WorkflowRun = Schemas['WorkflowRun'];
export type WorkflowRunSummary = Schemas['WorkflowRunSummary'];
export type WorkflowScanTarget = Schemas['WorkflowScanTarget'];
export type WorkflowColourResult = Schemas['ColourIntensityCalculation'];
export type WorkflowRegistrationRecord = Schemas['WorkflowRegistrationRecord'];
export type WorkflowRunWait = Schemas['WorkflowRunWait'];
export type WorkflowSampleInputSubmission = Schemas['WorkflowSampleInputSubmission'];
export type WorkflowFormulaTrace = Schemas['WorkflowFormulaTrace'];
export type WorkflowExecutionFormulaTrace = Schemas['WorkflowExecutionFormulaTrace'];
export type WorkflowRegisteredStep = Schemas['WorkflowRegisteredStep'];

async function dataFrom<T>(response: Promise<{ data?: T }>): Promise<T> {
  return requireData((await response).data);
}

export function createWorkflowRunClient(http = createApiClient()) {
  return {
    listSamples: (signal: AbortSignal) => dataFrom(http.GET('/api/samples', { signal })),
    createSample: (name: string) => dataFrom(http.POST('/api/samples', { body: { name } })),
    listRevisions: (signal: AbortSignal) => dataFrom(http.GET('/api/workflows/chianti/revisions', { signal })),
    listRuns: (signal: AbortSignal) => dataFrom(http.GET('/api/workflows/chianti/runs', { signal })),
    start: (sampleId: string, revisionId: string) => dataFrom(http.POST('/api/workflows/chianti/runs', {
      body: { sampleId, revisionId },
    })),
    get: (runId: string, signal: AbortSignal) => dataFrom(http.GET('/api/workflows/chianti/runs/{runId}', {
      params: { path: { runId } }, signal,
    })),
    getRevision: (revisionId: string, signal: AbortSignal) =>
      dataFrom(http.GET('/api/workflows/chianti/revisions/{revisionId}', {
        params: { path: { revisionId } }, signal,
      })),
    getNodeFormulaTrace: (runId: string, nodeId: string, signal: AbortSignal) =>
      dataFrom(http.GET('/api/workflows/chianti/runs/{runId}/nodes/{nodeId}/formula-trace', {
        params: { path: { runId, nodeId } }, signal,
      })),
    getResultFormulaTrace: (runId: string, calculationId: string, stepNumber: number, signal: AbortSignal) =>
      dataFrom(http.GET('/api/workflows/chianti/runs/{runId}/results/{calculationId}/steps/{stepNumber}/formula-trace', {
        params: { path: { runId, calculationId, stepNumber } }, signal,
      })),
    getResult: (runId: string, signal: AbortSignal) => dataFrom(http.GET('/api/workflows/chianti/runs/{runId}/result', {
      params: { path: { runId } }, signal,
    })),
    getResults: (runId: string, signal: AbortSignal) => dataFrom(http.GET('/api/workflows/chianti/runs/{runId}/results', {
      params: { path: { runId } }, signal,
    })),
    getScanTarget: (signal: AbortSignal) => dataFrom(http.GET('/api/workflows/chianti/runs/scan-target', { signal })),
    confirm: (runId: string, waitId: string, responseKey: string, operatorName: string, instrumentId?: string,
      sampleInput?: WorkflowSampleInputSubmission) =>
      dataFrom(http.POST('/api/workflows/chianti/runs/{runId}/waits/{waitId}/confirm', {
        params: { path: { runId, waitId } }, body: { responseKey, operatorName, instrumentId, sampleInput },
      })),
    beginScan: (runId: string, instrumentId: string) =>
      dataFrom(http.POST('/api/workflows/chianti/runs/{runId}/scan', {
        params: { path: { runId } }, body: { instrumentId },
      })),
  };
}

export type WorkflowRunClient = ReturnType<typeof createWorkflowRunClient>;
