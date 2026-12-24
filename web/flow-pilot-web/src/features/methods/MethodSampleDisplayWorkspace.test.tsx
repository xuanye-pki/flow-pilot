import { Activity } from 'react';
import { getGridApi } from 'ag-grid-community';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { MethodSampleDisplayWorkspace } from './MethodSampleDisplayWorkspace';
import { addSampleRow, duplicateSampleGroup, EMPTY_SAMPLE_TEMPLATE, planSampleReplicates, sampleGroupId } from './methodSampleTemplate';

function fixture() {
  const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
  return {
    template: { ...template, rows: [{ ...row, factor: '0.0250050000010000' }] },
    methodName: '真实方法', methodType: 'Scan', active: true, stale: false,
    onDirty: vi.fn(), onApply: vi.fn(), onClose: vi.fn(),
  };
}

function columnList() {
  return screen.getByRole('list', { name: 'Column order' });
}

function columnRows() {
  return within(columnList()).getAllByRole('listitem');
}

function columnButton(name: string) {
  return within(columnList()).getByRole('button', { name });
}

function dragColumn(from: string) {
  const row = (id: string) => columnRows().find((item) => item.dataset.formatColumn === id)!;
  const handle = within(row(from)).getByTitle('Drag to reorder column');
  const values = new Map<string, string>();
  const dataTransfer = {
    get types() { return [...values.keys()]; },
    setData: (type: string, value: string) => { values.set(type, value); },
    getData: (type: string) => values.get(type) ?? '',
    effectAllowed: '',
    dropEffect: '',
  };
  fireEvent.dragStart(handle, { dataTransfer });
  return {
    drop: (to: string) => {
      fireEvent.dragOver(row(to), { dataTransfer });
      fireEvent.drop(row(to), { dataTransfer });
    },
    end: () => fireEvent.dragEnd(handle, { dataTransfer }),
  };
}

describe('Format Table workspace', () => {
  it('switches preparation columns in place and restores a hidden factor', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} template={{ ...props.template,
      display: { columns: [{ columnId: 'factor', hidden: true }] },
    }} />);
    async function choose(name: string) {
      await user.click(screen.getByRole('combobox', { name: 'Preparation mode' }));
      await user.click(await screen.findByRole('option', { name }));
      await user.click(screen.getByRole('tab', { name: 'Columns' }));
    }
    await choose('Dissolved solid');
    expect(within(columnList()).getByText('Weight (mg)')).toBeVisible();
    expect(columnButton('Concentration')).toBeVisible();
    await user.click(screen.getByRole('tab', { name: 'Table settings' }));
    await choose('None');
    expect(columnList()).not.toHaveTextContent(/Weight|Concentration|Factor/u);
    await user.click(screen.getByRole('tab', { name: 'Table settings' }));
    await choose('Factor');
    expect(columnButton('Factor (hidden)')).toBeVisible();
  });

  it('separates settings from columns and shows the live preview count in either pane', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} />);
    expect(screen.getByRole('tabpanel', { name: 'Table settings' })).toBeVisible();
    expect(screen.getByRole('status')).toHaveTextContent('1 rows');
    const repeats = screen.getByRole('textbox', { name: 'Replicates per sample' });
    fireEvent.change(repeats, { target: { value: '2' } });
    expect(screen.getByRole('status')).toHaveTextContent('2 rows');
    await user.click(screen.getByRole('tab', { name: 'Columns' }));
    expect(screen.queryByRole('textbox', { name: 'Replicates per sample' })).not.toBeInTheDocument();
    expect(screen.getByRole('tabpanel', { name: 'Columns' })).toBeVisible();
    expect(screen.getByRole('status')).toHaveTextContent('2 rows');
    await user.click(screen.getByRole('tab', { name: 'Table settings' }));
    fireEvent.change(repeats, { target: { value: '0' } });
    expect(screen.getByRole('status')).toHaveTextContent('1 rows');
    await user.click(screen.getByRole('tab', { name: 'Columns' }));
    await user.click(screen.getByRole('button', { name: 'Locate replicates' }));
    expect(repeats).toHaveFocus();
    expect(repeats).toHaveValue('0');
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    expect(props.onApply).not.toHaveBeenCalled();
  });

  it('proposes a resize and asks before removing distinct recorded values', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const template = planSampleReplicates(props.template, 2, 'Scan')!.apply()!;
    template.rows[1] = { ...template.rows[1]!, factor: '1.234567890123456789' };
    render(<MethodSampleDisplayWorkspace {...props} template={template} />);
    const input = screen.getByRole('textbox', { name: 'Replicates per sample' });
    expect(input).toHaveValue('2');
    await user.clear(input);
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    fireEvent.change(input, { target: { value: '1' } });
    expect(input).toHaveValue('1');
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).not.toHaveBeenCalled();
    const confirm = screen.getByRole('dialog', { name: 'Reduce sample replicate rows?' });
    expect(within(confirm).getByText(/Removes 1 rows/)).toBeVisible();
    await user.click(within(confirm).getByRole('button', { name: 'Back' }));
    expect(props.onApply).not.toHaveBeenCalled();
    await user.click(await screen.findByRole('button', { name: 'Apply format' }));
    await user.click(screen.getByRole('button', { name: 'Confirm and apply' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith(undefined, undefined, 1);
    expect(template.rows[1]!.factor).toBe('1.234567890123456789');
  });

  it('keeps legacy rows, grows Sample/Standard only, and uses configured size for Add and Copy', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const blank = { ...addSampleRow(template).row, type: 'Blank' };
    const normal = { ...addSampleRow({ ...template, rows: [row, blank] }).row, type: 'Standard' };
    const manualMember = { ...row, id: crypto.randomUUID(), groupId: row.id, factor: '1.234567890123456789' };
    const before = { ...template, rows: [row, blank, manualMember, normal] };
    expect(before.replicatesPerSample).toBeUndefined();
    const plan = planSampleReplicates(before, 3, 'Scan')!;
    expect(plan).toMatchObject({ removed: 0, added: 3 });
    const after = plan.apply()!;
    expect(after.rows).toHaveLength(7);
    expect(after.rows.slice(0, 3)).toEqual([row, blank, manualMember]);
    expect(after.rows.filter(r => r.type === 'Standard')).toHaveLength(3);
    expect(after.rows.filter(r => r.type === 'Blank')).toEqual([blank]);
    const add = addSampleRow(after);
    const copy = duplicateSampleGroup(add.template, manualMember);
    expect(copy.template.rows.filter(r => sampleGroupId(r) === add.row.id)).toHaveLength(3);
    const copyGroup = copy.template.rows.filter(r => sampleGroupId(r) === copy.row?.id);
    expect(copyGroup).toHaveLength(3);
    expect(copyGroup.map(r => r.factor)).toEqual(['1','1','1']);
    expect(new Set(copy.template.rows.map(r => r.id)).size).toBe(copy.template.rows.length);
    const shrink = planSampleReplicates(after, 1, 'Scan')!;
    expect(shrink.removed).toBe(4);
    expect(shrink.apply()!.rows).toEqual([row, blank, normal]);
    expect(planSampleReplicates(before, 2, 'ThermalDenaturation')).toBeNull();
  });

  it.each(['factor', 'removed-column'])('opens untouched with the requested existing column (%s)', (initialColumnId) => {
    const props = fixture();
    const template = { ...props.template, display: { columns: [
      { columnId: 'sampleId' }, { columnId: 'type' }, { columnId: 'factor', hidden: true },
    ] } };
    render(<MethodSampleDisplayWorkspace {...props} template={template} initialColumnId={initialColumnId} />);
    expect(screen.getByRole('tab', { name: 'Columns' })).toHaveAttribute('aria-selected', 'true');
    const list = within(screen.getByRole('list', { name: 'Column order' }));
    const factor = list.getByRole('button', { name: 'Factor (hidden)' });
    if (initialColumnId === 'factor') {
      expect(factor).toHaveAttribute('aria-pressed', 'true');
      expect(screen.getByRole('checkbox', { name: 'Show Factor' })).not.toBeChecked();
    } else {
      expect(factor).toHaveAttribute('aria-pressed', 'false');
      expect(columnRows()[0]).toContainElement(list.getByRole('button', { pressed: true }));
    }
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    expect(props.onDirty).not.toHaveBeenCalled();
    expect(props.onApply).not.toHaveBeenCalled();
  });

  it.each(['Scan', 'WavelengthProgram', 'ThermalDenaturation'])('hides the Factor column as display only in %s', async (methodType) => {
    const user = userEvent.setup();
    const props = fixture();
    const { template: seed } = props;
    const template = { ...seed, rows: ['-1.250000000000000001', '+0.0000', '-0.0000', null].map((factor, index) => ({
      ...seed.rows[0]!, id: String(index), sampleId: `Row ${index}`, factor,
    })) };
    const original = JSON.stringify(template);
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} methodType={methodType} />);
    const list = within(screen.getByRole('list', { name: 'Column order' }));
    await user.click(list.getByRole('button', { name: 'Factor' }));
    const shown = screen.getByRole('checkbox', { name: 'Show Factor' });
    expect(shown).toBeChecked();
    expect(shown).toBeEnabled();
    await user.click(shown);
    expect(shown).not.toBeChecked();
    expect(list.getByRole('button', { name: 'Factor (hidden)' })).toHaveAttribute('aria-pressed', 'true');
    expect(props.onApply).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith({
      columns: expect.arrayContaining([{ columnId: 'factor', hidden: true }]),
    });
    expect(JSON.stringify(template)).toBe(original);
  });

  it('toggles a non-selected optional column by keyboard while keeping its inspector and edits local', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const original = JSON.stringify(props.template);
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="factor" />);
    const list = within(screen.getByRole('list', { name: 'Column order' }));
    const factor = list.getByRole('button', { name: 'Factor' });
    const description = list.getByRole('checkbox', { name: 'Show Description' });
    expect(list.getByRole('checkbox', { name: 'Show Sample ID' })).toBeDisabled();
    expect(list.getByRole('checkbox', { name: 'Show Sample ID' })).toHaveAccessibleDescription('Required columns cannot be hidden');
    expect(list.getByRole('checkbox', { name: 'Show Type' })).toBeDisabled();
    expect(description).toBeChecked();
    factor.focus();
    await user.tab();
    await user.tab({ shift: true });
    await user.click(description);
    expect(description).not.toBeChecked();
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('combobox', { name: 'Number format' })).toBeVisible();
    expect(screen.queryByRole('columnheader', { name: 'Description' })).toBeNull();
    expect(props.onDirty).toHaveBeenLastCalledWith(true);
    expect(props.onApply).not.toHaveBeenCalled();
    expect(JSON.stringify(props.template)).toBe(original);
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith({
      columns: expect.arrayContaining([{ columnId: 'description', hidden: true }]),
    });
  });

  it('inspects a hidden column by name with pointer and keyboard without staging a change', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const template = { ...props.template, display: { columns: [
      { columnId: 'sampleId' }, { columnId: 'type' },
      { columnId: 'description', hidden: true }, { columnId: 'factor' },
    ] } };
    const saved = JSON.stringify(template);
    const view = render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} />);
    const list = within(screen.getByRole('list', { name: 'Column order' }));
    const description = list.getByRole('button', { name: 'Description (hidden)' });
    const descriptionShown = list.getByRole('checkbox', { name: 'Show Description' });
    const factor = list.getByRole('button', { name: 'Factor' });
    const factorShown = list.getByRole('checkbox', { name: 'Show Factor' });
    const order = columnRows().map((row) => row.dataset.formatColumn);
    await user.click(description);
    expect(description).toHaveAttribute('aria-pressed', 'true');
    expect(descriptionShown).not.toBeChecked();
    await user.click(factor);
    expect(factorShown).toBeChecked();
    await user.click(description);
    expect(description).toHaveAttribute('aria-pressed', 'true');
    expect(columnRows().map((row) => row.dataset.formatColumn)).toEqual(order);
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    view.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} stale />);
    expect(description).toBeDisabled();
    expect(descriptionShown).toBeDisabled();
    fireEvent.click(description);
    expect(description).toHaveAttribute('aria-pressed', 'true');
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(props.onDirty).not.toHaveBeenCalled();
    expect(props.onApply).not.toHaveBeenCalled();
    expect(JSON.stringify(template)).toBe(saved);
  });

  it('reorders stable column ids in the staged preview and only applies once on confirmation', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const custom = { id: '62282eb7-9c5b-4a95-913a-cdf92c9e49a3', name: '路径长度', kind: 'DataEntry',
      fieldType: 'Number', required: false, unit: 'mm', choices: [] };
    const display = { columns: [
      { columnId: 'sampleId' }, { columnId: 'type' }, { columnId: 'description', hidden: true },
      { columnId: 'factor', precisionMode: 'DecimalPlaces', digits: 2 },
      { columnId: custom.id, precisionMode: 'SignificantFigures', digits: 4 },
    ] };
    const template = { ...props.template, columns: [custom], display };
    const originalOrder = display.columns.map((item) => item.columnId);
    const order = () => columnRows().map((item) => item.dataset.formatColumn);
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} />);
    expect(order()).toEqual(originalOrder);
    for (const id of ['sampleId', 'type']) {
      expect(within(columnRows().find((row) => row.dataset.formatColumn === id)!).queryByTitle('Drag to reorder column')).toBeNull();
    }
    const rejected = dragColumn(custom.id);
    rejected.drop('sampleId');
    rejected.end();
    expect(props.onDirty).not.toHaveBeenCalled();
    expect(order()).toEqual(originalOrder);

    dragColumn(custom.id).drop('description');
    const reordered = [display.columns[0], display.columns[1], display.columns[4],
      display.columns[2], display.columns[3]];
    expect(order()).toEqual(reordered.map((item) => item?.columnId));
    expect(props.onDirty).toHaveBeenLastCalledWith(true);
    expect(props.onApply).not.toHaveBeenCalled();
    expect(template.display.columns.map((item) => item.columnId)).toEqual(originalOrder);
    expect(template.rows[0]?.factor).toBe('0.0250050000010000');
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith({ columns: reordered });
  });

  it('discards a column drag and cannot drop into a base that became stale', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const view = render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
    const originalOrder = columnRows().map((item) => item.dataset.formatColumn);
    const staleDrag = dragColumn('factor');
    view.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" stale />);
    staleDrag.drop('description');
    expect(columnRows().map((item) => item.dataset.formatColumn)).toEqual(originalOrder);
    expect(props.onDirty).not.toHaveBeenCalled();
    expect(screen.queryByTitle('Drag to reorder column')).toBeNull();
    view.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
    dragColumn('factor').drop('description');
    expect(props.onDirty).toHaveBeenCalledExactlyOnceWith(true);
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    await user.click(screen.getByRole('button', { name: 'Discard format changes' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(props.onApply).not.toHaveBeenCalled();
    expect(props.template.display).toBeUndefined();
  });

  it.each([{ active: false }, { stale: true }])(
    'cannot replay a drag after the editor leaves its editable scope (%j)', (interruption) => {
      const props = fixture();
      const view = render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
      const before = columnRows().map((row) => row.dataset.formatColumn);
      const first = dragColumn('factor');
      view.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" {...interruption} />);
      view.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
      first.drop('description');
      expect(columnRows().map((row) => row.dataset.formatColumn)).toEqual(before);
      expect(props.onDirty).not.toHaveBeenCalled();
      expect(props.onApply).not.toHaveBeenCalled();
      dragColumn('factor').drop('description');
      expect(props.onDirty).toHaveBeenCalledExactlyOnceWith(true);
    },
  );

  it('cannot replay a drag after Workbench Activity hides and shows the editor', () => {
    const props = fixture();
    const section = (mode: 'visible' | 'hidden') => <Activity mode={mode}>
      <MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />
    </Activity>;
    const view = render(section('visible'));
    const expected = columnRows().map((row) => row.dataset.formatColumn);
    const first = dragColumn('factor');
    view.rerender(section('hidden'));
    view.rerender(section('visible'));
    first.drop('description');
    expect(columnRows().map((row) => row.dataset.formatColumn)).toEqual(expected);
    expect(props.onDirty).not.toHaveBeenCalled();
    dragColumn('factor').drop('description');
    expect(props.onDirty).toHaveBeenCalledExactlyOnceWith(true);
  });

  it('shows frozen column order but has no drag handles or Apply', () => {
    const { onDirty, onApply, stale, ...props } = fixture();
    render(<MethodSampleDisplayWorkspace {...props} frozenRevision={2} />);
    const order = columnRows().map((item) => item.dataset.formatColumn);
    fireEvent.drop(columnRows()[2]!, { dataTransfer: { getData: () => 'factor' } });
    expect(columnRows().map((item) => item.dataset.formatColumn)).toEqual(order);
    expect(screen.queryByTitle('Drag to reorder column')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Apply format' })).toBeNull();
  });
  it('stages dissolved preparation separately without rewriting values or enabling it for the wrong unit', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const template = { ...props.template, rows: props.template.rows.map(row => ({ ...row, concentration: '77.000' })) };
    const choose = async () => {
      fireEvent.keyDown(screen.getByRole('combobox', { name: 'Preparation mode' }), { key: 'ArrowDown' });
      return screen.findByRole('option', { name: 'Dissolved solid' });
    };
    const page = render(<MethodSampleDisplayWorkspace {...props} methodType="WavelengthQuant" template={template}
      preparation={{ concentrationUnit: 'ng/µL' }} />);
    expect(await choose()).toHaveAttribute('aria-disabled', 'true');
    await user.keyboard('{Escape}');
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    page.rerender(<MethodSampleDisplayWorkspace {...props} methodType="WavelengthQuant" template={template}
      preparation={{ concentrationUnit: 'mg/mL' }} />);
    await user.click(await choose());
    expect(props.onDirty).toHaveBeenLastCalledWith(true);
    expect(props.onApply).not.toHaveBeenCalled();
    expect(template.rows[0]?.concentration).toBe('77.000');
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith(undefined, 'DissolvedSolid');
  });

  it('switches Quant panes and restores the invalid field without losing preparation', async () => {
    const user = userEvent.setup();
    const props = { ...fixture(), methodType: 'ScanningQuant' };
    render(<MethodSampleDisplayWorkspace {...props} preparation={{ concentrationUnit: 'mg/mL' }} />);
    const settings = screen.getByRole('tab', { name: 'Table settings' });
    const columns = screen.getByRole('tab', { name: 'Columns' });
    expect(settings).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByRole('list', { name: 'Column order' })).toBeNull();
    fireEvent.keyDown(screen.getByRole('combobox', { name: 'Preparation mode' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: 'Dissolved solid' }));
    await user.click(columns);
    expect(columns).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByRole('combobox', { name: 'Preparation mode' })).toBeNull();
    await user.click(within(screen.getByRole('list', { name: 'Column order' })).getByRole('button', { name: 'Concentration' }));
    fireEvent.keyDown(screen.getByRole('combobox', { name: 'Number format' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: 'Decimal places' }));
    const digits = () => screen.getByRole('textbox', { name: 'Decimal places' });
    fireEvent.change(digits(), { target: { value: '10' } });
    await user.click(settings);
    expect(screen.getByRole('combobox', { name: 'Preparation mode' })).toHaveTextContent('Dissolved solid');
    expect(screen.queryByRole('textbox', { name: 'Decimal places' })).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Locate digits' }));
    expect(columns).toHaveAttribute('aria-selected', 'true');
    expect(digits()).toHaveFocus();
    expect(digits()).toHaveValue('10');
    fireEvent.change(digits(), { target: { value: '2' } });
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith(
      { columns: expect.arrayContaining([{ columnId: 'concentration', precisionMode: 'DecimalPlaces', digits: 2 }]) },
      'DissolvedSolid',
    );
  });

  it('opens Quant Columns directly from an existing concentration column without changing the draft', () => {
    const props = { ...fixture(), methodType: 'WavelengthQuant' };
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="concentration"
      preparation={{ concentrationUnit: 'mg/mL' }} />);
    expect(screen.getByRole('tab', { name: 'Columns' })).toHaveAttribute('aria-selected', 'true');
    expect(columnButton('Concentration')).toHaveAttribute('aria-pressed', 'true');
    expect(screen.queryByRole('combobox', { name: 'Preparation mode' })).toBeNull();
    expect(props.onDirty).not.toHaveBeenCalled();
  });

  it('keeps Solid available on V1 and exposes dilution only with the new capability', async () => {
    const user = userEvent.setup();
    const props = { ...fixture(), methodType: 'WavelengthQuant' };
    const preparation = { concentrationUnit: 'mg/mL' };
    const page = render(<MethodSampleDisplayWorkspace {...props} preparation={preparation} />);
    const open = () => fireEvent.keyDown(screen.getByRole('combobox', { name: 'Preparation mode' }), { key: 'ArrowDown' });
    open();
    const solid = await screen.findByRole('option', { name: /^Dissolved solid$/u });
    expect(solid).not.toHaveAttribute('aria-disabled', 'true');
    expect(screen.queryByRole('option', { name: /^Dissolved solid with dilution$/u })).toBeNull();
    await user.click(solid);
    expect(screen.getByText('Uses weight (mg) ÷ preparation volume (mL). Manual concentrations are preserved.')).toBeVisible();
    page.rerender(<MethodSampleDisplayWorkspace {...props} preparation={{ ...preparation, supportsDilution: true }} />);
    open();
    await user.click(await screen.findByRole('option', { name: /^Dissolved solid with dilution$/u }));
    expect(screen.getByText('Uses weight (mg) ÷ preparation volume (mL) × (aliquot ÷ final volume). Manual concentrations are preserved.')).toBeVisible();
    expect(props.onApply).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith(undefined, 'DissolvedAndDilution');
  });

  it('groups operations, the only column picker, and properties in that order with visible required markers', async () => {
    const user = userEvent.setup();
    render(<MethodSampleDisplayWorkspace {...fixture()} initialColumnId="sampleId" />);
    const columns = screen.getByRole('tabpanel', { name: 'Columns' });
    const operations = within(columns).getByRole('group', { name: 'Column actions' });
    const list = columnList();
    expect(within(columns).queryByRole('combobox', { name: 'Columns' })).toBeNull();
    expect(operations.compareDocumentPosition(list) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(within(operations).getByRole('button', { name: 'Move column up' })).toBeDisabled();
    for (const id of ['sampleId', 'type']) {
      const anchor = columnRows().find((row) => row.dataset.formatColumn === id)!;
      expect(within(anchor).getByText('Required')).toBeVisible();
      expect(within(anchor).getByRole('checkbox')).toBeDisabled();
      expect(within(anchor).getByRole('button')).toHaveAccessibleDescription('Required columns cannot be hidden');
    }
    const factor = columnButton('Factor');
    factor.focus();
    await user.keyboard('{Enter}');
    const properties = within(columns).getByRole('region', { name: 'Column properties' });
    expect(list.compareDocumentPosition(properties) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    expect(within(properties).getByRole('combobox', { name: 'Number format' })).toBeVisible();
  });

  it('keeps a numeric setting local and locates its invalid field across column selection', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
    expect(screen.getByRole('heading', { name: /Format Table/ })).toHaveFocus();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByRole('tab', { name: 'Columns', selected: true })).toBeVisible();
    expect(screen.getByRole('checkbox', { name: 'Show Sample ID' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Show Type' })).toBeDisabled();
    const select = async (name: string, option: string) => {
      fireEvent.keyDown(screen.getByRole('combobox', { name }), { key: 'ArrowDown' });
      await user.click(await screen.findByRole('option', { name: option }));
    };
    await user.click(columnButton('Factor'));
    await select('Number format', 'Decimal places');
    const digits = () => screen.getByRole('textbox', { name: 'Decimal places' });
    fireEvent.change(digits(), { target: { value: '10' } });
    expect(digits()).toHaveValue('10');
    await user.click(columnButton('Description'));
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    const settings = screen.getByRole('complementary', { name: 'Sample table format settings' });
    const feedback = within(settings).getByRole('alert');
    expect(feedback).toHaveTextContent('Invalid digit setting for Factor');
    await user.click(within(feedback).getByRole('button', { name: 'Locate digits' }));
    expect(digits()).toHaveFocus();
    expect(digits()).toHaveValue('10');
    fireEvent.change(digits(), { target: { value: '2' } });
    expect(within(settings).queryByRole('alert')).toBeNull();
    expect(within(screen.getByLabelText('Sample table display preview')).getByRole('grid')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeEnabled();
    expect(props.template.rows[0]?.factor).toBe('0.0250050000010000');
    expect(props.onDirty).toHaveBeenLastCalledWith(true);
    expect(props.onApply).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledOnce();
    expect(props.onApply.mock.calls[0]?.[0].columns).toContainEqual(
      { columnId: 'factor', precisionMode: 'DecimalPlaces', digits: 2 },
    );
  });

  it('projects the pinned format example without adding a sample or writing configuration', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
    const select = async (label: string, value: string) => {
      fireEvent.keyDown(screen.getByRole('combobox', { name: label }), { key: 'ArrowDown' });
      await user.click(await screen.findByRole('option', { name: value }));
    };
    expect(screen.queryByRole('textbox', { name: 'Format example' })).toBeNull();
    await user.click(columnButton('Factor'));
    const example = screen.getByRole('textbox', { name: 'Format example' });
    expect(example).toHaveValue('123.45678');
    expect(example).toHaveAttribute('readonly');
    await select('Number format', 'Decimal places');
    expect(example).toHaveValue('123.457');
    fireEvent.change(screen.getByRole('textbox', { name: 'Decimal places' }), { target: { value: '0' } });
    expect(example).toHaveValue('123');
    await select('Number format', 'Significant figures');
    expect(example).toHaveValue('123');
    const digits = screen.getByRole('textbox', { name: 'Significant figures' });
    fireEvent.change(digits, { target: { value: '4' } });
    expect(example).toHaveValue('123.5');
    fireEvent.change(digits, { target: { value: '0' } });
    expect(example).toHaveValue('—');
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    expect(props.template.rows).toHaveLength(1);
    expect(props.template.rows[0]?.factor).toBe('0.0250050000010000');
    expect(props.onApply).not.toHaveBeenCalled();
  });

  it('allows column navigation on an immutable published revision but exposes no edit action', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const display = { columns: [{ columnId: 'factor', hidden: true, precisionMode: 'SignificantFigures', digits: 4 }] };
    const template = { ...props.template, display };
    const saved = JSON.stringify(template);
    render(<MethodSampleDisplayWorkspace methodName={props.methodName} methodType="Scan"
      active frozenRevision={2} template={template} onClose={props.onClose} />);
    expect(screen.getByText('V2 · Read-only revision')).toBeVisible();
    const factor = within(screen.getByRole('list', { name: 'Column order' })).getByRole('button', { name: 'Factor (hidden)' });
    expect(factor).toBeEnabled();
    factor.focus();
    await user.keyboard('{Enter}');
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    expect(factor).toHaveFocus();
    const setting = screen.getByRole('combobox', { name: 'Number format' });
    expect(setting).toHaveTextContent('Significant figures');
    expect(setting).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('textbox', { name: 'Significant figures' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Show Factor' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Show Factor' })).not.toBeChecked();
    expect(screen.getByRole('button', { name: 'Move column down' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: 'Format example' })).toHaveValue('123.5');
    expect(screen.queryByRole('button', { name: 'Apply format' })).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Close' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(JSON.stringify(template)).toBe(saved);
  });

  it('locks both configured identity columns and keeps other moves after them', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const custom = { id: 'd4538a36-d578-4408-bca0-74e176a94df5', name: '路径长度', kind: 'DataEntry',
      fieldType: 'Number', required: false, unit: 'mm', choices: [] };
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={{ ...props.template, columns: [custom] }} cellSlots={[1]} />);
    const up = screen.getByRole('button', { name: 'Move column up' });
    const down = screen.getByRole('button', { name: 'Move column down' });
    const select = (name: string) => user.click(columnButton(name));
    expect(up).toBeDisabled();
    expect(down).toBeDisabled();
    await select('Type');
    expect(up).toBeDisabled();
    expect(down).toBeDisabled();
    await select('Description');
    expect(up).toBeDisabled();
    expect(down).toBeEnabled();
    await select('路径长度');
    for (let i = 0; i < 2; i++) await user.click(up);
    expect(up).toBeDisabled();
    expect(down).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply.mock.calls[0]?.[0].columns.map((item: { columnId: string }) => item.columnId))
      .toEqual(['sampleId', 'type', custom.id, 'description', 'factor']);
  });

  it('does not rearrange a stored legacy layout and leaves its existing move controls available', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const custom = { id: '62282eb7-9c5b-4a95-913a-cdf92c9e49a3', name: '路径长度', kind: 'DataEntry',
      fieldType: 'Number', required: false, unit: 'mm', choices: [] };
    const display = { columns: [{ columnId: 'sampleId' }, { columnId: custom.id, precisionMode: 'DecimalPlaces', digits: 2 },
      { columnId: 'type' }, { columnId: 'description', hidden: true }, { columnId: 'factor' }] };
    const template = { ...props.template, columns: [custom], display };
    const stored = JSON.stringify(template);
    const view = render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} />);
    const apply = () => screen.getByRole('button', { name: 'Apply format' });
    const select = (name: string) => user.click(columnButton(name));
    expect(apply()).toBeDisabled();
    await select('Type');
    expect(screen.getByRole('button', { name: 'Move column up' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(props.onApply).not.toHaveBeenCalled();
    expect(JSON.stringify(template)).toBe(stored);
    view.unmount();
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} />);
    await select('路径长度');
    fireEvent.change(screen.getByRole('textbox', { name: 'Decimal places' }), { target: { value: '4' } });
    await user.click(apply());
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith({ columns: display.columns.map(item =>
      item.columnId === custom.id ? { ...item, digits: 4 } : item) });
    expect(JSON.stringify(template)).toBe(stored);
  });

  it('retains staged ordering through inactive state and never applies a stale base', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const page = render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
    const apply = () => screen.getByRole('button', { name: 'Apply format' });
    await user.click(columnButton('Description'));
    await user.click(screen.getByRole('button', { name: 'Move column down' }));
    expect(apply()).toBeEnabled();
    page.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" active={false} />);
    page.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" stale />);
    expect(screen.getByRole('alert')).toHaveTextContent('The current sample template changed');
    expect(apply()).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('dialog', { name: 'Discard unapplied table formatting?' })).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Discard format changes' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(props.onApply).not.toHaveBeenCalled();
  });

  it('restores focus to the last focused control when reactivated across active prop and Activity switches', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const view = render(
      <Activity mode="visible">
        <MethodSampleDisplayWorkspace {...props} />
      </Activity>,
    );
    const repeats = screen.getByRole('textbox', { name: 'Replicates per sample' });
    repeats.focus();
    expect(repeats).toHaveFocus();

    view.rerender(
      <Activity mode="hidden">
        <MethodSampleDisplayWorkspace {...props} />
      </Activity>,
    );
    view.rerender(
      <Activity mode="visible">
        <MethodSampleDisplayWorkspace {...props} />
      </Activity>,
    );
    expect(repeats).toHaveFocus();

    await user.click(screen.getByRole('tab', { name: 'Columns' }));
    await user.click(columnButton('Factor'));
    fireEvent.keyDown(screen.getByRole('combobox', { name: 'Number format' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: 'Decimal places' }));
    const digits = screen.getByRole('textbox', { name: 'Decimal places' });
    digits.focus();
    expect(digits).toHaveFocus();

    view.rerender(
      <Activity mode="visible">
        <MethodSampleDisplayWorkspace {...props} active={false} />
      </Activity>,
    );
    view.rerender(
      <Activity mode="visible">
        <MethodSampleDisplayWorkspace {...props} active />
      </Activity>,
    );
    expect(digits).toHaveFocus();
  });

  it('closes or prompts discard on local Escape while ignoring Escape from child menus and dialogs', async () => {
    const user = userEvent.setup();
    const cleanProps = fixture();
    const cleanView = render(<MethodSampleDisplayWorkspace {...cleanProps} />);
    const cleanRepeats = screen.getByRole('textbox', { name: 'Replicates per sample' });
    cleanRepeats.focus();
    await user.keyboard('{Escape}');
    expect(cleanProps.onClose).toHaveBeenCalledOnce();
    cleanView.unmount();

    const dirtyProps = fixture();
    render(<MethodSampleDisplayWorkspace {...dirtyProps} initialColumnId="factor" />);
    const formatSelect = screen.getByRole('combobox', { name: 'Number format' });
    fireEvent.keyDown(formatSelect, { key: 'ArrowDown' });
    await screen.findByRole('option', { name: 'Decimal places' });
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('option', { name: 'Decimal places' })).toBeNull();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(dirtyProps.onClose).not.toHaveBeenCalled();

    fireEvent.keyDown(formatSelect, { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: 'Decimal places' }));
    const digits = screen.getByRole('textbox', { name: 'Decimal places' });
    digits.focus();
    await user.keyboard('{Escape}');
    expect(screen.getByRole('dialog', { name: 'Discard unapplied table formatting?' })).toBeVisible();
    expect(dirtyProps.onClose).not.toHaveBeenCalled();

    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(dirtyProps.onClose).not.toHaveBeenCalled();
  });

  it('opens Identification collapsed, updates Next ID, and disables prefix in manual mode', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} />);
    const toggle = screen.getByRole('button', { name: 'Identification' });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await user.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    const prefix = screen.getByRole('textbox', { name: 'Sample ID prefix' });
    expect(prefix).toBeEnabled();
    expect(screen.getByText('Next ID: Sample_2')).toBeVisible();
    fireEvent.change(prefix, { target: { value: 'Std_' } });
    expect(screen.getByText('Next ID: Std_1')).toBeVisible();
    fireEvent.keyDown(screen.getByRole('combobox', { name: 'Sample ID' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: 'Enter manually' }));
    expect(prefix).toBeDisabled();
    expect(screen.queryByText(/Next ID:/)).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledWith(
      undefined,
      undefined,
      undefined,
      expect.objectContaining({
        formatSettings: expect.objectContaining({ autoId: false, sampleIdPrefix: 'Std_' }),
      }),
    );
  });

  it('switches Replicates/Measurements mode and arranges BySample vs ByReplicate while keeping 001.20 attached', async () => {
    const user = userEvent.setup();
    const customId = '11111111-1111-4111-8111-111111111111';
    const rowAId = '22222222-2222-4222-8222-222222222222';
    const rowBId = '33333333-3333-4333-8333-333333333333';
    const template = {
      columns: [{ id: customId, name: 'Code', kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [] }],
      replicatesPerSample: 2,
      rows: [
        { id: rowAId, groupId: null, sampleId: 'A', type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: { [customId]: '001.20' } },
        { id: crypto.randomUUID(), groupId: rowAId, sampleId: 'A', type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: { [customId]: '001.20' } },
        { id: rowBId, groupId: null, sampleId: 'B', type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: { [customId]: '' } },
        { id: crypto.randomUUID(), groupId: rowBId, sampleId: 'B', type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: { [customId]: '' } },
      ],
    };
    const props = { ...fixture(), template };
    render(<MethodSampleDisplayWorkspace {...props} />);
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    expect(props.onDirty).not.toHaveBeenCalled();

    fireEvent.keyDown(screen.getByRole('combobox', { name: 'Mode' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: 'Measurements' }));
    expect(screen.getByRole('textbox', { name: 'Measurements per sample' })).toHaveValue('2');

    fireEvent.keyDown(screen.getByRole('combobox', { name: 'Sequence' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: 'By measurement' }));

    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledOnce();
    const patch = props.onApply.mock.calls[0]?.[3];
    expect(patch.rows.map((r: { sampleId: string }) => r.sampleId)).toEqual(['A', 'B', 'A', 'B']);
    expect(patch.rows[0].id).toBe(rowAId);
    expect(patch.rows[0].values[customId]).toBe('001.20');
    expect(patch.rows[1].id).toBe(rowBId);
    expect(patch.rows[1].values[customId]).toBe('');
    expect(patch.formatSettings).toMatchObject({ designMode: 'Measurements', sequenceOrder: 'ByReplicate' });
  });

  it('inserts controls without accumulating duplicates and validates interval 1-999', async () => {
    const user = userEvent.setup();
    const baseA = addSampleRow(EMPTY_SAMPLE_TEMPLATE).row;
    const baseB = { ...addSampleRow({ rows: [baseA], columns: [] }).row, sampleId: 'Sample_2' };
    const props = { ...fixture(), template: { rows: [baseA, baseB], columns: [] } };
    render(<MethodSampleDisplayWorkspace {...props} />);

    await user.click(screen.getByRole('checkbox', { name: 'At start of run' }));
    expect(screen.getByRole('status')).toHaveTextContent('3 rows');
    await user.click(screen.getByRole('checkbox', { name: 'At end of run' }));
    expect(screen.getByRole('status')).toHaveTextContent('4 rows');
    await user.click(screen.getByRole('checkbox', { name: 'Every' }));
    const interval = screen.getByRole('textbox', { name: 'Control interval' });
    fireEvent.change(interval, { target: { value: '1' } });
    expect(screen.getByRole('status')).toHaveTextContent('5 rows');
    fireEvent.change(interval, { target: { value: '2' } });
    expect(screen.getByRole('status')).toHaveTextContent('4 rows');
    fireEvent.change(interval, { target: { value: '999' } });
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeEnabled();
    fireEvent.change(interval, { target: { value: '0' } });
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    fireEvent.change(interval, { target: { value: '1000' } });
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    fireEvent.change(interval, { target: { value: '1' } });
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    const patch = props.onApply.mock.calls[0]?.[3];
    expect(patch.rows.map((r: { type: string }) => r.type)).toEqual(['Control', 'Sample', 'Control', 'Sample', 'Control']);
    expect(patch.formatSettings).toMatchObject({ controlAtStart: true, controlEveryRows: 1, controlAtEnd: true });
  });

  it('offers all five Scan preparation modes, validates default volumes, and persists requireComplete', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} />);
    fireEvent.keyDown(screen.getByRole('combobox', { name: 'Preparation mode' }), { key: 'ArrowDown' });
    for (const label of ['Factor', 'None', 'Dilution', 'Dissolved solid', 'Dissolved solid with dilution']) {
      expect(await screen.findByRole('option', { name: label })).toBeVisible();
    }
    await user.click(screen.getByRole('option', { name: 'Dissolved solid with dilution' }));
    await user.click(screen.getByRole('checkbox', { name: 'Preparation volume' }));
    const prepVol = screen.getByRole('textbox', { name: 'Preparation volume' });
    fireEvent.change(prepVol, { target: { value: '0' } });
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    fireEvent.change(prepVol, { target: { value: '1000000' } });
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    fireEvent.change(prepVol, { target: { value: '10.5' } });
    const grid = getGridApi('.ag-root')!;
    await waitFor(() => expect(grid.getCellValue({
      rowNode: grid.getDisplayedRowAtIndex(0)!, colKey: 'preparationVolumeMl',
    })).toBe('10.5'));
    await user.click(screen.getByRole('checkbox', { name: 'Require complete' }));
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    expect(props.onApply).toHaveBeenCalledWith(
      undefined,
      undefined,
      undefined,
      expect.objectContaining({
        preparationMode: 'DissolvedAndDilution',
        formatSettings: expect.objectContaining({
          requireComplete: true,
          defaultVolumes: { preparationVolumeMl: 10.5 },
        }),
      }),
    );
  });

  it('supports adding, editing, favoriting, preventing duplicate Sample Tag, and confirming data-loss delete', async () => {
    localStorage.clear();
    const user = userEvent.setup();
    const existingColId = '44444444-4444-4444-8444-444444444444';
    const props = {
      ...fixture(),
      template: {
        columns: [{ id: existingColId, name: 'Batch', kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [] }],
        rows: [{ ...fixture().template.rows[0]!, values: { [existingColId]: '001.20' } }],
      },
    };
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);

    await user.click(screen.getByRole('button', { name: 'Add column' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Sample tag' }));
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeDisabled();
    const choices = screen.getByRole('textbox', { name: 'Choices (one per line)' });
    fireEvent.change(choices, { target: { value: ' QA \n\nQA\nProd ' } });
    expect(screen.getByRole('button', { name: 'Apply format' })).toBeEnabled();

    await user.click(screen.getByRole('button', { name: 'Add column' }));
    expect(await screen.findByRole('menuitem', { name: 'Sample tag' })).toHaveAttribute('aria-disabled', 'true');
    await user.click(screen.getByRole('menuitem', { name: 'Data entry' }));
    const nameInput = screen.getByRole('textbox', { name: 'Name' });
    fireEvent.change(nameInput, { target: { value: 'DilutionNote' } });
    fireEvent.change(screen.getByRole('textbox', { name: 'Units' }), { target: { value: 'mm' } });
    await user.click(screen.getByRole('checkbox', { name: 'Numbers only' }));
    await user.click(screen.getByRole('checkbox', { name: 'Data protection' }));
    await user.click(screen.getByRole('button', { name: 'Add to favorites' }));
    expect(JSON.parse(localStorage.getItem('sample-column-favorites') ?? '[]')).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Remove favorite' })).toBeVisible();

    await user.click(columnButton('Batch'));
    await user.click(screen.getByRole('button', { name: 'Delete column' }));
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    const confirm = screen.getByRole('dialog', { name: 'Confirm data changes?' });
    expect(within(confirm).getByText(/Deletes 1 column\(s\) containing non-empty values: Batch/)).toBeVisible();
    await user.click(within(confirm).getByRole('button', { name: 'Back' }));
    expect(props.onApply).not.toHaveBeenCalled();
    expect(props.template.rows[0]!.values[existingColId]).toBe('001.20');

    await user.click(await screen.findByRole('button', { name: 'Apply format' }));
    await user.click(within(screen.getByRole('dialog', { name: 'Confirm data changes?' })).getByRole('button', { name: 'Confirm and apply' }));
    expect(props.onApply).toHaveBeenCalledOnce();
    const patch = props.onApply.mock.calls[0]?.[3];
    expect(patch.columns.some((c: { name: string }) => c.name === 'Batch')).toBe(false);
    expect(patch.columns.find((c: { kind: string }) => c.kind === 'SampleTag')?.choices).toEqual(['QA', 'Prod']);
    expect(patch.columns.find((c: { name: string }) => c.name === 'DilutionNote')).toMatchObject({
      fieldType: 'Number', unit: 'mm', dataProtection: true,
    });
    localStorage.clear();
  });

  it('confirms before overwriting existing dissolved-solid row volumes with a new default volume', async () => {
    const user = userEvent.setup();
    const row = {
      ...fixture().template.rows[0]!,
      dissolvedSolid: { weightMg: '5', preparationVolumeMl: '25' },
    };
    const template = {
      columns: [],
      rows: [row],
      preparationMode: 'DissolvedSolid',
      formatSettings: { defaultVolumes: { preparationVolumeMl: 10 } },
    };
    const props = {
      ...fixture(),
      methodType: 'ScanningQuant',
      template,
      preparation: { concentrationUnit: 'mg/mL' },
    };
    render(<MethodSampleDisplayWorkspace {...props} />);
    const vol = screen.getByRole('textbox', { name: 'Preparation volume' });
    fireEvent.change(vol, { target: { value: '50' } });
    await user.click(screen.getByRole('button', { name: 'Apply format' }));
    const confirm = screen.getByRole('dialog', { name: 'Confirm data changes?' });
    expect(within(confirm).getByText(/Overwrites existing volume values on 1 row\(s\)/)).toBeVisible();
    await user.click(within(confirm).getByRole('button', { name: 'Back' }));
    expect(props.onApply).not.toHaveBeenCalled();
    expect(template.rows[0]!.dissolvedSolid!.preparationVolumeMl).toBe('25');

    await user.click(await screen.findByRole('button', { name: 'Apply format' }));
    await user.click(within(screen.getByRole('dialog', { name: 'Confirm data changes?' })).getByRole('button', { name: 'Confirm and apply' }));
    expect(props.onApply).toHaveBeenCalledOnce();
    expect(props.onApply.mock.calls[0]?.[3].rows[0].dissolvedSolid.preparationVolumeMl).toBe('50');
  });
});
