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
    methodName: 'Chianti 可见光方法',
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
    await user.click(screen.getByRole('button', { name: '添加科学计算' }));
    expect(screen.queryByLabelText('调整流程画布和检查器空间')).toBeNull();
    expect(screen.getByText('草稿提示：至少将一个步骤登记为结果。')).toBeVisible();
    await user.click(await screen.findByRole('button', { name: '去登记' }));
    const editor = screen.getByRole('dialog');
    expect(within(editor).getByText('至少将一个步骤登记为结果。')).toBeInTheDocument();
    const add = within(editor).getByRole('button', { name: '新步骤' });
    await waitFor(() => expect(add).toHaveFocus());
    await user.click(add);
    await user.type(within(editor).getByRole('combobox', { name: '表达式' }), '42');
    await user.click(within(editor).getByRole('checkbox', { name: '登记为结果' }));
    expect(within(editor).queryByText('至少将一个步骤登记为结果。')).not.toBeInTheDocument();
    expect(screen.getByText('草稿提示：至少将一个步骤登记为结果。')).toBeInTheDocument();
    await user.click(within(editor).getByRole('button', { name: '应用到草稿' }));
    expect(screen.queryByText('草稿提示：至少将一个步骤登记为结果。')).toBeNull();
    expect(screen.getByRole('region', { name: '处理过程摘要' })).toHaveTextContent('Step1');
    await user.click(screen.getByRole('button', { name: '编辑处理步骤…' }));
    expect(screen.getByRole('combobox', { name: '表达式' })).toHaveValue('42');
    expect(screen.getByRole('checkbox', { name: '登记为结果' })).toBeChecked();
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
    fireEvent.click(within(screen.getByRole('region', { name: '流程画布' })).getByText('色强计算'));
    const summary = within(await screen.findByRole('region', { name: '处理过程摘要' }));
    expect(summary.getByText('A')).toBeInTheDocument();
    expect(summary.queryByText('YVal(420)')).not.toBeInTheDocument();
    expect(summary.queryByText('读取位置')).not.toBeInTheDocument();
    fireEvent.click(summary.getByRole('button', { name: '处理详情' }));
    expect(summary.getByText('读取位置')).toBeVisible();
    expect(screen.queryByLabelText(/光程/)).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: '处理配置' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: '刷新目录' }));
    await waitFor(() => expect(paths.filter(path => path === '/api/methods/revisions').length).toBeGreaterThan(1));
    expect(paths).not.toContain('/api/scientific-calculations/configs');
    fireEvent.click(screen.getByRole('button', { name: '编辑处理步骤…' }));
    expect(screen.getByRole('combobox', { name: '表达式' })).toHaveValue('YVal(420)');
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
          id: 'colour', title: '色强计算', processing: { processingConfigSnapshot: {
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
    fireEvent.click(await within(await screen.findByRole('region', { name: '流程画布' })).findByText('色强计算'));
    await user.click(screen.getByRole('button', { name: '处理详情' }));
    expect(await screen.findByTitle('supplied-by-server')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '编辑处理步骤…' }));
    fireEvent.change(screen.getByRole('combobox', { name: '表达式' }), { target: { value: 'YVal(424)' } });
    await user.click(screen.getByRole('button', { name: '应用到草稿' }));
    expect(screen.queryByTitle('supplied-by-server')).not.toBeInTheDocument();
    expect(screen.getByText('未冻结')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '编辑处理步骤…' }));
    expect(screen.getByRole('combobox', { name: '表达式' })).toHaveValue('YVal(424)');
    await user.click(screen.getByRole('button', { name: '关闭' }));

    await user.click(screen.getByRole('button', { name: '已发布修订' }));
    await user.click(await screen.findByRole('button', { name: '查看处理步骤…' }));
    expect(screen.getByLabelText('表达式')).toHaveValue('YVal(420)');
    expect(screen.getByLabelText('表达式')).toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: '应用到草稿' })).not.toBeInTheDocument();
  });

  it('locates an upstream node without editing and only rebinds the chosen input', async () => {
    const doc = createWorkflowDocument();
    render(<WorkflowDesigner document={doc} />);
    const user = userEvent.setup();
    const canvas = within(screen.getByRole('region', { name: '流程画布' }));
    fireEvent.click(canvas.getByText('色强计算'));
    await user.click(screen.getByRole('button', { name: '定位上游' }));
    expect(screen.getByRole('combobox', { name: '已发布采集方法' })).toBeVisible();
    expect(doc.session.closeState()).toBe('clean');

    fireEvent.click(canvas.getByText('色强计算'));
    await user.click(screen.getByRole('button', { name: '更换绑定' }));
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.getByRole('button', { name: '更换绑定' })).toHaveFocus());
    expect(doc.session.closeState()).toBe('clean');
    await user.click(screen.getByRole('button', { name: '更换绑定' }));
    await user.click(await screen.findByRole('option', { name: '未绑定' }));
    expect(doc.store.getState().bindings).toEqual([chiantiDefinition.bindings[1]]);
    fireEvent.click(canvas.getByText('result.register'));
    expect(screen.getByRole('checkbox', { name: '色强计算' })).toBeChecked();
    fireEvent.click(canvas.getByText('manual.confirm'));
    expect(screen.getByLabelText('确认说明')).toHaveValue('完成制样并确认样品已就绪。');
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
      { code: 'MethodRequired', message: '请选择采集方法。', nodeId: 'scan', field: 'methodRevisionId' },
      { code: 'Unknown', message: '变量不存在。', nodeId: 'colour', stepNumber: 2, field: 'expression', start: 6, length: 9 },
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
    const inspector = within(await screen.findByRole('complementary', { name: '流程检查器' }));
    expect(inspector.getByText('未校验')).toBeVisible();
    await user.click(screen.getByRole('button', { name: '校验定义' }));
    expect(await inspector.findByRole('tab', { name: /校验.*1/ })).toBeVisible();
    await user.click(inspector.getByRole('tab', { name: '属性' }));
    expect(inspector.getByText('请选择采集方法。')).toBeVisible();
    await user.click(inspector.getByRole('button', { name: /定位.*请选择采集方法/ }));
    await waitFor(() => expect(inspector.getByRole('combobox', { name: '已发布采集方法' })).toHaveFocus());

    fireEvent.click(within(screen.getByRole('region', { name: '流程画布' })).getByText('色强计算'));
    expect(inspector.getByText('变量不存在。')).toBeVisible();
    await user.click(inspector.getByRole('button', { name: /定位.*变量不存在/ }));
    const expression = screen.getByRole('combobox', { name: '表达式' }) as HTMLTextAreaElement;
    await waitFor(() => expect(expression).toHaveFocus());
    expect(expression.value.slice(expression.selectionStart, expression.selectionEnd)).toBe('[Missing]');
    await user.click(screen.getByRole('button', { name: '关闭' }));

    issues.length = 0;
    await user.click(screen.getByRole('button', { name: '校验定义' }));
    expect(await inspector.findByText('定义校验通过。')).toBeVisible();
    await user.click(inspector.getByRole('tab', { name: '属性' }));
    expect(inspector.getByText('校验通过')).toBeVisible();
    fireEvent.change(inspector.getByLabelText('节点名称'), { target: { value: '新计算' } });
    expect(inspector.getByText('需重新校验')).toBeVisible();
    expect(inspector.queryByText('校验通过')).not.toBeInTheDocument();
  });

  it('keeps the registration hint local until validation, then shows the server diagnosis once and locates its control', async () => {
    const definition = structuredClone(chiantiDefinition);
    definition.nodes[2].config = {
      numericVariables: [], steps: [{ name: 'A', expression: '1', registerResult: false }],
    };
    const message = '至少将一个步骤登记为结果。';
    const issues = [
      { code: 'MethodRequired', message: '请选择采集方法。', nodeId: 'scan', field: 'methodRevisionId' },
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
    const inspector = within(await screen.findByRole('complementary', { name: '流程检查器' }));
    fireEvent.click(within(screen.getByRole('region', { name: '流程画布' })).getByText('色强计算'));
    expect(inspector.getByText('未校验')).toBeVisible();
    expect(inspector.getByRole('tab', { name: '校验' })).toBeVisible();
    expect(inspector.getByText(`草稿提示：${message}`)).toBeVisible();
    await user.click(inspector.getByRole('button', { name: '去登记' }));
    let editor = within(screen.getByRole('dialog'));
    await waitFor(() => expect(editor.getByRole('checkbox', { name: '登记为结果' })).toHaveFocus());
    await user.click(editor.getByRole('button', { name: '关闭' }));

    await user.click(screen.getByRole('button', { name: '校验定义' }));
    await user.click(await inspector.findByRole('tab', { name: '校验 (1)' }));
    expect(inspector.getByRole('button', { name: /定位 · 色强计算.*登记为结果/ })).toBeVisible();
    expect(inspector.getByRole('button', { name: /定位 · .*请选择采集方法/ })).toBeVisible();
    await user.click(inspector.getByRole('tab', { name: '属性' }));
    expect(inspector.queryByText(`草稿提示：${message}`)).toBeNull();
    expect(inspector.queryByRole('button', { name: '去登记' })).toBeNull();
    expect(inspector.getAllByText(message)).toHaveLength(1);
    await user.click(inspector.getByRole('button', { name: /定位 · 色强计算.*登记为结果/ }));
    editor = within(screen.getByRole('dialog'));
    await waitFor(() => expect(editor.getByRole('checkbox', { name: '登记为结果' })).toHaveFocus());
  });

  it('keeps pathlengthDraft as a string when typing 0, decimals, or invalid text without snapping', async () => {
    const doc = createWorkflowDocument();
    doc.store.setState(({ nodes }) => ({
      nodes: nodes.map((node) => ({ ...node, selected: node.id === 'colour' })),
    }));

    render(<WorkflowDesigner document={doc} />);

    const input = screen.getByLabelText(/光程 \(mm\)/) as HTMLInputElement;
    expect(input.value).toBe('2');

    // Typing '0' must keep '0' visible instead of snapping to ''
    fireEvent.change(input, { target: { value: '0' } });
    expect(input.value).toBe('0');
    expect(screen.getByText('光程须大于 0。')).toBeInTheDocument();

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
      { configId: 'wine-colour-intensity/v1', displayName: '红酒色强 (v1)', formulaRevision: 'wine-colour-intensity/v1', outputUnit: 'Abs', referencePathLengthMm: 10 },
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
    await user.click(screen.getByRole('button', { name: '刷新目录' }));
    await waitFor(() => expect(doc.store.getState().methodRevisions).toHaveLength(4));

    await user.click(screen.getByRole('combobox', { name: '已发布采集方法' }));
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
    const picker = () => screen.getByRole('combobox', { name: '已发布采集方法' });
    expect(await screen.findByRole('combobox', { name: '已发布采集方法' })).toHaveTextContent('V1');
    act(() => open.markMethodArchived(pinned.methodId));
    expect(picker()).toHaveTextContent('已归档，固定修订');
    await act(() => open.refreshCatalogs()); // Simulate an older response already in flight.
    expect(picker()).toHaveTextContent('已归档，固定修订');
    expect(open.session.closeState()).toBe('clean');
    first.unmount();

    vi.mocked(client.listMethodRevisions).mockResolvedValue([archivedPin, active]);
    const reopened = createWorkflowDocument(client);
    render(<WorkflowDesigner document={reopened} visible />);
    expect(await screen.findByRole('combobox', { name: '已发布采集方法' })).toHaveTextContent('已归档，固定修订');
    expect(reopened.session.closeState()).toBe('clean');
    await user.click(picker());
    const options = within(await screen.findByRole('listbox'));
    expect(options.getByRole('option', { name: /V1.*已归档/ })).toHaveAttribute('aria-disabled', 'true');
    await user.click(options.getByRole('option', { name: /Active revision.*V2/ }));
    expect(picker()).toHaveTextContent('Active revision');
    await user.click(picker());
    expect(within(await screen.findByRole('listbox')).queryByRole('option', { name: /V1/ })).not.toBeInTheDocument();
    expect(client.saveDraft).not.toHaveBeenCalled();
  });
});
