import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { createApiClient } from '../../../infrastructure/http/client';
import type { components } from '../../../infrastructure/http/generated/schema';
import { WorkflowRunDetails } from './WorkflowRuns';
import { createWorkflowRunClient } from './workflowRunClient';

const root = '/api/workflows/chianti';
const revision = {
  revisionId: 'published-v2', definitionId: 'chianti', revisionNumber: 2, draftVersion: 3,
  publishedAtUtc: '2026-12-10T00:00:00Z',
};
const version = {
  processorId: 'equation', processorVersion: 'processor-v2', parserVersion: 'parser-v2',
  expressionSemanticsVersion: 'semantics-v2',
  functions: [{ name: 'YVal', arity: 1, version: 'function-v2' }],
};
const trace: components['schemas']['WorkflowExecutionFormulaTrace'] = {
  nodeId: 'calculate', status: 'Completed', formulaRevision: 'frozen-v2',
  formatVersion: 2, numericPolicy: 'strict', frozenVersion: version,
  spectrum: { name: 'Spectrum', type: 'spectrum', unit: 'Abs', sourceNodeId: 'scan', sourcePortId: 'spectrum-out' },
  sampleFields: [{ name: 'PathLength', type: 'number', unit: 'mm', source: 'sampleRow', fieldName: 'PathLength' }],
  steps: [
    { name: 'A420', expression: 'YVal(420)', unit: 'Abs', registerResult: false },
    { name: 'Factor', expression: '10 / [PathLength]', unit: '', registerResult: false },
    { name: 'Hue', expression: '[A420] / [A520]', unit: null, registerResult: true },
  ],
  actualInputs: [{ name: 'PathLength', unit: 'mm', value: 1 }],
  executedVersions: Array.from({ length: 3 }, () => ({ ...version, processorVersion: 'executed-v2' })),
  methodBinding: null,
};
const calculate = {
  id: 'calculate', title: 'Wine metric calculation', typeId: 'processing.scientific', typeVersion: '2', processing: {},
};

function runFixture(runId: string, status = 'Completed') {
  return {
    runId, status, sample: { sampleId: 'sample', name: runId }, workflowTitle: 'Chianti', revision,
    currentStep: { id: 'register', title: 'Result registration', typeId: 'result.register', typeVersion: '1' },
    preparation: null, startedAtUtc: '2026-12-11T00:00:00Z',
  };
}

function requestPath(request: RequestInfo | URL) {
  return new URL(request instanceof Request ? request.url : String(request)).pathname;
}

function renderRun(respond: (path: string) => Response | Promise<Response>, runId = 'run-1') {
  const fetch = vi.fn(async (request: RequestInfo | URL) =>
    respond(requestPath(request)));
  const http = createApiClient({ fetchImpl: fetch });
  const client = createWorkflowRunClient(http);
  const query = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const page = (id: string) => <QueryClientProvider client={query}>
    <WorkflowRunDetails client={client} runId={id} />
  </QueryClientProvider>;
  const view = render(page(runId));
  return { fetch, user: userEvent.setup(), switchRun: (id: string) => view.rerender(page(id)) };
}

it('opens the read-only node trace independently of a forbidden full result', async () => {
  const { fetch, user } = renderRun((path) => {
    switch (path) {
      case `${root}/runs/run-1`: return Response.json(runFixture('run-1'));
      case `${root}/runs/run-1/results`: return Response.json({ message: 'Formal results are local-only' }, { status: 403 });
      case `${root}/revisions/published-v2`: return Response.json({ ...revision, plan: { steps: [calculate] } });
      case `${root}/runs/run-1/nodes/calculate/formula-trace`:
        return Response.json({ ...trace, readings: [12345], result: 98765 });
      default: throw new Error(`Unexpected request: ${path}`);
    }
  });

  expect(await screen.findByText('Formal results are local-only')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'View formula trace' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Run formula trace' }));
  const inputs = within(await dialog.findByRole('table', { name: 'Inputs used' }));
  expect(inputs.getByText('scan')).toBeInTheDocument();
  expect(inputs.getByText('spectrum-out')).toBeInTheDocument();
  expect(inputs.getByText('Sample row · PathLength')).toBeInTheDocument();
  expect(inputs.getByText('1 mm')).toBeInTheDocument();
  const steps = within(dialog.getByRole('table', { name: 'Processing steps' }));
  expect(steps.getAllByRole('row').slice(1).map((row) => within(row).getByRole('rowheader').textContent))
    .toEqual(['A420', 'Factor', 'Hue']);
  expect(steps.getByText('10 / [PathLength]')).toBeInTheDocument();
  expect(steps.getAllByText('—')).toHaveLength(2);
  expect(steps.getByText('Registered result')).toBeInTheDocument();
  expect(dialog.getByText('frozen-v2')).toBeInTheDocument();
  expect(dialog.getByText('equation · processor-v2')).toBeInTheDocument();
  expect(dialog.getAllByText('equation · executed-v2')).toHaveLength(3);
  expect(dialog.getAllByText('YVal/1 · function-v2')).toHaveLength(4);
  expect(dialog.queryByText(/12345|98765/)).not.toBeInTheDocument();
  expect(dialog.queryByRole('textbox')).not.toBeInTheDocument();
  expect(fetch.mock.calls.map(([request]) => requestPath(request))).not.toContain('/api/scientific-calculations/configs');
});

it('uses the exact registered result path and never substitutes another trace on failure', async () => {
  const resultSteps = [
    { calculationId: 'calc-a', calculationNodeId: 'calculate', stepNumber: 3, variableName: 'Hue' },
    { calculationId: 'calc-a', calculationNodeId: 'calculate', stepNumber: 4, variableName: 'ColourIntensity' },
    { calculationId: 'calc-b', calculationNodeId: 'calculate-b', stepNumber: 3, variableName: 'Hue' },
  ];
  const steps = [...trace.steps, { name: 'ColourIntensity', expression: '[A420]', unit: 'Abs', registerResult: true }];
  const { user, fetch } = renderRun((path) => {
    switch (path) {
      case `${root}/runs/run-1`: return Response.json({
        ...runFixture('run-1'), registration: { steps: resultSteps },
      });
      case `${root}/runs/run-1/results`: return Response.json({ message: 'Formal results are local-only' }, { status: 403 });
      case `${root}/revisions/published-v2`: return Response.json({
        ...revision, plan: { steps: [calculate, { ...calculate, id: 'calculate-b', title: 'Second calculation' }] },
      });
      case `${root}/runs/run-1/results/calc-a/steps/3/formula-trace`:
        return Response.json({ ...trace, steps, formulaRevision: 'frozen-calc-a' });
      case `${root}/runs/run-1/results/calc-a/steps/4/formula-trace`:
        return Response.json({ message: 'Missing execution evidence' }, { status: 409 });
      case `${root}/runs/run-1/results/calc-b/steps/3/formula-trace`:
        return Response.json({ ...trace, nodeId: 'calculate-b', formulaRevision: 'frozen-calc-b' });
      default: throw new Error(`Unexpected request: ${path}`);
    }
  });
  await user.click(await screen.findByRole('button', { name: 'View formula trace' }));
  const dialog = within(screen.getByRole('dialog'));
  const selector = dialog.getByRole('combobox', { name: 'Trace target' });
  await user.selectOptions(selector, dialog.getByRole('option', { name: /Hue.*calculate ·/ }));
  expect(await dialog.findByText('frozen-calc-a')).toBeInTheDocument();
  expect(within(dialog.getByRole('row', { name: /Hue/ })).getByText('Selected registered result')).toBeInTheDocument();
  await user.selectOptions(selector, dialog.getByRole('option', { name: /ColourIntensity/ }));
  expect(await dialog.findByRole('alert')).toHaveTextContent('Missing execution evidence');
  expect(dialog.queryByText('frozen-calc-a')).not.toBeInTheDocument();
  await user.selectOptions(selector, dialog.getByRole('option', { name: /Hue.*calculate-b ·/ }));
  expect(await dialog.findByText('frozen-calc-b')).toBeInTheDocument();
  expect(dialog.queryByText(/Missing execution evidence/)).not.toBeInTheDocument();
  expect(fetch.mock.calls.some(([request]) => requestPath(request).includes('/nodes/'))).toBe(false);
});

it('uses only accepted inputs and discards a late response from another run on the same revision', async () => {
  const confirmedOnly = { ...trace, status: 'Pending', actualInputs: undefined, executedVersions: undefined };
  const acceptedRun2 = { ...trace, actualInputs: [{ name: 'PathLength', unit: 'mm', value: 2 }] };
  let settleRun1!: (response: Response) => void;
  const lateRun1 = new Promise<Response>((resolve) => { settleRun1 = resolve; });
  let accepted = false;
  let lateRequestStarted = false;
  const { user, switchRun } = renderRun((path) => {
    switch (path) {
      case `${root}/runs/run-1`: return Response.json({
        ...runFixture('run-1', 'PendingCalculation'),
        waits: [{ waitId: 'confirmed', nodeId: 'prepare', nodeTitle: 'Preparation', role: 'preparation', instruction: '',
          receipt: { operatorName: 'HiddenBeforeReview', confirmedAtUtc: '2026-12-11T00:00:00Z',
            sampleInput: { fields: [{ name: 'PathLength', unit: 'mm', value: 1 }] } } }],
      });
      case `${root}/revisions/published-v2`: return Response.json({ ...revision, plan: { steps: [calculate] } });
      case `${root}/runs/run-1/nodes/calculate/formula-trace`:
        if (!accepted) return Response.json(confirmedOnly);
        lateRequestStarted = true;
        return lateRun1.then((response) => response.clone());
      case `${root}/runs/run-2`: return Response.json(runFixture('run-2'));
      case `${root}/runs/run-2/results`: return Response.json({}, { status: 403 });
      case `${root}/runs/run-2/nodes/calculate/formula-trace`: return Response.json(acceptedRun2);
      default: throw new Error(`Unexpected request: ${path}`);
    }
  });
  await user.click(await screen.findByRole('button', { name: 'View formula trace' }));
  let dialog = within(screen.getByRole('dialog'));
  expect(await dialog.findByText('Calculation has not been accepted yet; no sample row values adopted.')).toBeInTheDocument();
  expect(dialog.getByText('No execution version evidence yet.')).toBeInTheDocument();
  expect(dialog.queryByText(/1 mm|HiddenBeforeReview|executed-v2/)).not.toBeInTheDocument();
  await user.click(dialog.getByRole('button', { name: 'Close' }));
  accepted = true;
  await user.click(await screen.findByRole('button', { name: 'View formula trace' }));
  await waitFor(() => expect(lateRequestStarted).toBe(true));
  switchRun('run-2');
  await user.click(await screen.findByRole('button', { name: 'View formula trace' }));
  dialog = within(screen.getByRole('dialog'));
  expect(await dialog.findByText('2 mm')).toBeInTheDocument();
  await act(async () => { settleRun1(Response.json(trace)); });
  expect(dialog.getByText('2 mm')).toBeInTheDocument();
  expect(dialog.queryByText('1 mm')).not.toBeInTheDocument();
  switchRun('run-1');
  await user.click(await screen.findByRole('button', { name: 'View formula trace' }));
  dialog = within(screen.getByRole('dialog'));
  expect(await dialog.findByText('1 mm')).toBeInTheDocument();
  expect(dialog.queryByText('2 mm')).not.toBeInTheDocument();
});

it('opens the selected result directly from its formal result and keeps legacy unit display', async () => {
  const formalResult = {
    calculationNodeId: 'calculate', calculationNodeTitle: 'Wine metric calculation',
    calculationId: 'calc-a', stepNumber: 3, variableName: 'Hue', input: {}, config: {},
    result: { value: 98765, unit: null, readings: [] }, resultManifest: {}, provenance: null,
  };
  const { user, fetch } = renderRun((path) => {
    switch (path) {
      case `${root}/runs/run-1`: return Response.json(runFixture('run-1'));
      case `${root}/runs/run-1/results`: return Response.json({
        registeredAtUtc: '2026-12-11T00:00:00Z', confirmations: [], acquisitions: [],
        results: [formalResult, { ...formalResult, calculationId: 'legacy', stepNumber: null, variableName: null,
          result: { ...formalResult.result, value: 107, unit: '1' } }],
      });
      case `${root}/revisions/published-v2`: return Response.json({}, { status: 404 });
      case `${root}/runs/run-1/results/calc-a/steps/3/formula-trace`: return Response.json(trace);
      default: throw new Error(`Unexpected request: ${path}`);
    }
  });
  const entry = await screen.findByRole('button', { name: 'View Hue formula trace' });
  expect(screen.getByText('107')).toBeInTheDocument();
  expect(screen.getByText('98765')).toBeInTheDocument();
  await user.click(entry);
  const dialog = within(screen.getByRole('dialog'));
  expect(await dialog.findByText('Selected registered result')).toBeInTheDocument();
  expect(dialog.queryByText('98765')).not.toBeInTheDocument();
  expect(fetch.mock.calls.some(([request]) => requestPath(request).includes('/nodes/'))).toBe(false);
});
