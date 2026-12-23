import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../../../infrastructure/http/client';
import { createWorkflowClient } from './workflowClient';
import type { MethodRevisionSummary, PublishedProcessingConfigSummary, WorkflowClient, WorkflowDraftResponse } from './workflowClient';
import { createWorkflowDocument } from './workflowDocument';
import { WorkflowDesigner, WorkflowExplorer } from './WorkflowDesignerDemo';
import { chiantiDefinition } from './workflowSchema';

function makeMethodRevision(revisionNumber: number, revisionId: string): MethodRevisionSummary {
  return {
    revisionId,
    methodId: '22222222-2222-2222-2222-222222222201',
    methodCode: 'CHIANTI-VIS',
    methodName: 'Chianti visible method',
    acquisitionType: 'MpWavelengthScan',
    revisionNumber,
    draftVersion: revisionNumber,
    parameters: {
      startWavelengthNm: 780,
      endWavelengthNm: 380,
      intervalNm: 1,
      scanSpeedCode: 7,
      measurementMode: 'Absorbance',
      slitBandwidthNm: 1,
      uvLampEnabled: false,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
    },
    effectiveLampSwitchWavelengthNm: null,
    expectedPointCount: 401,
    scanSpeedNmPerMin: 960,
    resultUnit: 'A',
    publishedAtUtc: '2026-12-04T00:00:00Z',
    methodType: 'Scan',
  };
}

describe('WorkflowDesigner', () => {
  it.each(['empty', 'formula', 'mixed', 'legacy'] as const)('adds an editable empty formula on a %s canvas', async (kind) => {
    const doc = createWorkflowDocument();
    const legacy = doc.store.getState().nodes.find(node => node.id === 'colour')!;
    if (kind === 'empty' || kind === 'formula') {
      doc.store.setState({ nodes: [] });
    }
    if (kind === 'formula' || kind === 'mixed') {
      doc.addNode('processing.scientific');
      if (kind === 'mixed') {
        doc.store.setState(({ nodes }) => ({ nodes: [legacy, ...nodes] }));
      }
    }
    render(<><WorkflowExplorer document={doc} /><WorkflowDesigner document={doc} /></>);
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Add Scientific calculation' }));
    expect(screen.queryByLabelText('Resize workflow canvas and inspector')).toBeNull();
    expect(screen.getByText('Draft hint: Register at least one step as a result.')).toBeVisible();
    await user.click(await screen.findByRole('button', { name: 'Register now' }));
    const editor = screen.getByRole('dialog');
    expect(within(editor).getByText('Register at least one step as a result.')).toBeInTheDocument();
    const add = within(editor).getByRole('button', { name: 'New step' });
    await waitFor(() => expect(add).toHaveFocus());
    await user.click(add);
    await user.type(within(editor).getByRole('combobox', { name: 'Expression' }), '42');
    await user.click(within(editor).getByRole('checkbox', { name: 'Register as result' }));
    expect(within(editor).queryByText('Register at least one step as a result.')).not.toBeInTheDocument();
    expect(screen.getByText('Draft hint: Register at least one step as a result.')).toBeInTheDocument();
    await user.click(within(editor).getByRole('button', { name: 'Apply to draft' }));
    expect(screen.queryByText('Draft hint: Register at least one step as a result.')).toBeNull();
    expect(screen.getByRole('region', { name: 'Processing summary' })).toHaveTextContent('Step1');
    await user.click(screen.getByRole('button', { name: 'Edit processing steps…' }));
    expect(screen.getByRole('combobox', { name: 'Expression' })).toHaveValue('42');
    expect(screen.getByRole('checkbox', { name: 'Register as result' })).toBeChecked();
  });

  it('shows inline steps without loading or exposing legacy configuration', async () => {
    const definition = structuredClone(chiantiDefinition);
    definition.nodes[2].config = {
      spectrumName: 'S', numericVariables: [],
      steps: [{ name: 'A', expression: 'YVal(420)', unit: 'Abs', registerResult: true }],
    };
    const paths: string[] = [];
    const client = createWorkflowClient(createApiClient({
      fetchImpl: async input => {
        const path = new URL((input as Request).url).pathname;
        paths.push(path);
        return Response.json(path.endsWith('/draft') ? { version: 1, definition, positions: {}, latestRevision: null } : []);
      },
    }));
    const doc = createWorkflowDocument(client);
    render(<WorkflowDesigner document={doc} />);
    await waitFor(() => expect(doc.store.getState().loadState).toBe('ready'));
    fireEvent.click(within(screen.getByRole('region', { name: 'Workflow canvas' })).getByText('Colour intensity calculation'));
    const summary = within(await screen.findByRole('region', { name: 'Processing summary' }));
    expect(summary.getByText('A')).toBeInTheDocument();
    expect(summary.queryByText('YVal(420)')).not.toBeInTheDocument();
    expect(summary.queryByText('Read positions')).not.toBeInTheDocument();
    fireEvent.click(summary.getByRole('button', { name: 'Processing details' }));
    expect(summary.getByText('Read positions')).toBeVisible();
    expect(screen.queryByLabelText(/Path length/)).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Processing config' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Refresh catalogs' }));
    await waitFor(() => expect(paths.filter(path => path === '/api/methods/revisions').length).toBeGreaterThan(1));
    expect(paths).not.toContain('/api/scientific-calculations/configs');
    fireEvent.click(screen.getByRole('button', { name: 'Edit processing steps…' }));
    expect(screen.getByRole('combobox', { name: 'Expression' })).toHaveValue('YVal(420)');
  });

  it('displays the Server revision only for a matching frozen draft', async () => {
    const definition = structuredClone(chiantiDefinition);
    const steps = [{ name: 'Measured', expression: 'YVal(420)', unit: null, registerResult: true }];
    definition.nodes[2].config = { spectrumName: 'Spectrum', numericVariables: [], steps };
    const latestRevision = {
      revisionId: 'snapshot-revision', definitionId: definition.definitionId, revisionNumber: 1,
      draftVersion: 1, publishedAtUtc: '2026-12-11T00:00:00Z',
    };
    const client = createWorkflowClient(createApiClient({
      fetchImpl: async input => {
        const path = new URL((input as Request).url).pathname;
        if (path.endsWith('/draft')) return Response.json({ version: 1, definition, positions: {}, latestRevision });
        if (path.endsWith('/revisions') && path.includes('/workflows/')) return Response.json([latestRevision]);
        if (path.endsWith('/snapshot-revision')) return Response.json({ ...latestRevision, plan: { steps: [{
          id: 'colour', title: 'Colour intensity calculation', processing: { processingConfigSnapshot: {
            formulaRevision: 'supplied-by-server', sampleFields: [], steps,
            spectrum: { name: 'Spectrum', source: { nodeId: 'scan', portId: 'spectrum' }, unit: 'Abs' },
          } },
        }] } });
        if (path.endsWith('/validate')) return Response.json({ issues: [] });
        return Response.json([]);
      },
    }));
    render(<WorkflowDesigner document={createWorkflowDocument(client)} />);
    const user = userEvent.setup();
    fireEvent.click(await within(await screen.findByRole('region', { name: 'Workflow canvas' })).findByText('Colour intensity calculation'));
    await user.click(screen.getByRole('button', { name: 'Processing details' }));
    expect(await screen.findByTitle('supplied-by-server')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Edit processing steps…' }));
    fireEvent.change(screen.getByRole('combobox', { name: 'Expression' }), { target: { value: 'YVal(424)' } });
    await user.click(screen.getByRole('button', { name: 'Apply to draft' }));
    expect(screen.queryByTitle('supplied-by-server')).not.toBeInTheDocument();
    expect(screen.getByText('Not frozen')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Edit processing steps…' }));
    expect(screen.getByRole('combobox', { name: 'Expression' })).toHaveValue('YVal(424)');
    await user.click(screen.getByRole('button', { name: 'Close' }));

    await user.click(screen.getByRole('button', { name: 'Published revisions' }));
    await user.click(await screen.findByRole('button', { name: 'View processing steps…' }));
    expect(screen.getByLabelText('Expression')).toHaveValue('YVal(420)');
    expect(screen.getByLabelText('Expression')).toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: 'Apply to draft' })).not.toBeInTheDocument();
  });

  it('locates an upstream node without editing and only rebinds the chosen input', async () => {
    const doc = createWorkflowDocument();
    render(<WorkflowDesigner document={doc} />);
    const user = userEvent.setup();
    const canvas = within(screen.getByRole('region', { name: 'Workflow canvas' }));
    fireEvent.click(canvas.getByText('Colour intensity calculation'));
    await user.click(screen.getByRole('button', { name: 'Locate upstream' }));
    expect(screen.getByRole('combobox', { name: 'Published acquisition method' })).toBeVisible();
    expect(doc.session.closeState()).toBe('clean');

    fireEvent.click(canvas.getByText('Colour intensity calculation'));
    await user.click(screen.getByRole('button', { name: 'Change binding' }));
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Change binding' })).toHaveFocus());
    expect(doc.session.closeState()).toBe('clean');
    await user.click(screen.getByRole('button', { name: 'Change binding' }));
    await user.click(await screen.findByRole('option', { name: 'Unbound' }));
    expect(doc.store.getState().bindings).toEqual([chiantiDefinition.bindings[1]]);
    fireEvent.click(canvas.getByText('result.register'));
    expect(screen.getByRole('checkbox', { name: 'Colour intensity calculation' })).toBeChecked();
    fireEvent.click(canvas.getByText('manual.confirm'));
    expect(screen.getByLabelText('Instructions')).toHaveValue('Complete sample preparation and confirm the sample is ready.');
  });

  it('locates current node and expression errors, then invalidates a pass after an edit', async () => {
    const definition = structuredClone(chiantiDefinition);
    definition.nodes[2].config = {
      spectrumName: 'S', numericVariables: [],
      steps: [
        { name: 'A', expression: 'YVal(420)', registerResult: false },
        { name: 'B', expression: '[A] + [Missing]', registerResult: true },
      ],
    };
    const issues = [
      { code: 'MethodRequired', message: 'Select an acquisition method.', nodeId: 'scan', field: 'methodRevisionId' },
      { code: 'Unknown', message: 'Variable does not exist.', nodeId: 'colour', stepNumber: 2, field: 'expression', start: 6, length: 9 },
    ];
    const client = createWorkflowClient(createApiClient({
      fetchImpl: async input => {
        const path = new URL((input as Request).url).pathname;
        if (path.endsWith('/draft')) return Response.json({ version: 1, definition, positions: {}, latestRevision: null });
        if (path.endsWith('/validate')) return Response.json({ issues });
        return Response.json([]);
      },
    }));
    render(<WorkflowDesigner document={createWorkflowDocument(client)} />);
    const user = userEvent.setup();
    const inspector = within(await screen.findByRole('complementary', { name: 'Workflow inspector' }));
    expect(inspector.getByText('Unvalidated')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Validate definition' }));
    expect(await inspector.findByRole('tab', { name: /Validation.*1/ })).toBeVisible();
    await user.click(inspector.getByRole('tab', { name: 'Properties' }));
    expect(inspector.getByText('Select an acquisition method.')).toBeVisible();
    await user.click(inspector.getByRole('button', { name: /Locate.*Select an acquisition method/ }));
    await waitFor(() => expect(inspector.getByRole('combobox', { name: 'Published acquisition method' })).toHaveFocus());

    fireEvent.click(within(screen.getByRole('region', { name: 'Workflow canvas' })).getByText('Colour intensity calculation'));
    expect(inspector.getByText('Variable does not exist.')).toBeVisible();
    await user.click(inspector.getByRole('button', { name: /Locate.*Variable does not exist/ }));
    const expression = screen.getByRole('combobox', { name: 'Expression' }) as HTMLTextAreaElement;
    await waitFor(() => expect(expression).toHaveFocus());
    expect(expression.value.slice(expression.selectionStart, expression.selectionEnd)).toBe('[Missing]');
    await user.click(screen.getByRole('button', { name: 'Close' }));

    issues.length = 0;
    await user.click(screen.getByRole('button', { name: 'Validate definition' }));
    expect(await inspector.findByText('Definition is valid.')).toBeVisible();
    await user.click(inspector.getByRole('tab', { name: 'Properties' }));
    expect(inspector.getByText('Valid')).toBeVisible();
    fireEvent.change(inspector.getByLabelText('Node name'), { target: { value: 'New calculation' } });
    expect(inspector.getByText('Needs revalidation')).toBeVisible();
    expect(inspector.queryByText('Valid')).not.toBeInTheDocument();
  });

  it('keeps the registration hint local until validation, then shows the server diagnosis once and locates its control', async () => {
    const definition = structuredClone(chiantiDefinition);
    definition.nodes[2].config = {
      numericVariables: [], steps: [{ name: 'A', expression: '1', registerResult: false }],
    };
    const message = 'Register at least one step as a result.';
    const issues = [
      { code: 'MethodRequired', message: 'Select an acquisition method.', nodeId: 'scan', field: 'methodRevisionId' },
      { code: 'ResultRequired', message, nodeId: 'colour', stepNumber: 1, field: 'registerResult' },
    ];
    const client = createWorkflowClient(createApiClient({ fetchImpl: async input => {
      const path = new URL((input as Request).url).pathname;
      if (path.endsWith('/draft')) return Response.json({ version: 1, definition, positions: {}, latestRevision: null });
      if (path.endsWith('/validate')) return Response.json({ issues });
      return Response.json([]);
    } }));
    render(<WorkflowDesigner document={createWorkflowDocument(client)} />);
    const user = userEvent.setup();
    const inspector = within(await screen.findByRole('complementary', { name: 'Workflow inspector' }));
    fireEvent.click(within(screen.getByRole('region', { name: 'Workflow canvas' })).getByText('Colour intensity calculation'));
    expect(inspector.getByText('Unvalidated')).toBeVisible();
    expect(inspector.getByRole('tab', { name: 'Validation' })).toBeVisible();
    expect(inspector.getByText(`Draft hint: ${message}`)).toBeVisible();
    await user.click(inspector.getByRole('button', { name: 'Register now' }));
    let editor = within(screen.getByRole('dialog'));
    await waitFor(() => expect(editor.getByRole('checkbox', { name: 'Register as result' })).toHaveFocus());
    await user.click(editor.getByRole('button', { name: 'Close' }));

    await user.click(screen.getByRole('button', { name: 'Validate definition' }));
    await user.click(await inspector.findByRole('tab', { name: 'Validation (1)' }));
    expect(inspector.getByRole('button', { name: /Locate · Colour intensity calculation.*result/ })).toBeVisible();
    expect(inspector.getByRole('button', { name: /Locate · .*Select an acquisition method/ })).toBeVisible();
    await user.click(inspector.getByRole('tab', { name: 'Properties' }));
    expect(inspector.queryByText(`Draft hint: ${message}`)).toBeNull();
    expect(inspector.queryByRole('button', { name: 'Register now' })).toBeNull();
    expect(inspector.getAllByText(message)).toHaveLength(1);
    await user.click(inspector.getByRole('button', { name: /Locate · Colour intensity calculation.*result/ }));
    editor = within(screen.getByRole('dialog'));
    await waitFor(() => expect(editor.getByRole('checkbox', { name: 'Register as result' })).toHaveFocus());
  });

  it('keeps pathlengthDraft as a string when typing 0, decimals, or invalid text without snapping', async () => {
    const doc = createWorkflowDocument();
    doc.store.setState(({ nodes }) => ({
      nodes: nodes.map((node) => ({ ...node, selected: node.id === 'colour' })),
    }));

    render(<WorkflowDesigner document={doc} />);

    const input = screen.getByLabelText(/Path length \(mm\)/) as HTMLInputElement;
    expect(input.value).toBe('2');

    // Typing '0' must keep '0' visible instead of snapping to ''
    fireEvent.change(input, { target: { value: '0' } });
    expect(input.value).toBe('0');
    expect(screen.getByText('Path length must be greater than 0.')).toBeInTheDocument();

    // Typing '0.' then '0.5' must not snap back to '' or 0
    fireEvent.change(input, { target: { value: '0.' } });
    expect(input.value).toBe('0.');

    fireEvent.change(input, { target: { value: '0.5' } });
    expect(input.value).toBe('0.5');
    const colourAfterDecimal = doc.store.getState().nodes.find((n) => n.id === 'colour')!.data.step;
    expect(colourAfterDecimal.config).toMatchObject({ pathlengthMm: 0.5 });

    // Trailing decimal '2.' must stay '2.' while editing
    fireEvent.change(input, { target: { value: '2.' } });
    expect(input.value).toBe('2.');

    // Clearing to '' must stay '' and cause validation to fail
    fireEvent.change(input, { target: { value: '' } });
    expect(input.value).toBe('');
    const colourAfterClear = doc.store.getState().nodes.find((n) => n.id === 'colour')!.data.step;
    expect('pathlengthMm' in colourAfterClear.config && colourAfterClear.config.pathlengthMm).toBeLessThanOrEqual(0);

    // Invalid text stays in draft and keeps pathlengthMm invalid for validation
    fireEvent.change(input, { target: { value: 'abc' } });
    expect(input.value).toBe('abc');
    const colourAfterInvalid = doc.store.getState().nodes.find((n) => n.id === 'colour')!.data.step;
    expect('pathlengthMm' in colourAfterInvalid.config && colourAfterInvalid.config.pathlengthMm).toBeLessThanOrEqual(0);
  });

  it('refreshes catalogs on tab reactivation, window focus, and manual refresh so newly published methods appear', async () => {
    const user = userEvent.setup();
    const rev1 = makeMethodRevision(1, '11111111-1111-1111-1111-111111111101');
    const rev2 = makeMethodRevision(2, '11111111-1111-1111-1111-111111111102');
    const rev3 = makeMethodRevision(3, '11111111-1111-1111-1111-111111111103');
    const rev4 = makeMethodRevision(4, '11111111-1111-1111-1111-111111111104');

    let revisions = [rev1];
    const configs: PublishedProcessingConfigSummary[] = [
      { configId: 'wine-colour-intensity/v1', displayName: 'Wine colour intensity (v1)', formulaRevision: 'wine-colour-intensity/v1', outputUnit: 'Abs', referencePathLengthMm: 10 },
    ];
    const draft: WorkflowDraftResponse = {
      version: 1,
      definition: structuredClone(chiantiDefinition),
      positions: { prepare: { x: 0, y: 0 }, scan: { x: 236, y: 0 }, colour: { x: 236, y: 140 }, register: { x: 472, y: 140 } },
      latestRevision: null,
    };

    const listMethodRevisions = vi.fn(async () => revisions);
    const listProcessingConfigs = vi.fn(async () => configs);
    const client: WorkflowClient = {
      getDraft: vi.fn(async () => draft),
      saveDraft: vi.fn(async (content, expectedVersion) => ({ ...content, version: expectedVersion + 1, latestRevision: null })),
      validate: vi.fn(async () => ({ issues: [] })),
      publish: vi.fn(async () => ({
        revisionId: 'rev',
        definitionId: chiantiDefinition.definitionId,
        revisionNumber: 1,
        draftVersion: 1,
        publishedAtUtc: '2026-12-04T00:00:00Z',
        plan: { title: draft.definition.title, steps: [], bindings: [], formatVersion: 2, sampleFields: [] },
      })),
      listMethodRevisions,
      listProcessingConfigs,
    };

    const doc = createWorkflowDocument(client);
    const { rerender } = render(<WorkflowDesigner document={doc} visible={false} />);

    await waitFor(() => expect(doc.store.getState().loadState).toBe('ready'));
    expect(listMethodRevisions).toHaveBeenCalledTimes(1);

    // Switching back to the Designer tab refreshes catalogs
    revisions = [rev1, rev2];
    rerender(<WorkflowDesigner document={doc} visible />);
    await waitFor(() => expect(doc.store.getState().methodRevisions).toHaveLength(2));

    // Window focus refreshes catalogs
    revisions = [rev1, rev2, rev3];
    fireEvent(window, new Event('focus'));
    await waitFor(() => expect(doc.store.getState().methodRevisions).toHaveLength(3));

    // Subtle manual refresh button refreshes catalogs
    revisions = [rev1, rev2, rev3, rev4];
    await user.click(screen.getByRole('button', { name: 'Refresh catalogs' }));
    await waitFor(() => expect(doc.store.getState().methodRevisions).toHaveLength(4));

    await user.click(screen.getByRole('combobox', { name: 'Published acquisition method' }));
    const listbox = await screen.findByRole('listbox');
    expect(within(listbox).getByText(/V4/)).toBeInTheDocument();
  });

  it('shows the exact archived pin on a saved workflow without offering it as a fresh binding', async () => {
    const user = userEvent.setup();
    const pinned = makeMethodRevision(1, '11111111-1111-1111-1111-111111111101');
    const active = { ...makeMethodRevision(2, '11111111-1111-1111-1111-111111111102'), methodId: 'other', methodName: 'Active revision' };
    const archivedPin = { ...pinned, isArchived: true };
    const definition = structuredClone(chiantiDefinition);
    const scan = definition.nodes.find(node => node.typeId === 'measurement.scan')!;
    if (scan.typeId === 'measurement.scan') scan.config.methodRevisionId = pinned.revisionId;
    const draft: WorkflowDraftResponse = {
      version: 3, definition, latestRevision: null,
      positions: { prepare: { x: 0, y: 0 }, scan: { x: 236, y: 0 }, colour: { x: 236, y: 140 }, register: { x: 472, y: 0 } },
    };
    const client: WorkflowClient = {
      getDraft: vi.fn(async () => draft),
      saveDraft: vi.fn(),
      publish: vi.fn(),
      validate: vi.fn(),
      listMethodRevisions: vi.fn(async () => [pinned, active]),
      listProcessingConfigs: vi.fn(async () => []),
    };

    const open = createWorkflowDocument(client);
    const first = render(<WorkflowDesigner document={open} visible />);
    const picker = () => screen.getByRole('combobox', { name: 'Published acquisition method' });
    expect(await screen.findByRole('combobox', { name: 'Published acquisition method' })).toHaveTextContent('V1');
    act(() => open.markMethodArchived(pinned.methodId));
    expect(picker()).toHaveTextContent('archived, pinned');
    await act(() => open.refreshCatalogs()); // Simulate an older response already in flight.
    expect(picker()).toHaveTextContent('archived, pinned');
    expect(open.session.closeState()).toBe('clean');
    first.unmount();

    vi.mocked(client.listMethodRevisions).mockResolvedValue([archivedPin, active]);
    const reopened = createWorkflowDocument(client);
    render(<WorkflowDesigner document={reopened} visible />);
    expect(await screen.findByRole('combobox', { name: 'Published acquisition method' })).toHaveTextContent('archived, pinned');
    expect(reopened.session.closeState()).toBe('clean');
    await user.click(picker());
    const options = within(await screen.findByRole('listbox'));
    expect(options.getByRole('option', { name: /V1.*archived/ })).toHaveAttribute('aria-disabled', 'true');
    await user.click(options.getByRole('option', { name: /Active revision.*V2/ }));
    expect(picker()).toHaveTextContent('Active revision');
    await user.click(picker());
    expect(within(await screen.findByRole('listbox')).queryByRole('option', { name: /V1/ })).not.toBeInTheDocument();
    expect(client.saveDraft).not.toHaveBeenCalled();
  });
});
