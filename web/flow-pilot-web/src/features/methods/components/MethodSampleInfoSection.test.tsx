import { useState } from 'react';
import { getGridApi } from 'ag-grid-community';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { MethodSampleInfoSection } from './MethodSampleInfoSection';
import {
  addSampleRow, appendOrdinarySampleMember, changeSampleGroup, changeSampleRole, countSampleGroups, duplicateSampleGroup, editSampleRow, EMPTY_SAMPLE_TEMPLATE, planSampleGroupResize, SAMPLE_PATH,
  moveSampleGroup, removeSampleColumn, removeSampleGroup, sampleGroupId, type SampleTemplate,
} from '../domain/methodSampleTemplate';

function Fixture({ methodType = 'Scan', locate, fieldErrors = {} }: {
  methodType?: string; locate?: { path: string }; fieldErrors?: Record<string, string>;
}) {
  const [template, setTemplate] = useState<SampleTemplate | undefined>();
  return <MethodSampleInfoSection value={template} methodType={methodType} onChange={setTemplate}
    locate={locate} fieldErrors={fieldErrors} />;
}

function countFixture() {
  const generated = Array.from({ length: 6 }).reduce<SampleTemplate>(
    (template) => addSampleRow(template).template, EMPTY_SAMPLE_TEMPLATE);
  const [blank, first, standard, tail, control, last] = generated.rows;
  const tailId = tail!.id;
  return { ...generated, rows: [
    { ...blank!, type: 'Blank' },
    { ...first!, values: { opaque: null }, description: 'keep me' },
    { ...standard!, type: 'Standard', concentration: '1.000' },
    { ...tail!, groupId: tailId, comments: 'explicit user values' },
    { ...control!, type: 'Control', concentration: '0.000' },
    { ...last!, groupId: tailId, sampleId: tail!.sampleId, factor: '1.0300' },
  ] };
}

it.each([false, true])('advises above 2,000 sample rows (read only: %s)', (readOnly) => {
  const rows = Array.from({ length: 2_001 }, (_, i): SampleTemplate['rows'][number] => ({
    id: 'row-' + i, groupId: null, sampleId: 'Sample_' + (i + 1), type: 'Sample',
    description: null, comments: null, concentration: null, factor: '1', values: {},
  }));
  const view = (n: number) => <MethodSampleInfoSection methodType="Scan"
    value={{ ...EMPTY_SAMPLE_TEMPLATE, rows: rows.slice(0, n) }} onChange={readOnly ? undefined : vi.fn()} />;
  const { rerender } = render(view(2_000));
  const warning = '2,001 rows. Table operations may slow down above 2,000 rows.';
  expect(screen.queryByText(/Table operations may slow down/u)).not.toBeInTheDocument();
  rerender(view(2_001));
  expect(screen.getByText(warning).closest('[role="status"]')).toBeVisible();
}, 15_000);

describe('Method sample group count', () => {
  it('appends a fresh template member after the final nonadjacent sibling without copying any input', () => {
    const base = countFixture();
    const template = { ...base, rows: [3, 0, 1, 5, 4, 2].map(i => base.rows[i]!) };
    const selection = template.rows[0]!;
    const output = appendOrdinarySampleMember(template, selection)!;
    expect(output.template.rows).toEqual([...template.rows.slice(0, 4), output.row, ...template.rows.slice(4)]);
    expect(output.template.rows.filter(row => row.id !== output.row.id).every((row, i) => row === template.rows[i])).toBe(true);
    expect(output.template.columns).toBe(template.columns);
    expect(output.row).toEqual({ id: output.row.id, groupId: sampleGroupId(selection), sampleId: selection.sampleId,
      type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: {} });
    expect(countSampleGroups(output.template)).toBe(2);
    expect(new Set(output.template.rows.map(row => row.id)).size).toBe(7);
  });

  it('refuses stale selections, other roles, malformed or mixed groups and generated ID collisions', () => {
    const base = countFixture(), selection = base.rows[3]!, sibling = base.rows[5]!;
    const update = (change: Partial<typeof sibling>) => ({ ...base, rows: base.rows.map(row => row === sibling ? { ...row, ...change } : row) });
    for (const row of [{ ...selection }, base.rows[0]!, base.rows[2]!, base.rows[4]!])
      expect(appendOrdinarySampleMember(base, row)).toBeUndefined();
    const dilutedDormant = { ...base, rows: base.rows.map((row, i) => i === 3 ? {
      ...row, dissolvedSolid: { weightMg: null, preparationVolumeMl: null, dilution: { aliquotVolumeMl: null, finalVolumeMl: null } },
    } : row) };
    expect(appendOrdinarySampleMember(dilutedDormant, dilutedDormant.rows[3]!)).toBeUndefined();
    for (const template of [update({ type: 'Control' }), update({ sampleId: 'Different' }), update({ id: selection.id.toUpperCase() }),
      update({ id: '' }), { ...base, preparationMode: 'DissolvedSolid' }])
      expect(appendOrdinarySampleMember(template, selection)).toBeUndefined();
    for (const sampleId of ['bad\0name', 'x'.repeat(161)]) {
      const rows = base.rows.map(row => sampleGroupId(row) === sampleGroupId(selection) ? { ...row, sampleId } : row);
      expect(appendOrdinarySampleMember({ ...base, rows }, rows[3]!)).toBeUndefined();
    }
    const uuid = vi.spyOn(globalThis.crypto, 'randomUUID').mockReturnValue(selection.id as ReturnType<Crypto['randomUUID']>);
    try { expect(appendOrdinarySampleMember(base, selection)).toBeUndefined(); }
    finally { uuid.mockRestore(); }
  });

  it('counts only Sample UUID groups and plans against whole nonadjacent tails without changing other rows', () => {
    const template = countFixture();
    expect(countSampleGroups(template)).toBe(2);
    expect(planSampleGroupResize(template, 2)).toEqual({ kind: 'noop' });
    for (const bad of [0, -1, 1.2, 1000, NaN, Infinity])
      expect(planSampleGroupResize(template, bad).kind).toBe('invalid');
    const grown = planSampleGroupResize(template, 4);
    if (grown.kind !== 'grow') throw new Error('expected additive resize');
    expect(grown.template.rows.slice(0, 6)).toEqual(template.rows);
    expect(grown.template.rows.slice(6).map((row) => ({ ...row, id: undefined }))).toEqual(
      ['Sample_6', 'Sample_7'].map((sampleId) => ({
        id: undefined, groupId: null, sampleId, type: 'Sample', description: '', comments: '',
        concentration: null, factor: '1', values: {},
      })));
    expect(new Set(grown.template.rows.map((row) => row.id)).size).toBe(8);
    const shrink = planSampleGroupResize(template, 1);
    if (shrink.kind !== 'shrink') throw new Error('expected explicit shrink');
    expect(shrink).toMatchObject({ removedGroups: 1, removedRows: 2 });
    expect(shrink.template.rows).toEqual([0, 1, 2, 4].map((i) => template.rows[i]));
    expect(shrink.template.rows[1]).toBe(template.rows[1]);
    expect(template.rows[5]?.factor).toBe('1.0300');
  });

  it('refuses a mixed-role or unfamiliar shape atomically without deleting a different tail', () => {
    const template = countFixture();
    const altered = (change: Partial<SampleTemplate['rows'][number]>) => ({
      ...template, rows: template.rows.map((row, i) => i === 5 ? { ...row, ...change } : row),
    });
    for (const unsafe of [
      altered({ type: 'Control' }),
      altered({ sampleId: 'Conflicting same-group name' }),
      altered({ id: template.rows[0]!.id }),
      altered({ ...({ sampleStatus: 'Completed' } as Partial<SampleTemplate['rows'][number]>) }),
    ]) {
      const before = JSON.stringify(unsafe);
      expect(planSampleGroupResize(unsafe, 1).kind).toBe('invalid');
      expect(JSON.stringify(unsafe)).toBe(before);
    }
  });

  function manualCountFixture() {
    const template = countFixture();
    return { ...template, preparationMode: 'Concentration' as const, rows: template.rows.map((row, index) =>
      ({ ...row, values: {}, ...(index === 1 ? { concentration: '+000.0123000', dissolvedSolid: null } : {}) })) };
  }

  it.each(['ScanningQuant', 'WavelengthQuant'])('resizes a clean explicit manual %s without rewriting surviving rows', (methodType) => {
    const template = manualCountFixture();
    expect(planSampleGroupResize(template, 2, methodType)).toEqual({ kind: 'noop' });
    const grown = planSampleGroupResize(template, 3, methodType);
    if (grown.kind !== 'grow') throw new Error('expected additive resize');
    expect(grown.template.preparationMode).toBe('Concentration');
    expect(grown.template.columns).toBe(template.columns);
    expect(grown.template.rows.slice(0, 6).every((row, index) => row === template.rows[index])).toBe(true);
    expect(grown.template.rows[6]).toEqual({ id: grown.lastId, groupId: null, sampleId: 'Sample_6',
      type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: {} });
    const shrink = planSampleGroupResize(template, 1, methodType);
    if (shrink.kind !== 'shrink') throw new Error('expected explicit shrink');
    expect(shrink).toMatchObject({ removedGroups: 1, removedRows: 2 });
    expect(shrink.template.rows.every((row, index) => row === template.rows[[0, 1, 2, 4][index]!])).toBe(true);
    expect(shrink.template.rows[1]).toMatchObject({ concentration: '+000.0123000', dissolvedSolid: null });
    expect(template.rows[5]?.factor).toBe('1.0300');
    expect(appendOrdinarySampleMember(template, template.rows[1]!)).toBeUndefined();
  });

  it.each([
    ['Scan', 'None'], ['Scan', 'Factor'], ['Scan', 'Dilution'], ['Scan', 'DissolvedSolid'],
    ['WavelengthProgram', 'DissolvedAndDilution'], ['TimeDrive', 'SubstrateConcentration'],
    ['ScanningQuant', 'DissolvedSolid'], ['WavelengthQuant', 'DissolvedAndDilution'],
    ['WavelengthQuant', 'Concentration'],
  ])('appends groups without rewriting %s %s inputs', (methodType, preparationMode) => {
    const base = manualCountFixture();
    const id = crypto.randomUUID();
    const template: SampleTemplate = { ...base, preparationMode, replicatesPerSample: 2,
      columns: [{ id, name: 'Custom', kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [] }],
      display: { columns: [{ columnId: 'description', hidden: true }] },
      rows: base.rows.map((row, i) => i === 2 ? { ...row, values: { [id]: 'keep' } } : i === 1 && methodType.endsWith('Quant') && preparationMode !== 'Concentration'
        ? { ...row, dissolvedSolid: { weightMg: '1.2300', preparationVolumeMl: '10.00' } } : row),
    };
    const plan = planSampleGroupResize(template, 4, methodType);
    if (plan.kind !== 'grow') throw new Error('expected additive resize');
    expect(plan.template.display).toBe(template.display);
    expect(plan.template.columns).toBe(template.columns);
    expect(countSampleGroups(plan.template)).toBe(4);
    template.rows.forEach((row, i) => expect(plan.template.rows[i]).toBe(row));
    const added = plan.template.rows.slice(template.rows.length);
    expect(added).toHaveLength(4);
    expect(added.every(row => row.type === 'Sample' && row.dissolvedSolid == null && row.concentration == null)).toBe(true);
    expect(planSampleGroupResize(template, 1, methodType).kind).toBe('invalid');
  });

  it('rejects unsupported preparation shapes and conflicting identities', () => {
    const template = manualCountFixture();
    const id = crypto.randomUUID();
    const alter = (change: Partial<SampleTemplate['rows'][number]>) => ({
      ...template, rows: template.rows.map((row, index) => index === 1 ? { ...row, ...change } : row),
    });
    for (const blocked of [
      { ...template, preparationMode: 'Unrecognized' },
      { ...template, ...{ unknown: null } },
      alter({ dissolvedSolid: { weightMg: null, preparationVolumeMl: null } }),
      alter({ values: { [id]: null } }),
      alter({ sipper: {} }),
      alter({ ...({ unknown: null } as Partial<SampleTemplate['rows'][number]>) }),
      alter({ id: 'invalid' }),
      alter({ id: template.rows[0]!.id }),
    ] satisfies SampleTemplate[]) {
      expect(planSampleGroupResize(blocked, 1, 'WavelengthQuant').kind).toBe('invalid');
      expect(planSampleGroupResize(blocked, 3, 'ScanningQuant').kind).toBe('invalid');
    }
    expect(planSampleGroupResize(template, 3, 'Scan').kind).toBe('invalid');
    const collision = vi.spyOn(crypto, 'randomUUID').mockReturnValue(template.rows[0]!.id as ReturnType<Crypto['randomUUID']>);
    try { expect(planSampleGroupResize(template, 3, 'ScanningQuant').kind).toBe('invalid'); }
    finally { collision.mockRestore(); }
  });

  it.each([['WavelengthQuant', 'Concentration'], ['Scan', 'DissolvedAndDilution']])(
    'grows %s %s through the actual sample count input', async (methodType, preparationMode) => {
      const user = userEvent.setup();
      const template = { ...manualCountFixture(), preparationMode };
      const apply = vi.fn().mockReturnValue(true);
      render(<MethodSampleInfoSection value={template} methodType={methodType} onChange={vi.fn()}
        resize={{ editSeq: 4, apply }} />);
      const count = screen.getByRole('textbox', { name: 'Samples' });
      expect(count).toHaveValue('2');
      await user.clear(count);
      await user.type(count, '3');
      await user.keyboard('{Enter}');
      expect(apply).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
        preparationMode, rows: expect.arrayContaining(template.rows),
      }), template, 4);
    });

  it('scopes local keyboard commands to uncommitted count text and cancels it when focus leaves the document', async () => {
    const user = userEvent.setup();
    const apply = vi.fn();
    render(<>
      <button type="button">另一份文档</button>
      <div role="tabpanel" aria-label="方法">
        <MethodSampleInfoSection value={countFixture()} methodType="Scan" onChange={() => undefined}
          resize={{ editSeq: 1, apply }} />
      </div>
    </>);
    const count = screen.getByRole('textbox', { name: 'Samples' });
    expect(count).not.toHaveAttribute('data-document-shortcuts');
    await user.clear(count);
    await user.type(count, '1');
    expect(count).toHaveAttribute('data-document-shortcuts', 'local');
    expect(screen.getByText('Enter to confirm, Esc to cancel.')).toBeVisible();
    await user.keyboard('{Escape}');
    expect(count).toHaveValue('2');
    expect(count).not.toHaveAttribute('data-document-shortcuts');
    await user.clear(count);
    await user.type(count, '1');
    await user.click(screen.getByRole('button', { name: '另一份文档' }));
    expect(count).toHaveValue('2');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(apply).not.toHaveBeenCalled();
  });

  it('confirms decreases explicitly, restores focus, and rechecks the current edit sequence and active tab', async () => {
    const user = userEvent.setup();
    const template = countFixture();
    const change = vi.fn();
    const apply = vi.fn().mockReturnValue(true);
    const view = (editSeq: number, active = true, blockedReason?: string) =>
      <MethodSampleInfoSection value={template} methodType="Scan" active={active} onChange={change}
        resize={{ editSeq, blockedReason, apply }} />;
    const ui = render(view(4));
    const count = screen.getByRole('textbox', { name: 'Samples' });
    expect(count).toHaveValue('2');
    const resize = async (text: string) => {
      await user.clear(count);
      await user.type(count, text);
      await user.keyboard('{Enter}');
    };
    await resize('2');
    expect(apply).not.toHaveBeenCalled();
    await resize('1e2');
    expect(screen.getByText('Enter a whole number of sample groups from 1 to 999.')).toBeVisible();
    expect(apply).not.toHaveBeenCalled();
    await resize('1');
    const confirm = () => screen.getByRole('dialog', { name: 'Reduce sample groups' });
    expect(within(confirm()).getByText(/1 Sample groups \(2 rows\)/u)).toBeVisible();
    expect(apply).not.toHaveBeenCalled();
    await user.click(within(confirm()).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(count).toHaveFocus());
    expect(count).toHaveValue('2');
    expect(apply).not.toHaveBeenCalled();

    await resize('1');
    const staleButton = within(confirm()).getByRole('button', { name: 'Remove sample groups' });
    ui.rerender(view(6)); // The same array can return after undo; editSeq still changed.
    fireEvent.click(staleButton);
    expect(apply).not.toHaveBeenCalled();
    await resize('1');
    ui.rerender(view(6, false));
    expect(count).toBeDisabled();
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Reduce sample groups' })).not.toBeInTheDocument());
    ui.rerender(view(7, true, '当前附件不支持批量调整'));
    expect(count).toBeDisabled();
    expect(screen.getByText('当前附件不支持批量调整')).toBeVisible();
    ui.rerender(view(8));

    await resize('1');
    await user.click(within(confirm()).getByRole('button', { name: 'Remove sample groups' }));
    expect(apply).toHaveBeenCalledTimes(1);
    expect(apply).toHaveBeenCalledWith({
      ...template, rows: [0, 1, 2, 4].map((i) => template.rows[i]),
    }, template, 8);
    expect(change).not.toHaveBeenCalled();
  });
});

describe('Method Sample Info', () => {
  it('promotes a configured singleton through the Inspector without replacing its identity or touching other rows', async () => {
    const user = userEvent.setup();
    const base = countFixture();
    const [first, ...other] = base.rows;
    const selected = { ...first!, factor: '1.000000000000000000001', values: { opaque: null } };
    const template = { ...base, replicatesPerSample: 2, rows: [selected, ...other] };
    const change = vi.fn();
    render(<MethodSampleInfoSection value={template} methodType="Scan" onChange={change}
      locate={{ path: `${SAMPLE_PATH}.rows[0].type`, target: { kind: 'row', field: 'type', id: selected.id } }} />);
    await user.click(screen.getByRole('combobox', { name: 'Sample type' }));
    await user.click(screen.getByRole('option', { name: 'Sample' }));
    expect(change).toHaveBeenCalledTimes(1);
    const changed = change.mock.calls[0]![0] as SampleTemplate;
    const [anchor, replica, ...remaining] = changed.rows;
    expect(anchor).toEqual({ ...selected, type: 'Sample' });
    expect(replica?.id).not.toBe(anchor?.id);
    expect(replica).toEqual({ ...anchor, id: replica?.id, groupId: selected.id, cell: undefined });
    expect(replica?.values).not.toBe(anchor?.values);
    expect(remaining.every((row, i) => row === other[i])).toBe(true);
    const detached = changeSampleRole(changed, replica!, 'Control', 'Scan')!;
    expect(detached.rows).toHaveLength(changed.rows.length);
    expect(detached.rows.map(row => row.id)).toEqual(changed.rows.map(row => row.id));
    expect(detached.rows[0]).toBe(anchor);
  });

  it('never partially promotes on a generated UUID collision, or expands ordinary unsupported and legacy roles', () => {
    const base = countFixture();
    const selected = base.rows[0]!;
    const template = { ...base, replicatesPerSample: 2 };
    const random = vi.spyOn(crypto, 'randomUUID').mockReturnValue(selected.id as ReturnType<Crypto['randomUUID']>);
    try {
      expect(changeSampleRole(template, selected, 'Sample', 'Scan')).toBeNull();
      expect(template.rows[0]?.type).toBe('Blank');
      expect(changeSampleRole(base, selected, 'Sample', 'Scan')?.rows).toHaveLength(base.rows.length);
      expect(changeSampleRole(template, selected, 'Sample', 'WavelengthQuant')?.rows).toHaveLength(base.rows.length);
      expect(changeSampleRole(template, selected, 'Sample')?.rows).toHaveLength(base.rows.length);
    } finally { random.mockRestore(); }
  });

  it('defaults to empty method rows, adds a standard row, and adapts concentration to the role', async () => {
    const user = userEvent.setup();
    render(<Fixture methodType="WavelengthQuant" />);
    expect(await screen.findByText(/No default sample rows yet/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Add Row' }));
    const inspector = within(screen.getByRole('complementary', { name: 'Selected Sample Inspector' }));
    expect(inspector.getByRole('textbox', { name: /Sample ID/ })).toHaveValue('Sample_1');
    expect(inspector.getByRole('combobox', { name: 'Sample type' })).toHaveTextContent('Sample');
    expect(inspector.getByRole('textbox', { name: 'Concentration' })).not.toBeRequired();
    expect(inspector.queryByRole('textbox', { name: 'Factor' })).not.toBeInTheDocument();
    await user.click(inspector.getByRole('combobox', { name: 'Sample type' }));
    await user.click(screen.getByRole('option', { name: 'Standard' }));
    expect(inspector.getByRole('textbox', { name: /Concentration/ })).toBeRequired();
    await user.click(inspector.getByRole('combobox', { name: 'Sample type' }));
    await user.click(screen.getByRole('option', { name: 'Control' }));
    expect(inspector.getByRole('textbox', { name: /Concentration/ })).toBeRequired();
    expect(inspector.queryByRole('combobox', { name: 'Replicate group' })).not.toBeInTheDocument();
    await user.click(inspector.getByRole('combobox', { name: 'Sample type' }));
    await user.click(screen.getByRole('option', { name: 'Blank' }));
    expect(inspector.getByRole('textbox', { name: 'Concentration' })).not.toBeRequired();
  });

  it('distinguishes required concentration from an ordinary missing or zero value in frozen views', async () => {
    const { row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const template = {
      ...EMPTY_SAMPLE_TEMPLATE,
      display: { columns: [{ columnId: 'concentration' }, { columnId: 'sampleId' }, { columnId: 'type' }] },
      rows: [
        { ...row, id: 'blank', sampleId: 'Blank sample', type: 'Blank' },
        { ...row, id: 'ordinary', sampleId: 'Ordinary sample', type: 'Sample' },
        { ...row, id: 'standard', sampleId: 'Calibration standard', type: 'Standard', concentration: '  ' },
        { ...row, id: 'control', sampleId: 'Quality control', type: 'Control', concentration: '0.000' },
      ],
    };
    const view = render(<MethodSampleInfoSection value={template} methodType="WavelengthQuant" />);
    const cell = (id: string) => view.container.querySelector<HTMLElement>(`[row-id="${id}"] [col-id="concentration"]`);
    await waitFor(() => expect(cell('control')).toBeInTheDocument());
    expect(view.container.querySelector('table')).not.toBeInTheDocument();
    expect(cell('blank')).toHaveTextContent('—');
    expect(cell('ordinary')).toHaveTextContent('—');
    expect(cell('standard')).toHaveTextContent('Required');
    expect(cell('control')).toHaveTextContent('0.000');

    view.rerender(<MethodSampleInfoSection value={template} methodType="Scan" />);
    await waitFor(() => expect(screen.queryByRole('columnheader', { name: 'Concentration' })).not.toBeInTheDocument());
    expect(screen.queryByText('Required', { exact: true })).not.toBeInTheDocument();
  });

  it('locates an issue in a previously unselected row and retains invalid working values', async () => {
    const user = userEvent.setup();
    const fixture = render(<Fixture />);
    await user.click(screen.getByRole('button', { name: 'Add Row' }));
    await user.type(screen.getByRole('textbox', { name: 'Factor' }), 'bad');
    await user.click(screen.getByRole('button', { name: 'Add Row' }));
    expect(screen.getByRole('textbox', { name: 'Factor' })).toHaveValue('1');
    const path = `${SAMPLE_PATH}.rows[0].factor`;
    fixture.rerender(<Fixture locate={{ path }} fieldErrors={{ [path]: '因子必须为有效数字。' }} />);
    expect(screen.getByRole('textbox', { name: 'Factor' })).toHaveFocus();
    expect(screen.getByRole('textbox', { name: 'Factor' })).toHaveValue('1bad');
    expect(screen.getByText('因子必须为有效数字。')).toBeInTheDocument();
  });

  it('locates the same row by UUID even if its old server index now belongs to another row', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const bad = { ...second.row, factor: 'not-a-number' };
    render(<MethodSampleInfoSection value={{ ...second.template, rows: [bad, first.row] }}
      methodType="Scan" onChange={() => undefined}
      locate={{ path: `${SAMPLE_PATH}.rows[1].factor`, target: { kind: 'row', id: bad.id, field: 'factor' } }} />);
    const input = screen.getByRole('textbox', { name: 'Factor' });
    expect(input).toHaveFocus();
    expect(input).toHaveValue('not-a-number');
  });

  it('keeps raw Issue focus in the Inspector after row reorder and offers a grid action only for a current Issue', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const change = vi.fn();
    const bad = { ...second.row, factor: 'not-a-number' };
    const path = `${SAMPLE_PATH}.rows[1].factor`;
    const value = { ...second.template, rows: [bad, first.row] };
    const ui = render(<MethodSampleInfoSection value={value}
      methodType="Scan" onChange={change} fieldErrors={{ [path]: 'Invalid factor' }}
      locate={{ path, target: { kind: 'row', id: bad.id, field: 'factor' } }} />);
    const input = screen.getByRole('textbox', { name: 'Factor' });
    expect(input).toHaveFocus();
    expect(input).toHaveValue('not-a-number');
    expect(screen.getByRole('button', { name: 'Locate in table' })).toBeEnabled();
    ui.rerender(<MethodSampleInfoSection value={value} methodType="Scan" onChange={change} />);
    expect(screen.queryByRole('button', { name: 'Locate in table' })).not.toBeInTheDocument();
    expect(change).not.toHaveBeenCalled();
  });

  it('only offers grid navigation for the exact visible custom column identity', () => {
    const added = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const id = 'd480fef6-3d9f-41f8-95c3-12b4fe9ce1de';
    const column = { id, name: '浓度补充', kind: 'DataEntry', fieldType: 'Number', unit: null, required: false, choices: [] };
    const value = { ...added.template, columns: [column] };
    const renderFor = (field: string, hidden = false) => <MethodSampleInfoSection value={{
      ...value, display: { columns: [{ columnId: id, hidden }] },
    }} methodType="Scan" onChange={() => undefined}
      locate={{ path: `${SAMPLE_PATH}.rows[0].${field}`, target: { kind: 'row', id: added.row.id, field } }} />;
    const ui = render(renderFor('values.' + id));
    expect(screen.getByRole('button', { name: 'Locate in table' })).toBeEnabled();
    ui.rerender(renderFor('values.' + column.name));
    expect(screen.queryByRole('button', { name: 'Locate in table' })).not.toBeInTheDocument();
    ui.rerender(renderFor('values.' + id, true));
    expect(screen.queryByRole('button', { name: 'Locate in table' })).not.toBeInTheDocument();
  });

  it('initializes new quantitative rows with the configured preparation volumes', () => {
    const { row } = addSampleRow({
      ...EMPTY_SAMPLE_TEMPLATE, preparationMode: 'DissolvedAndDilution',
      formatSettings: { defaultVolumes: { preparationVolumeMl: 10, aliquotVolumeMl: 2, finalVolumeMl: 50 } },
    }, 'ScanningQuant');
    expect(row.dissolvedSolid).toEqual({
      weightMg: null, preparationVolumeMl: '10', dilution: { aliquotVolumeMl: '2', finalVolumeMl: '50' },
    });
  });

  it('keeps a grid override local when defaults change and restores inheritance on clear', async () => {
    const { template } = addSampleRow(addSampleRow(EMPTY_SAMPLE_TEMPLATE).template);
    const onChange = vi.fn();
    const section = (rows: typeof template.rows, volume: number) =>
      <MethodSampleInfoSection methodType="Scan" onChange={onChange} value={{ ...template, rows,
        preparationMode: 'Dilution', formatSettings: { defaultVolumes: { finalVolumeMl: volume } },
      }} />;
    const ui = render(section(template.rows, 50));
    const grid = getGridApi('.ag-root')!;
    const colKey = 'finalVolumeMl';
    const node = (index: number) => grid.getDisplayedRowAtIndex(index)!;
    const cell = (index: number) => grid.getCellValue({ rowNode: node(index), colKey });
    await waitFor(() => expect(cell(0)).toBe('50'));
    expect(grid.getColumn(colKey)?.isCellEditable(node(0))).toBe(true);
    node(0).setDataValue(colKey, '25.00');
    await waitFor(() => expect(onChange).toHaveBeenCalledOnce());
    ui.rerender(section(onChange.mock.calls[0][0].rows, 60));
    await waitFor(() => expect(cell(0)).toBe('25.00'));
    expect(cell(1)).toBe('60');
    node(0).setDataValue(colKey, '');
    await waitFor(() => expect(onChange).toHaveBeenCalledTimes(2));
    ui.rerender(section(onChange.mock.calls[1][0].rows, 60));
    await waitFor(() => expect(cell(0)).toBe('60'));
  });

  it('refreshes inherited dilution volumes when table defaults change without changing rows', async () => {
    const { template } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const value = { ...template, preparationMode: 'Dilution' };
    const ui = render(<MethodSampleInfoSection methodType="Scan" value={{ ...value,
      formatSettings: { defaultVolumes: { aliquotVolumeMl: 2.5, finalVolumeMl: 50 } },
    }} />);
    const grid = getGridApi('.ag-root')!;
    const cell = (colKey: string) => grid.getCellValue({ rowNode: grid.getDisplayedRowAtIndex(0)!, colKey });
    await waitFor(() => expect(cell('aliquotVolumeMl')).toBe('2.5'));
    expect(cell('finalVolumeMl')).toBe('50');
    ui.rerender(<MethodSampleInfoSection methodType="Scan" value={value} />);
    await waitFor(() => expect(cell('finalVolumeMl')).toBe(''));
  });

  it('updates the preparation inspector and permits only supported row edits', () => {
    const { template } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const onChange = vi.fn();
    const section = (methodType: string, preparationMode: string) =>
      <MethodSampleInfoSection methodType={methodType} value={{ ...template, preparationMode,
        formatSettings: { defaultVolumes: { preparationVolumeMl: 10.5, startingVolumeMl: 2, addedVolumeMl: 0.25 } },
      }} onChange={onChange}
        locate={{ path: `${SAMPLE_PATH}.rows[0].sampleId`, target: { kind: 'row', id: template.rows[0]!.id, field: 'sampleId' } }} />;
    const ui = render(section('Scan', 'DissolvedSolid'));
    expect(screen.getByRole('textbox', { name: 'Weight (mg)' })).toBeEnabled();
    expect(screen.getByRole('textbox', { name: 'Preparation volume (mL)' })).toHaveValue('10.5');
    ui.rerender(section('TimeDrive', 'SubstrateConcentration'));
    expect(screen.queryByRole('textbox', { name: 'Weight (mg)' })).toBeNull();
    const starting = screen.getByRole('textbox', { name: 'Starting volume (mL)' });
    expect(screen.getByRole('textbox', { name: 'Starting volume (mL)' })).toHaveValue('2');
    expect(screen.getByRole('textbox', { name: 'Added volume (mL)' })).toHaveValue('0.25');
    fireEvent.change(starting, { target: { value: '3.250' } });
    expect(onChange.mock.calls[0][0].rows[0].preparationOverrides).toEqual({ startingVolumeMl: '3.250' });
    expect(onChange.mock.calls[0][0].formatSettings.defaultVolumes.startingVolumeMl).toBe(2);
    onChange.mockClear();
    ui.rerender(section('WavelengthQuant', 'DissolvedAndDilution'));
    fireEvent.change(screen.getByRole('textbox', { name: 'Weight (mg)' }), { target: { value: '1.230' } });
    expect(onChange.mock.calls[0][0].rows[0].dissolvedSolid.weightMg).toBe('1.230');
  });

  it('does not offer Issue grid focus for hidden, stale, inactive, prepared or read-only targets', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const props = { methodType: 'Scan', onChange: vi.fn() };
    const request = (field: string, id = row.id) => ({ path: `${SAMPLE_PATH}.rows[0].${field}`,
      target: { kind: 'row' as const, id, field } });
    const absent = () => expect(screen.queryByRole('button', { name: 'Locate in table' })).not.toBeInTheDocument();
    const ui = render(<MethodSampleInfoSection {...props}
      value={{ ...template, display: { columns: [{ columnId: 'description', hidden: true }] } }}
      locate={request('description')} />);
    expect(screen.queryByRole('textbox', { name: 'Description' })).not.toBeInTheDocument();
    expect(screen.getByLabelText('Sample information editor')).toHaveFocus();
    absent();
    ui.rerender(<MethodSampleInfoSection {...props} value={template} locate={request('factor', 'missing-row')} />);
    absent();
    ui.rerender(<MethodSampleInfoSection {...props} value={template} active={false} locate={request('factor')} />);
    absent();
    ui.rerender(<MethodSampleInfoSection value={template} methodType="Scan" locate={request('factor')} />);
    absent();
    ui.rerender(<MethodSampleInfoSection {...props} value={{ ...template, preparationMode: 'DissolvedSolid' }}
      methodType="WavelengthQuant" locate={request('concentration')} />);
    absent();
    expect(props.onChange).not.toHaveBeenCalled();
  });

  it('omits hidden ordinary inputs and locates an exact hidden Lot error without changing its raw data', async () => {
    const user = userEvent.setup();
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE), second = addSampleRow(first.template);
    const id = '3b20e250-cc53-4e37-9beb-23be9874782a';
    const value = {
      ...second.template,
      rows: [
        { ...first.row, values: { [id]: 'Beta' } },
        { ...second.row, description: 'raw description', comments: 'raw note', factor: '-0.0000', values: { [id]: 'Alpha' } },
      ],
      columns: [{ id, name: 'Lot', kind: 'TextSelection', fieldType: 'Enum', unit: null, required: false, choices: ['Beta'] }],
      display: { columns: ['description', 'comments', 'factor', id].map((columnId) => ({ columnId, hidden: true })) },
    };
    const snapshot = JSON.stringify(value);
    const path = `${SAMPLE_PATH}.rows[1].values.${id}`;
    const locate = { path, target: { kind: 'row', id: second.row.id, field: `values.${id}` } } as const;
    const onOpenFormat = vi.fn(), onChange = vi.fn();
    const props = { value, methodType: 'Scan', locate, onOpenFormat, onChange, fieldErrors: { [path]: '检查 Lot 的选项。' } };
    const view = render(<MethodSampleInfoSection {...props} />);
    const hiddenAction = 'View this column in Format Table';
    expect(screen.getByRole('textbox', { name: 'Sample ID' })).toHaveValue(second.row.sampleId);
    expect(screen.getByRole('textbox', { name: 'Sample ID' })).toHaveFocus();
    expect(screen.getByRole('combobox', { name: 'Sample type' })).toBeVisible();
    for (const name of ['Description', 'Comments', 'Factor']) expect(screen.queryByRole('textbox', { name })).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Lot' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: hiddenAction }));
    expect(onOpenFormat.mock.calls).toEqual([[id]]);

    view.rerender(<MethodSampleInfoSection {...props} fieldErrors={{}} />);
    expect(screen.queryByRole('button', { name: hiddenAction })).not.toBeInTheDocument();
    view.rerender(<MethodSampleInfoSection {...props} locate={{ path, target: { ...locate.target, id: 'deleted-row' } }} />);
    expect(screen.getByLabelText('Sample information editor')).toHaveFocus();
    expect(screen.queryByRole('button', { name: hiddenAction })).not.toBeInTheDocument();
    view.rerender(<MethodSampleInfoSection {...props} onChange={undefined} />);
    expect(screen.queryByRole('button', { name: hiddenAction })).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Lot' })).not.toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();
    expect(JSON.stringify(value)).toBe(snapshot);
  });

  it('hides dormant Routine values, then focuses the exact invalid row; zero is not inheritance', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const value = { ...template, rows: [{ ...row, targetTemperatureCOverride: '37 invalid' }] };
    const change = vi.fn();
    const path = `${SAMPLE_PATH}.rows[0].targetTemperatureCOverride`;
    const editor = render(<MethodSampleInfoSection value={value} methodType="Scan" onChange={change} />);
    expect(screen.queryByRole('columnheader', { name: 'Sample target temperature (°C)' })).not.toBeInTheDocument();
    const gridLocate = () => screen.queryByRole('button', { name: 'Locate in table' });
    expect(gridLocate()).not.toBeInTheDocument();
    editor.rerender(<MethodSampleInfoSection value={value} methodType="Scan" targetTemperature={25}
      onChange={change} locate={{ path, target: { kind: 'row', id: row.id, field: 'targetTemperatureCOverride' } }} />);
    const input = screen.getByRole('textbox', { name: 'Sample target temperature (°C)' });
    expect(input).toHaveFocus();
    expect(input).toHaveValue('37 invalid');
    expect(gridLocate()).toBeEnabled();
    expect(change).not.toHaveBeenCalled();
    fireEvent.change(input, { target: { value: '0' } });
    expect(change).toHaveBeenLastCalledWith(expect.objectContaining({ rows: [expect.objectContaining({ targetTemperatureCOverride: '0' })] }));
    fireEvent.change(input, { target: { value: 'Default' } });
    expect(change).toHaveBeenLastCalledWith(expect.objectContaining({ rows: [expect.objectContaining({ targetTemperatureCOverride: null })] }));
    const locate = { path, target: { kind: 'row', id: row.id, field: 'targetTemperatureCOverride' } } as const;
    change.mockClear();
    editor.rerender(<MethodSampleInfoSection value={value} methodType="Scan" targetTemperature={25} locate={locate} />);
    expect(gridLocate()).not.toBeInTheDocument();
    editor.rerender(<MethodSampleInfoSection value={value} methodType="Scan" locate={locate} onChange={change} />);
    expect(gridLocate()).not.toBeInTheDocument();
    expect(change).not.toHaveBeenCalled();
  });

  it('locates an AutoSampler row error by UUID and keeps raw override visible without replacing explicit zero', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const bad = { ...second.row, autoSampler: { position: 3, probeDepthMmOverride: 'bad input' } };
    const template = { ...second.template, rows: [bad, { ...first.row, autoSampler: { position: 2 } }] };
    const change = vi.fn();
    const path = `${SAMPLE_PATH}.rows[1].autoSampler.probeDepthMmOverride`;
    const layout = { positions: ['2','3'], returns: ['Original','2','3'], minDepth: 0, maxDepth: 152, minTime: 0, maxTime: 9999 };
    const editor = render(<MethodSampleInfoSection value={template} methodType="Scan" autoSampler={layout} onChange={change}
      locate={{ path, target: { kind: 'row', id: bad.id, field: 'autoSampler.probeDepthMmOverride' } }} />);
    const input = screen.getByRole('textbox', { name: 'Probe Depth (mm)' });
    expect(input).toHaveFocus();
    expect(input).toHaveValue('bad input');
    fireEvent.change(input, { target: { value: '0' } });
    expect(change).toHaveBeenLastCalledWith(expect.objectContaining({
      rows: [expect.objectContaining({ id: bad.id, autoSampler: { position: 3, probeDepthMmOverride: '0' } }), template.rows[1]],
    }));
    editor.rerender(<MethodSampleInfoSection value={template} methodType="Scan" onChange={change} />);
    expect(screen.queryByRole('columnheader', { name: 'Position' })).not.toBeInTheDocument();
  });

  it('reveals the exact Sipper sample timing issue on re-enable without showing a dormant column', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const bad = { ...second.row, sipper: { fillSecondsOverride: 'unfinished' } };
    const value = { ...second.template, rows: [bad, first.row] };
    const change = vi.fn();
    const path = `${SAMPLE_PATH}.rows[1].sipper.fillSecondsOverride`;
    const ui = render(<MethodSampleInfoSection value={value} methodType="Scan" onChange={change} />);
    expect(screen.queryByRole('columnheader', { name: 'Sipper Fill Time (s)' })).not.toBeInTheDocument();
    ui.rerender(<MethodSampleInfoSection value={value} methodType="Scan" sipper={{ enabled: true, fillSeconds: 2 }}
      onChange={change} locate={{ path, target: { kind: 'row', id: bad.id, field: 'sipper.fillSecondsOverride' } }} />);
    const input = screen.getByRole('textbox', { name: 'Sipper Fill Time (s)' });
    expect(input).toHaveFocus();
    expect(input).toHaveValue('unfinished');
    fireEvent.change(input, { target: { value: '0' } });
    expect(change).toHaveBeenLastCalledWith(expect.objectContaining({
      rows: [expect.objectContaining({ id: bad.id, sipper: { fillSecondsOverride: '0' } }), first.row],
    }));
  });

  it('never sends focus to the previous row index when the target UUID disappeared', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const path = `${SAMPLE_PATH}.rows[0].factor`;
    const editor = render(<MethodSampleInfoSection value={template} methodType="Scan" onChange={() => undefined}
      locate={{ path, target: { kind: 'row', id: row.id, field: 'factor' } }} />);
    expect(screen.getByRole('textbox', { name: 'Factor' })).toHaveFocus();
    editor.rerender(<MethodSampleInfoSection value={template} methodType="Scan" onChange={() => undefined}
      locate={{ path, target: { kind: 'row', id: 'removed-uuid', field: 'factor' } }} />);
    expect(screen.getByLabelText('Sample information editor')).toHaveFocus();
    expect(document.activeElement).not.toBe(screen.queryByRole('textbox', { name: 'Factor' }));
  });

  it('preserves stable group and sibling identities when making a Blank out of its original anchor', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const grouped = changeSampleGroup(second.template, second.row, first.row);
    expect(grouped.rows[1]?.sampleId).toBe(first.row.sampleId);
    const renamed = editSampleRow(grouped, first.row, { sampleId: 'Sample QC' });
    expect(renamed.rows.map((row) => row.sampleId)).toEqual(['Sample QC', 'Sample QC']);
    const detached = editSampleRow(renamed, renamed.rows[0]!, { type: 'Blank' });
    expect(detached.rows.map((row) => row.id)).toEqual([first.row.id, second.row.id]);
    expect(sampleGroupId(detached.rows[0]!)).not.toBe(sampleGroupId(detached.rows[1]!));
    expect(detached.rows[1]).toEqual(renamed.rows[1]);
  });
  it('retains other template metadata and legacy value keys when removing one column', () => {
    const { template } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const columns = ['drop', 'retain'].map((id) => (
      { id, name: id, kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [] }
    ));
    const preparation = { mode: 'Factor' };
    const withMetadata = { ...template, preparation, columns, rows: template.rows.map((row) => ({
      ...row, values: { drop: 'old', retain: null },
    })) };
    const next = removeSampleColumn(withMetadata, 'drop');
    expect(next).toEqual({ ...withMetadata, columns: [columns[1]], rows: [expect.objectContaining({ values: { retain: null } })] });
    expect(withMetadata.rows[0]?.values).toEqual({ drop: 'old', retain: null });
  });

  it('shows frozen rows and editable-context values without mutation controls in a publication', async () => {
    const user = userEvent.setup();
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const { container } = render(<MethodSampleInfoSection value={template} methodType="Scan" />);
    expect(screen.getByRole('heading', { name: 'Frozen sample information' })).toBeInTheDocument();
    expect(container.querySelector('table')).not.toBeInTheDocument();
    const sampleCell = await waitFor(() => {
      const el = container.querySelector<HTMLElement>(`[row-id="${row.id}"] [col-id="sampleId"]`);
      expect(el).toBeInTheDocument();
      return el!;
    });
    await user.click(sampleCell);
    expect(screen.getByRole('textbox', { name: /Sample ID/ })).toHaveValue('Sample_1');
    expect(screen.getByRole('textbox', { name: /Sample ID/ })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Add Row' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove' })).not.toBeInTheDocument();
  });

  it('keeps AG Grid, docked Inspector, custom column inspection, and blocks writes in read-only mode', async () => {
    const user = userEvent.setup();
    const tagColId = 'b96b9630-5cf1-4c99-8d0a-5e32b51a2e41';
    const base = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(base.template);
    const template: SampleTemplate = {
      ...second.template,
      columns: [{ id: tagColId, name: 'Batch Tag', kind: 'SampleTag', fieldType: 'Enum', unit: null, required: false, choices: ['Lot-A'] }],
      rows: [
        { ...base.row, groupId: base.row.id, factor: '1.2345', values: { [tagColId]: 'Lot-A' } },
        { ...second.row, sampleId: base.row.sampleId, groupId: base.row.id, factor: '2.5', values: { [tagColId]: 'Lot-B' } },
      ],
      display: {
        columns: [
          { columnId: tagColId },
          { columnId: 'sampleId' },
          { columnId: 'factor', precisionMode: 'DecimalPlaces', digits: 2 },
          { columnId: 'type' },
        ],
      },
    };
    const dockOpen = vi.fn();
    const onOpenFormat = vi.fn();
    const formatRef = { current: null as HTMLButtonElement | null };
    const dockTarget = document.createElement('div');
    document.body.appendChild(dockTarget);
    try {
      const { container, rerender } = render(
        <MethodSampleInfoSection
          value={template}
          methodType="Scan"
          inspectorDock={{ target: dockTarget, selected: true, open: dockOpen }}
          onOpenFormat={onOpenFormat}
          formatButtonRef={formatRef}
        />,
      );
      const gridCell = await waitFor(() => {
        const el = container.querySelector<HTMLElement>(`[row-id="${base.row.id}"] [col-id="${tagColId}"]`);
        expect(el).toBeInTheDocument();
        return el!;
      });
      expect(container.querySelector('table')).not.toBeInTheDocument();
      expect(container.querySelector('.ag-row-drag')).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Add Row' })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Add custom column' })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Paste Excel' })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /^Duplicate$/ })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Move row up' })).not.toBeInTheDocument();

      // SampleTag chips remain visible in read-only AG Grid.
      expect(gridCell).toHaveTextContent('Lot-A');

      // Inspector and Format Table buttons stay available and focusable via formatButtonRef.
      await user.click(screen.getByRole('button', { name: 'Inspector' }));
      expect(dockOpen).toHaveBeenCalledTimes(1);
      await user.click(screen.getByRole('button', { name: 'Format Table' }));
      expect(onOpenFormat).toHaveBeenCalledOnce();
      formatRef.current?.focus();
      expect(screen.getByRole('button', { name: 'Format Table' })).toHaveFocus();

      // Clicking a row selects it in the disabled Inspector; double-click and paste do not edit.
      await user.click(gridCell);
      const dock = within(dockTarget);
      expect(dock.getByRole('textbox', { name: /Sample ID/ })).toHaveValue(base.row.sampleId);
      expect(dock.getByRole('textbox', { name: /Sample ID/ })).toBeDisabled();
      await user.dblClick(gridCell);
      expect(gridCell).not.toHaveClass('ag-cell-inline-editing');
      fireEvent.paste(gridCell, { clipboardData: { getData: () => 'Lot-Z' } });
      expect(gridCell).toHaveTextContent('Lot-A');

      // Clicking a custom column header inspects it read-only without a delete button.
      const colHeader = container.querySelector<HTMLElement>(`.ag-header-cell[col-id="${tagColId}"]`)!;
      await user.click(colHeader);
      expect(dock.getByRole('textbox', { name: /Column name/ })).toHaveValue('Batch Tag');
      expect(dock.getByRole('textbox', { name: /Column name/ })).toBeDisabled();
      expect(dock.queryByRole('button', { name: 'Remove column' })).not.toBeInTheDocument();

      // Keyboard Enter on a custom column header also opens it in the Inspector.
      await user.click(gridCell);
      expect(dock.getByRole('textbox', { name: /Sample ID/ })).toBeVisible();
      colHeader.focus();
      await user.keyboard('{Enter}');
      expect(dock.getByRole('textbox', { name: /Column name/ })).toHaveValue('Batch Tag');

      // Formatted numeric values remain visible in read-only AG Grid.
      rerender(
        <MethodSampleInfoSection
          value={{ ...template, display: { columns: [{ columnId: 'factor', precisionMode: 'DecimalPlaces', digits: 2 }, { columnId: 'sampleId' }, { columnId: 'type' }] } }}
          methodType="Scan"
          inspectorDock={{ target: dockTarget, selected: true, open: dockOpen }}
          onOpenFormat={onOpenFormat}
          formatButtonRef={formatRef}
        />,
      );
      await waitFor(() => expect(container.querySelector(`[row-id="${base.row.id}"] [col-id="factor"]`)).toHaveTextContent('1.23'));

      // Replicate ordinals remain visible in read-only AG Grid.
      rerender(
        <MethodSampleInfoSection
          value={{ ...template, display: { columns: [{ columnId: 'type' }, { columnId: 'sampleId' }] } }}
          methodType="Scan"
          inspectorDock={{ target: dockTarget, selected: true, open: dockOpen }}
          onOpenFormat={onOpenFormat}
          formatButtonRef={formatRef}
        />,
      );
      await waitFor(() => expect(container.querySelector(`[row-id="${base.row.id}"] [col-id="type"]`)).toHaveTextContent('1/2'));
    } finally {
      dockTarget.remove();
    }
  });

  it('shows and hides columns in editable mode without losing raw cell values', async () => {
    const colId = 'c3c864e7-2e4d-45c4-b08d-f53894c5b2f8';
    const added = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const base: SampleTemplate = {
      ...added.template,
      columns: [{ id: colId, name: 'Note', kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [] }],
      rows: [{ ...added.row, values: { [colId]: 'keep-001.20' } }],
      display: { columns: [{ columnId: colId, hidden: false }, { columnId: 'sampleId' }, { columnId: 'type' }] },
    };
    const { container, rerender } = render(<MethodSampleInfoSection value={base} methodType="Scan" onChange={vi.fn()} />);
    await waitFor(() => expect(container.querySelector(`[col-id="${colId}"]`)).toBeInTheDocument());
    expect(container.querySelector(`[row-id="${added.row.id}"] [col-id="${colId}"]`)).toHaveTextContent('keep-001.20');

    rerender(<MethodSampleInfoSection value={{ ...base, display: { columns: [{ columnId: colId, hidden: true }, { columnId: 'sampleId' }, { columnId: 'type' }] } }} methodType="Scan" onChange={vi.fn()} />);
    await waitFor(() => expect(container.querySelector(`.ag-header-cell[col-id="${colId}"]`)).not.toBeInTheDocument());

    rerender(<MethodSampleInfoSection value={{ ...base, display: { columns: [{ columnId: colId, hidden: false }, { columnId: 'sampleId' }, { columnId: 'type' }] } }} methodType="Scan" onChange={vi.fn()} />);
    await waitFor(() => expect(container.querySelector(`[row-id="${added.row.id}"] [col-id="${colId}"]`)).toHaveTextContent('keep-001.20'));
  });

  it('copies a group anchor as an independent row and moves a whole group without renumbering other rows', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const third = addSampleRow(second.template);
    const fourth = addSampleRow(third.template);
    // Existing groups may have non-adjacent members. Moving one block must not reorder unrelated rows.
    const grouped = changeSampleGroup(fourth.template, third.row, first.row);
    const renamed = editSampleRow(grouped, grouped.rows[0]!, { description: 'anchor', values: { custom: null } });
    const duplicate = duplicateSampleGroup(renamed, renamed.rows[2]!);
    expect(duplicate.row).toMatchObject({ groupId: null, description: 'anchor', values: { custom: null } });
    expect(duplicate.row?.id).not.toBe(first.row.id);
    expect(duplicate.row?.sampleId).not.toBe(first.row.sampleId);
    expect(duplicate.template.rows.map((row) => row.id)).toEqual([
      first.row.id, second.row.id, third.row.id, duplicate.row?.id, fourth.row.id,
    ]);

    expect(moveSampleGroup(renamed, first.row.id, first.row.id)).toBe(renamed);
    const moved = moveSampleGroup(renamed, first.row.id, fourth.row.id);
    expect(moved.rows.map((row) => row.id)).toEqual([second.row.id, fourth.row.id, first.row.id, third.row.id]);
    expect(sampleGroupId(moved.rows.at(-1)!)).toBe(first.row.id);
    const removed = removeSampleGroup(moved, first.row.id);
    expect(removed.template.rows.map((row) => row.id)).toEqual([second.row.id, fourth.row.id]);
    expect(removed.row?.id).toBe(fourth.row.id);
  });

  it.each([
    { title: 'first down to interleaved middle', order: ['A1', 'B1', 'C1', 'B2'],
      from: 'A', to: 'B', expected: ['B1', 'A1', 'C1', 'B2'] },
    { title: 'middle down without crossing the next group', order: ['A1', 'B1', 'C1', 'B2', 'D1', 'C2'],
      from: 'B', to: 'C', expected: ['A1', 'C1', 'B1', 'B2', 'D1', 'C2'] },
    { title: 'last up to interleaved middle', order: ['A1', 'B1', 'C1', 'B2', 'D1', 'C2'],
      from: 'D', to: 'B', expected: ['A1', 'D1', 'B1', 'C1', 'B2', 'C2'] },
    { title: 'first down to the end', order: ['A1', 'B1', 'C1', 'B2', 'D1', 'C2'],
      from: 'A', to: 'D', expected: ['B1', 'C1', 'B2', 'D1', 'C2', 'A1'] },
  ])('moves the logical group $title without changing any row object or relative survivor order', ({ order, from, to, expected }) => {
    const { row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const rows = order.map(id => {
      const values: SampleTemplate['rows'][number]['values'] = {};
      if (id.endsWith('2')) values.note = null;
      return { ...row, id, sampleId: id[0]!, groupId: id[0]!, factor: '1.0300', values };
    });
    const template = { ...EMPTY_SAMPLE_TEMPLATE, rows };

    const moved = moveSampleGroup(template, from, to);
    expect(moved.rows.map(row => row.id)).toEqual(expected);
    for (const [index, id] of expected.entries())
      expect(moved.rows[index]).toBe(rows.find(row => row.id === id));
    expect(moved.rows.filter(row => sampleGroupId(row) !== from))
      .toEqual(rows.filter(row => sampleGroupId(row) !== from));
    expect(moved.columns).toBe(template.columns);
  });

  it('keeps the same template for empty, stale and same-group moves', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    expect(moveSampleGroup(template, 'missing', sampleGroupId(row))).toBe(template);
    expect(moveSampleGroup(template, sampleGroupId(row), 'missing')).toBe(template);
    expect(moveSampleGroup(template, sampleGroupId(row), sampleGroupId(row))).toBe(template);
    expect(moveSampleGroup(EMPTY_SAMPLE_TEMPLATE, 'missing', 'also missing')).toBe(EMPTY_SAMPLE_TEMPLATE);
  });

  it('keeps add/import, row ordering and table configuration in separate keyboard groups', async () => {
    const user = userEvent.setup();
    const format = vi.fn();
    render(<MethodSampleInfoSection methodType="Scan" onChange={vi.fn()} onOpenFormat={format} />);
    const add = within(screen.getByRole('group', { name: 'Add and import samples' }));
    expect(add.getByRole('button', { name: 'Add Row' })).toBeEnabled();
    expect(screen.getByRole('button', { name: /Paste Excel/ })).toBeEnabled();
    const order = within(screen.getByRole('group', { name: 'Order and remove samples' }));
    expect(order.getByRole('button', { name: 'Move row up' })).toBeDisabled();
    expect(order.getByRole('button', { name: 'Remove' })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Add custom column' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add row to group' })).not.toBeInTheDocument();
    const formatButton = screen.getByRole('button', { name: 'Format Table' });
    formatButton.focus();
    await user.keyboard('{Enter}');
    expect(format).toHaveBeenCalledOnce();
  });

  it('selects the copied or neighboring row in the inspector after a toolbar mutation', async () => {
    const user = userEvent.setup();
    render(<Fixture />);
    const add = screen.getByRole('button', { name: 'Add Row' });
    const duplicate = screen.getByRole('button', { name: /^Duplicate$/ });
    expect(duplicate).toBeDisabled();
    await user.click(add);
    expect(screen.queryByRole('textbox', { name: 'Comments' })).not.toBeInTheDocument();
    const description = screen.getByRole('textbox', { name: 'Description' });
    expect(description.tagName).toBe('TEXTAREA');
    await user.type(description, 'retain me');
    await user.click(duplicate);
    expect(screen.getByRole('textbox', { name: /Sample ID/ })).toHaveValue('Sample_2');
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('retain me');
    await user.click(screen.getByRole('button', { name: 'Move row up' }));
    expect(screen.getByRole('textbox', { name: /Sample ID/ })).toHaveValue('Sample_2');
    await user.click(screen.getByRole('button', { name: 'Remove' }));
    expect(screen.getByRole('textbox', { name: /Sample ID/ })).toHaveValue('Sample_1');
  });

  it.each([
    { order: ['A1', 'B1', 'C1', 'A2', 'B2', 'C2'], selected: 'C2', neighbor: 'B1' },
    { order: ['A1', 'B1', 'C1', 'A2', 'B2', 'C2'], selected: 'B2', neighbor: 'C1' },
    { order: ['A1', 'A2', 'B1', 'B2'], selected: 'B1', neighbor: 'A1' },
    { order: ['A1', 'X1', 'A2', 'B1', 'B2'], selected: 'B2', neighbor: 'X1' },
    { order: ['X1', 'Y1', 'Z1'], selected: 'Y1', neighbor: 'Z1' },
    { order: ['X1', 'Y1', 'Z1'], selected: 'Z1', neighbor: 'Y1' },
    { order: ['A1', 'A2'], selected: 'A2', neighbor: undefined },
    { order: ['X1'], selected: 'X1', neighbor: undefined },
  ])('deletes $selected from $order without touching physical order and selects $neighbor', ({ order, selected, neighbor }) => {
    const { row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const rows = order.map(label => ({ ...row, id: label, sampleId: label[0]!,
      groupId: /^[ABC]/u.test(label) ? label[0]! : null, description: label,
      factor: '-0.0250050000010000000001', values: { optional: null },
    }));
    const source = { ...EMPTY_SAMPLE_TEMPLATE, rows };
    const selectedRow = rows.find(item => item.id === selected)!;
    const group = sampleGroupId(selectedRow);
    const remaining = rows.filter(entry => sampleGroupId(entry) !== group);
    const removed = removeSampleGroup(source, group);
    expect(removed.template.rows.map(entry => entry.id)).toEqual(remaining.map(entry => entry.id));
    removed.template.rows.forEach((entry, index) => expect(entry).toBe(remaining[index]));
    expect(removed.row?.id).toBe(neighbor);
    expect(source.rows).toBe(rows);
    expect(removeSampleGroup(source, 'not-a-group').template).toBe(source);
  });

  it('selects the previous logical first member in the inspector after removing the last interleaved repeat group', async () => {
    const user = userEvent.setup();
    const { row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const groups = Object.fromEntries(['A', 'B', 'C'].map(label => [label, crypto.randomUUID()]));
    const rows = ['A1', 'B1', 'C1', 'A2', 'B2', 'C2'].map(label => ({ ...row, id: crypto.randomUUID(),
      sampleId: label[0]!, groupId: groups[label[0]!]!, description: label, factor: '-0.0000' }));
    const template: SampleTemplate = { ...EMPTY_SAMPLE_TEMPLATE, rows };
    const onChange = vi.fn();
    function Controlled() {
      const [current, setCurrent] = useState(template);
      return <MethodSampleInfoSection methodType="Scan" value={current} onChange={next => { setCurrent(next); onChange(next); }} />;
    }
    const { container } = render(<Controlled />);
    const gridRow = (id: string) => container.querySelector<HTMLElement>(`[role="row"][row-id="${id}"]`)!;
    const sourceCell = () => gridRow(rows[5]!.id)?.querySelector<HTMLElement>('[col-id="sequence"]');
    await waitFor(() => expect(sourceCell()).toBeInTheDocument());
    await user.click(sourceCell()!);
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('C2');
    await user.click(screen.getByRole('button', { name: 'Remove' }));
    expect(onChange).toHaveBeenCalledExactlyOnceWith({ ...template, rows: [rows[0], rows[1], rows[3], rows[4]] });
    await waitFor(() => expect(gridRow(rows[1]!.id)).toHaveAttribute('aria-selected', 'true'));
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('B1');
    expect(screen.getByRole('textbox', { name: 'Factor' })).toHaveValue('-0.0000');
  });

  it('shows replicate ordinals only in the required Type column without altering editor or paste values', async () => {
    const user = userEvent.setup();
    const { row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const rows = [
      { ...row, groupId: row.id },
      { ...row, id: crypto.randomUUID(), groupId: row.id },
      { ...row, id: crypto.randomUUID(), sampleId: 'Singleton' },
    ];
    const onChange = vi.fn();
    const { container } = render(<MethodSampleInfoSection methodType="Scan" value={{
      ...EMPTY_SAMPLE_TEMPLATE, rows, display: { columns: [{ columnId: 'type', hidden: true }, { columnId: 'sampleId' }] },
    }} onChange={onChange} />);
    const cell = (id: string, column: string) =>
      container.querySelector<HTMLElement>(`[row-id="${id}"] [col-id="${column}"]`)!;

    await waitFor(() => expect(cell(rows[2]!.id, 'type')).toBeInTheDocument());
    for (const [index, member] of rows.slice(0, 2).entries()) {
      const type = cell(member.id, 'type');
      expect(type.querySelector('[aria-hidden="true"]')).toHaveTextContent(`${index + 1}/2`);
      expect(type).toHaveTextContent(`, replicate ${index + 1} of 2`);
    }
    const singleton = cell(rows[2]!.id, 'type');
    expect(singleton.textContent).toBe('Sample');

    const first = cell(rows[0]!.id, 'type');
    await user.dblClick(first);
    await waitFor(() => expect(first).toHaveClass('ag-cell-inline-editing'));
    expect(first.textContent?.trim()).toBe('Sample');
    await user.keyboard('{Escape}');
    await user.click(singleton);
    fireEvent.paste(singleton, { clipboardData: { getData: () => 'Type\nBlank' } });
    expect(onChange).toHaveBeenCalledOnce();
    expect(onChange.mock.calls[0]?.[0].rows.map((entry: SampleTemplate['rows'][number]) => entry.type)).toEqual(['Sample', 'Sample', 'Blank']);
  });

  it('keeps the inspected sample on keyboard focus changes but selects a clicked row', async () => {
    const user = userEvent.setup();
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const onChange = vi.fn();
    const { container } = render(<MethodSampleInfoSection value={second.template} methodType="Scan" onChange={onChange} />);
    const cell = (id: string) => container.querySelector<HTMLElement>(`[row-id="${id}"] [col-id="sequence"]`)!;
    await waitFor(() => expect(cell(second.row.id)).toBeInTheDocument());
    await user.click(cell(first.row.id));

    expect(screen.getByRole('textbox', { name: 'Sample ID' })).toHaveValue(first.row.sampleId);
    await user.keyboard('{ArrowDown}');
    await act(() => new Promise<void>(resolve => setTimeout(resolve, 25)));
    expect(cell(second.row.id)).toHaveFocus();
    expect(screen.getByRole('textbox', { name: 'Sample ID' })).toHaveValue(first.row.sampleId);
    await user.click(cell(second.row.id));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Sample ID' })).toHaveValue(second.row.sampleId));
    expect(onChange).not.toHaveBeenCalled();
  });

  it('ignores an in-flight clipboard read when the physical slot mask changes without a template change', async () => {
    const user = userEvent.setup();
    let deliver: (raw: string) => void = () => { throw new Error('Clipboard was not requested'); };
    const pending = new Promise<string>((resolve) => { deliver = resolve; });
    const clipboard = vi.spyOn(navigator.clipboard, 'readText').mockReturnValueOnce(pending);
    const onChange = vi.fn();
    const entry = (slots: number[]) => <MethodSampleInfoSection value={EMPTY_SAMPLE_TEMPLATE}
      methodType="Scan" cellSlots={slots} onChange={onChange} />;
    const { rerender } = render(entry([1, 8]));
    await user.click(screen.getByRole('button', { name: 'Paste Excel' }));
    expect(clipboard).toHaveBeenCalledOnce();
    rerender(entry([1]));
    await act(async () => { deliver('Sample ID,Cell\nWould use stale slot,8'); await pending; });
    expect(onChange).not.toHaveBeenCalled();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    clipboard.mockRestore();
  });

  it('makes source-only diagnostics read-only instead of replaying already applied rows', async () => {
    const user = userEvent.setup();
    render(<Fixture />);
    const clipboard = vi.spyOn(navigator.clipboard, 'readText').mockRejectedValueOnce(new DOMException('Denied', 'NotAllowedError'));
    await user.click(screen.getByRole('button', { name: 'Paste Excel' }));
    const manual = within(await screen.findByRole('dialog', { name: 'Paste from Excel / CSV' }));
    const text = 'Factor\n1.0500\ninvalid';
    fireEvent.change(manual.getByRole('textbox', { name: /Tabular Data/ }), { target: { value: text } });
    await user.click(manual.getByRole('button', { name: /^Paste$/ }));
    clipboard.mockRestore();
    expect(await screen.findByText('1 row')).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: /Pasted row 3 · Factor/ }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Review raw pasted content' }));
    const source = dialog.getByRole('textbox', { name: /Tabular Data/ });
    expect(source).toHaveValue(text);
    expect(source).toHaveAttribute('readonly');
    expect(dialog.queryByRole('button', { name: /^Paste$/ })).not.toBeInTheDocument();
    await user.click(dialog.getAllByRole('button', { name: 'Close' }).at(-1)!);
    expect(screen.getByText('1 row')).toBeInTheDocument();
  });

});

it.each([
  { entered: '', existing: '', expected: 'Sample Tag', collision: false },
  { entered: 'Batch', existing: '', expected: 'Batch', collision: false },
  { entered: '', existing: '  sAmPlE tAg ', expected: '', collision: true },
  { entered: '', existing: '\u0085Sample Tag\u0085', expected: '', collision: true },
])('defaults only a new blank tag with no current-name collision ($expected)', async ({ entered, existing, expected, collision }) => {
  const user = userEvent.setup();
  const change = vi.fn<(value: SampleTemplate) => void>();
  const blankColumnId = crypto.randomUUID();
  const blankColumn: SampleTemplate['columns'][number] = {
    id: blankColumnId, name: '', kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [],
  };
  const other: SampleTemplate['columns'][number] = {
    id: crypto.randomUUID(), name: existing, kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [],
  };
  function Harness() {
    const [value, setValue] = useState<SampleTemplate>({
      ...EMPTY_SAMPLE_TEMPLATE,
      columns: existing ? [other, blankColumn] : [blankColumn],
    });
    return (
      <MethodSampleInfoSection
        value={value}
        methodType="Scan"
        locate={{ path: `${SAMPLE_PATH}.columns[${existing ? 1 : 0}].name`, target: { kind: 'column', id: blankColumnId, field: 'name' } }}
        onChange={next => { change(next); setValue(next); }}
      />
    );
  }
  render(<Harness />);
  const inspector = within(screen.getByRole('complementary', { name: 'Selected Sample Inspector' }));
  const name = inspector.getByRole('textbox', { name: /^Column name/u });
  if (entered) await user.type(name, entered);
  const before = change.mock.lastCall?.[0].columns.at(-1) ?? blankColumn;
  change.mockClear();
  await user.click(inspector.getByRole('combobox', { name: /^Column purpose/u }));
  await user.click(screen.getByRole('option', { name: /^Sample tag$/u }));
  expect(name).toHaveValue(expected);
  expect(change).toHaveBeenCalledTimes(1);
  const after = change.mock.lastCall![0];
  expect(after.columns.at(-1)).toEqual({ ...before, name: expected, kind: 'SampleTag', fieldType: 'Enum', choices: [] });
  if (existing) expect(after.columns[0]).toBe(other);
  if (collision) expect(inspector.getByText('Sample Tag is already used by another column. Enter a different name.')).toBeVisible();
});

it('rejects manual paste if row targets change while the dialog is open', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  const {row} = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
  const rows = ['A', 'B', 'C'].map(sampleId => ({ ...row, id: crypto.randomUUID(), sampleId }));
  const base = { ...EMPTY_SAMPLE_TEMPLATE, rows };
  const clipboard = vi.spyOn(navigator.clipboard, 'readText').mockRejectedValueOnce(new DOMException('Denied', 'NotAllowedError'));
  const view = render(<MethodSampleInfoSection value={base} methodType="Scan" onChange={onChange} />);
  const focusFirstRow = async () => {
    const cell = await waitFor(() => {
      const el = view.container.querySelector<HTMLElement>(`[row-id="${rows[0]!.id}"] [col-id="sequence"]`);
      expect(el).toBeInTheDocument();
      return el!;
    });
    await user.click(cell);
    expect(cell).toHaveFocus();
  };
  try {
    await focusFirstRow();
    await user.click(screen.getByRole('button', { name: 'Paste Excel' }));
    const modal = within(await screen.findByRole('dialog', { name: 'Paste from Excel / CSV' }));
    const input = modal.getByRole('textbox', { name: /Tabular Data/ });
    const raw = 'Factor\n2.0000\n3.0000';
    fireEvent.change(input, { target: { value: raw } });
    view.rerender(<MethodSampleInfoSection value={{...base, rows:[rows[0]!,rows[2]!,rows[1]!]}} methodType="Scan" onChange={onChange} />);
    await user.click(modal.getByRole('button', {name:/^Paste$/}));
    expect(onChange).not.toHaveBeenCalled();
    expect(input).toHaveValue(raw);
    expect(modal.getByRole('alert')).toHaveTextContent('Sample table changed');
    await user.click(modal.getByRole('button', {name:'Cancel'}));
    clipboard.mockRejectedValueOnce(new DOMException('Denied', 'NotAllowedError'));
    const pasteButton = await screen.findByRole('button', { name: 'Paste Excel' });
    await focusFirstRow();
    await user.click(pasteButton);
    const fresh = within(await screen.findByRole('dialog', { name: 'Paste from Excel / CSV' }));
    fireEvent.change(fresh.getByRole('textbox', { name: /Tabular Data/ }), { target: { value: raw } });
    await user.click(fresh.getByRole('button', {name:/^Paste$/}));
    expect(onChange).toHaveBeenCalledOnce();
    expect(onChange.mock.calls[0]?.[0].rows.map(({id, factor}: SampleTemplate['rows'][number]) => [id, factor])).toEqual([
      [rows[0]!.id, '2.0000'], [rows[2]!.id, '3.0000'], [rows[1]!.id, '1'],
    ]);
  } finally { clipboard.mockRestore(); }
});

it('focuses Format Table button or sample section root when locating displayColumn or replicates issues', () => {
  const replicatesLocate = {
    path: `${SAMPLE_PATH}.replicatesPerSample`,
    target: { kind: 'replicates' as const, id: 'replicatesPerSample', field: 'replicatesPerSample' },
  };
  const displayLocate = {
    path: `${SAMPLE_PATH}.display.columns[0].digits`,
    target: { kind: 'displayColumn' as const, id: 'sampleId', field: 'digits' },
  };

  const ui = render(
    <MethodSampleInfoSection
      methodType="Scan"
      value={EMPTY_SAMPLE_TEMPLATE}
      onChange={vi.fn()}
      onOpenFormat={vi.fn()}
      locate={replicatesLocate}
    />,
  );
  expect(screen.getByRole('button', { name: 'Format Table' })).toHaveFocus();

  ui.rerender(
    <MethodSampleInfoSection
      methodType="Scan"
      value={EMPTY_SAMPLE_TEMPLATE}
      onChange={undefined}
      onOpenFormat={undefined}
      locate={displayLocate}
    />,
  );
  expect(screen.getByLabelText('Frozen sample information')).toHaveFocus();
});

it('resolves fallback display column path without target using template.display', () => {
  const template = {
    ...EMPTY_SAMPLE_TEMPLATE,
    display: { columns: [{ columnId: 'factor', precisionMode: 'DecimalPlaces' as const, digits: 2 }] },
  };
  render(
    <MethodSampleInfoSection
      methodType="Scan"
      value={template}
      onChange={vi.fn()}
      onOpenFormat={vi.fn()}
      locate={{ path: `${SAMPLE_PATH}.display.columns[0].digits` }}
    />,
  );
  expect(screen.getByRole('button', { name: 'Format Table' })).toHaveFocus();
});
