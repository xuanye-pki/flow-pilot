import { Activity } from 'react';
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
  return screen.getByRole('list', { name: '列顺序' });
}

function columnRows() {
  return within(columnList()).getAllByRole('listitem');
}

function columnButton(name: string) {
  return within(columnList()).getByRole('button', { name });
}

function dragColumn(from: string) {
  const row = (id: string) => columnRows().find((item) => item.dataset.formatColumn === id)!;
  const handle = within(row(from)).getByTitle('拖动列以调整顺序');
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
  it('separates settings from columns and shows the live preview count in either pane', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} />);
    expect(screen.getByRole('tabpanel', { name: '表格设置' })).toBeVisible();
    expect(screen.getByRole('status')).toHaveTextContent('1 行');
    const repeats = screen.getByRole('textbox', { name: '每个样品的重复次数' });
    fireEvent.change(repeats, { target: { value: '2' } });
    expect(screen.getByRole('status')).toHaveTextContent('2 行');
    await user.click(screen.getByRole('tab', { name: '列' }));
    expect(screen.queryByRole('textbox', { name: '每个样品的重复次数' })).not.toBeInTheDocument();
    expect(screen.getByRole('tabpanel', { name: '列' })).toBeVisible();
    expect(screen.getByRole('status')).toHaveTextContent('2 行');
    await user.click(screen.getByRole('tab', { name: '表格设置' }));
    fireEvent.change(repeats, { target: { value: '0' } });
    expect(screen.getByRole('status')).toHaveTextContent('1 行');
    await user.click(screen.getByRole('tab', { name: '列' }));
    await user.click(screen.getByRole('button', { name: '定位重复次数' }));
    expect(repeats).toHaveFocus();
    expect(repeats).toHaveValue('0');
    expect(screen.getByRole('button', { name: '应用格式' })).toBeDisabled();
    expect(props.onApply).not.toHaveBeenCalled();
  });

  it('proposes a resize and asks before removing distinct recorded values', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const template = planSampleReplicates(props.template, 2, 'Scan')!.apply()!;
    template.rows[1] = { ...template.rows[1]!, factor: '1.234567890123456789' };
    render(<MethodSampleDisplayWorkspace {...props} template={template} />);
    const input = screen.getByRole('textbox', { name: '每个样品的重复次数' });
    expect(input).toHaveValue('2');
    await user.clear(input);
    expect(screen.getByRole('button', { name: '应用格式' })).toBeDisabled();
    fireEvent.change(input, { target: { value: '1' } });
    expect(input).toHaveValue('1');
    expect(screen.getByRole('button', { name: '应用格式' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: '应用格式' }));
    expect(props.onApply).not.toHaveBeenCalled();
    const confirm = screen.getByRole('dialog', { name: '减少样品重复行？' });
    expect(within(confirm).getByText(/移除 1 行/)).toBeVisible();
    await user.click(within(confirm).getByRole('button', { name: '返回' }));
    expect(props.onApply).not.toHaveBeenCalled();
    await user.click(await screen.findByRole('button', { name: '应用格式' }));
    await user.click(screen.getByRole('button', { name: '确认并应用' }));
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
    if (initialColumnId === 'factor') expect(screen.getByRole('tab', { name: '列' })).toHaveAttribute('aria-selected', 'true');
    else {
      expect(screen.getByRole('tab', { name: '表格设置' })).toHaveAttribute('aria-selected', 'true');
      fireEvent.click(screen.getByRole('tab', { name: '列' }));
    }
    const list = within(screen.getByRole('list', { name: '列顺序' }));
    const factor = list.getByRole('button', { name: '因子（已隐藏）' });
    if (initialColumnId === 'factor') {
      expect(factor).toHaveAttribute('aria-pressed', 'true');
      expect(screen.getByRole('checkbox', { name: '显示因子' })).not.toBeChecked();
    } else {
      expect(factor).toHaveAttribute('aria-pressed', 'false');
      expect(columnRows()[0]).toContainElement(list.getByRole('button', { pressed: true }));
    }
    expect(screen.getByRole('button', { name: '应用格式' })).toBeDisabled();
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
    const list = within(screen.getByRole('list', { name: '列顺序' }));
    await user.click(list.getByRole('button', { name: '因子' }));
    const shown = screen.getByRole('checkbox', { name: '显示因子' });
    expect(shown).toBeChecked();
    expect(shown).toBeEnabled();
    await user.click(shown);
    expect(shown).not.toBeChecked();
    expect(list.getByRole('button', { name: '因子（已隐藏）' })).toHaveAttribute('aria-pressed', 'true');
    expect(props.onApply).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: '应用格式' }));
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
    const list = within(screen.getByRole('list', { name: '列顺序' }));
    const factor = list.getByRole('button', { name: '因子' });
    const comments = list.getByRole('checkbox', { name: '显示备注' });
    expect(list.getByRole('checkbox', { name: '显示样品名称' })).toBeDisabled();
    expect(list.getByRole('checkbox', { name: '显示样品名称' })).toHaveAccessibleDescription('必需列不能隐藏');
    expect(list.getByRole('checkbox', { name: '显示类型' })).toBeDisabled();
    expect(comments).toBeChecked();
    factor.focus();
    await user.tab();
    expect(comments).toHaveFocus();
    await user.keyboard(' ');
    expect(comments).not.toBeChecked();
    expect(comments).toHaveFocus();
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('combobox', { name: '数字格式' })).toBeVisible();
    expect(screen.queryByRole('columnheader', { name: '备注' })).toBeNull();
    expect(props.onDirty).toHaveBeenLastCalledWith(true);
    expect(props.onApply).not.toHaveBeenCalled();
    expect(JSON.stringify(props.template)).toBe(original);
    await user.click(screen.getByRole('button', { name: '应用格式' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith({
      columns: expect.arrayContaining([{ columnId: 'comments', hidden: true }]),
    });
  });

  it('inspects a hidden column by name with pointer and keyboard without staging a change', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const template = { ...props.template, display: { columns: [
      { columnId: 'sampleId' }, { columnId: 'type' }, { columnId: 'description' },
      { columnId: 'factor' }, { columnId: 'comments', hidden: true },
    ] } };
    const saved = JSON.stringify(template);
    const view = render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} />);
    const list = within(screen.getByRole('list', { name: '列顺序' }));
    const factor = list.getByRole('button', { name: '因子' });
    const comments = list.getByRole('button', { name: '备注（已隐藏）' });
    const commentsShown = list.getByRole('checkbox', { name: '显示备注' });
    const factorShown = list.getByRole('checkbox', { name: '显示因子' });
    const order = columnRows().map((row) => row.dataset.formatColumn);
    await user.click(comments);
    expect(comments).toHaveAttribute('aria-pressed', 'true');
    expect(commentsShown).not.toBeChecked();
    await user.click(factor);
    expect(factorShown).toBeChecked();
    factor.focus();
    await user.tab();
    expect(commentsShown).toHaveFocus();
    await user.tab();
    expect(comments).toHaveFocus();
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    await user.keyboard('{Enter}');
    expect(comments).toHaveAttribute('aria-pressed', 'true');
    expect(comments).toHaveFocus();
    await user.tab({ shift: true });
    expect(commentsShown).toHaveFocus();
    await user.tab({ shift: true });
    expect(factor).toHaveFocus();
    await user.keyboard(' ');
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    expect(factor).toHaveFocus();
    expect(columnRows().map((row) => row.dataset.formatColumn)).toEqual(order);
    expect(screen.getByRole('button', { name: '应用格式' })).toBeDisabled();
    view.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} stale />);
    expect(comments).toBeDisabled();
    expect(commentsShown).toBeDisabled();
    fireEvent.click(comments);
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    await user.click(screen.getByRole('button', { name: '取消' }));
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
      { columnId: 'factor', precisionMode: 'DecimalPlaces', digits: 2 }, { columnId: 'comments' },
      { columnId: custom.id, precisionMode: 'SignificantFigures', digits: 4 },
    ] };
    const template = { ...props.template, columns: [custom], display };
    const originalOrder = display.columns.map((item) => item.columnId);
    const order = () => columnRows().map((item) => item.dataset.formatColumn);
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} />);
    expect(order()).toEqual(originalOrder);
    for (const id of ['sampleId', 'type']) {
      expect(within(columnRows().find((row) => row.dataset.formatColumn === id)!).queryByTitle('拖动列以调整顺序')).toBeNull();
    }
    const rejected = dragColumn(custom.id);
    rejected.drop('sampleId');
    rejected.end();
    expect(props.onDirty).not.toHaveBeenCalled();
    expect(order()).toEqual(originalOrder);

    dragColumn(custom.id).drop('description');
    const reordered = [display.columns[0], display.columns[1], display.columns[5],
      display.columns[2], display.columns[3], display.columns[4]];
    expect(order()).toEqual(reordered.map((item) => item?.columnId));
    expect(props.onDirty).toHaveBeenLastCalledWith(true);
    expect(props.onApply).not.toHaveBeenCalled();
    expect(template.display.columns.map((item) => item.columnId)).toEqual(originalOrder);
    expect(template.rows[0]?.factor).toBe('0.0250050000010000');
    await user.click(screen.getByRole('button', { name: '应用格式' }));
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
    expect(screen.queryByTitle('拖动列以调整顺序')).toBeNull();
    view.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
    dragColumn('factor').drop('description');
    expect(props.onDirty).toHaveBeenCalledExactlyOnceWith(true);
    await user.click(screen.getByRole('button', { name: '取消' }));
    await user.click(screen.getByRole('button', { name: '放弃格式更改' }));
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
    expect(screen.queryByTitle('拖动列以调整顺序')).toBeNull();
    expect(screen.queryByRole('button', { name: '应用格式' })).toBeNull();
  });
  it('stages dissolved preparation separately without rewriting values or enabling it for the wrong unit', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const template = { ...props.template, rows: props.template.rows.map(row => ({ ...row, concentration: '77.000' })) };
    const choose = async () => {
      fireEvent.keyDown(screen.getByRole('combobox', { name: '制备方式' }), { key: 'ArrowDown' });
      return screen.findByRole('option', { name: '溶解固体' });
    };
    const page = render(<MethodSampleDisplayWorkspace {...props} methodType="WavelengthQuant" template={template}
      preparation={{ concentrationUnit: 'ng/µL' }} />);
    expect(await choose()).toHaveAttribute('aria-disabled', 'true');
    await user.keyboard('{Escape}');
    expect(screen.getByRole('button', { name: '应用格式' })).toBeDisabled();
    page.rerender(<MethodSampleDisplayWorkspace {...props} methodType="WavelengthQuant" template={template}
      preparation={{ concentrationUnit: 'mg/mL' }} />);
    await user.click(await choose());
    expect(props.onDirty).toHaveBeenLastCalledWith(true);
    expect(props.onApply).not.toHaveBeenCalled();
    expect(template.rows[0]?.concentration).toBe('77.000');
    await user.click(screen.getByRole('button', { name: '应用格式' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith(undefined, 'DissolvedSolid');
  });

  it('switches Quant panes and restores the invalid field without losing preparation', async () => {
    const user = userEvent.setup();
    const props = { ...fixture(), methodType: 'ScanningQuant' };
    render(<MethodSampleDisplayWorkspace {...props} preparation={{ concentrationUnit: 'mg/mL' }} />);
    const settings = screen.getByRole('tab', { name: '表格设置' });
    const columns = screen.getByRole('tab', { name: '列' });
    expect(settings).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByRole('list', { name: '列顺序' })).toBeNull();
    fireEvent.keyDown(screen.getByRole('combobox', { name: '制备方式' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: '溶解固体' }));
    await user.click(columns);
    expect(columns).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByRole('combobox', { name: '制备方式' })).toBeNull();
    await user.click(within(screen.getByRole('list', { name: '列顺序' })).getByRole('button', { name: '浓度' }));
    fireEvent.keyDown(screen.getByRole('combobox', { name: '数字格式' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: '小数位数' }));
    const digits = () => screen.getByRole('textbox', { name: '小数位数' });
    fireEvent.change(digits(), { target: { value: '10' } });
    await user.click(settings);
    expect(screen.getByRole('combobox', { name: '制备方式' })).toHaveTextContent('溶解固体');
    expect(screen.queryByRole('textbox', { name: '小数位数' })).toBeNull();
    await user.click(screen.getByRole('button', { name: '定位位数' }));
    expect(columns).toHaveAttribute('aria-selected', 'true');
    expect(digits()).toHaveFocus();
    expect(digits()).toHaveValue('10');
    fireEvent.change(digits(), { target: { value: '2' } });
    await user.click(screen.getByRole('button', { name: '应用格式' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith(
      { columns: expect.arrayContaining([{ columnId: 'concentration', precisionMode: 'DecimalPlaces', digits: 2 }]) },
      'DissolvedSolid',
    );
  });

  it('opens Quant Columns directly from an existing concentration column without changing the draft', () => {
    const props = { ...fixture(), methodType: 'WavelengthQuant' };
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="concentration"
      preparation={{ concentrationUnit: 'mg/mL' }} />);
    expect(screen.getByRole('tab', { name: '列' })).toHaveAttribute('aria-selected', 'true');
    expect(columnButton('浓度')).toHaveAttribute('aria-pressed', 'true');
    expect(screen.queryByRole('combobox', { name: '制备方式' })).toBeNull();
    expect(props.onDirty).not.toHaveBeenCalled();
  });

  it('keeps Solid available on V1 and exposes dilution only with the new capability', async () => {
    const user = userEvent.setup();
    const props = { ...fixture(), methodType: 'WavelengthQuant' };
    const preparation = { concentrationUnit: 'mg/mL' };
    const page = render(<MethodSampleDisplayWorkspace {...props} preparation={preparation} />);
    const open = () => fireEvent.keyDown(screen.getByRole('combobox', { name: '制备方式' }), { key: 'ArrowDown' });
    open();
    const solid = await screen.findByRole('option', { name: /^溶解固体$/u });
    expect(solid).not.toHaveAttribute('aria-disabled', 'true');
    expect(screen.queryByRole('option', { name: /^溶解固体加稀释$/u })).toBeNull();
    await user.click(solid);
    expect(screen.getByText('使用重量 (mg) ÷ 制备体积 (mL)；手工浓度不会被改写。')).toBeVisible();
    page.rerender(<MethodSampleDisplayWorkspace {...props} preparation={{ ...preparation, supportsDilution: true }} />);
    open();
    await user.click(await screen.findByRole('option', { name: /^溶解固体加稀释$/u }));
    expect(screen.getByText('使用重量 (mg) ÷ 制备体积 (mL) ×（取液体积 ÷ 终体积）；手工浓度不会被改写。')).toBeVisible();
    expect(props.onApply).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: '应用格式' }));
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith(undefined, 'DissolvedAndDilution');
  });

  it('groups operations, the only column picker, and properties in that order with visible required markers', async () => {
    const user = userEvent.setup();
    render(<MethodSampleDisplayWorkspace {...fixture()} initialColumnId="sampleId" />);
    const columns = screen.getByRole('tabpanel', { name: '列' });
    const operations = within(columns).getByRole('group', { name: '列操作' });
    const list = columnList();
    expect(within(columns).queryByRole('combobox', { name: '列' })).toBeNull();
    expect(operations.compareDocumentPosition(list) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(within(operations).getByRole('button', { name: '上移列' })).toBeDisabled();
    for (const id of ['sampleId', 'type']) {
      const anchor = columnRows().find((row) => row.dataset.formatColumn === id)!;
      expect(within(anchor).getByText('必需')).toBeVisible();
      expect(within(anchor).getByRole('checkbox')).toBeDisabled();
      expect(within(anchor).getByRole('button')).toHaveAccessibleDescription('必需列不能隐藏');
    }
    const factor = columnButton('因子');
    factor.focus();
    await user.keyboard('{Enter}');
    const properties = within(columns).getByRole('region', { name: '列属性' });
    expect(list.compareDocumentPosition(properties) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    expect(within(properties).getByRole('combobox', { name: '数字格式' })).toBeVisible();
  });

  it('keeps a numeric setting local and locates its invalid field across column selection', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
    expect(screen.getByRole('heading', { name: /Format Table/ })).toHaveFocus();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByRole('tab', { name: '列', selected: true })).toBeVisible();
    expect(screen.getByRole('checkbox', { name: '显示样品名称' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: '显示类型' })).toBeDisabled();
    const select = async (name: string, option: string) => {
      fireEvent.keyDown(screen.getByRole('combobox', { name }), { key: 'ArrowDown' });
      await user.click(await screen.findByRole('option', { name: option }));
    };
    await user.click(columnButton('因子'));
    await select('数字格式', '小数位数');
    const digits = () => screen.getByRole('textbox', { name: '小数位数' });
    fireEvent.change(digits(), { target: { value: '10' } });
    expect(digits()).toHaveValue('10');
    await user.click(columnButton('备注'));
    expect(screen.getByRole('button', { name: '应用格式' })).toBeDisabled();
    const settings = screen.getByRole('complementary', { name: '样品表格式设置' });
    const feedback = within(settings).getByRole('alert');
    expect(feedback).toHaveTextContent('因子的位数设置无效');
    await user.click(within(feedback).getByRole('button', { name: '定位位数' }));
    expect(digits()).toHaveFocus();
    expect(digits()).toHaveValue('10');
    fireEvent.change(digits(), { target: { value: '2' } });
    expect(within(settings).queryByRole('alert')).toBeNull();
    expect(within(screen.getByLabelText('样品表显示预览')).getByRole('grid')).toBeVisible();
    expect(screen.getByRole('button', { name: '应用格式' })).toBeEnabled();
    expect(props.template.rows[0]?.factor).toBe('0.0250050000010000');
    expect(props.onDirty).toHaveBeenLastCalledWith(true);
    expect(props.onApply).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: '应用格式' }));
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
    expect(screen.queryByRole('textbox', { name: '格式示例' })).toBeNull();
    await user.click(columnButton('因子'));
    const example = screen.getByRole('textbox', { name: '格式示例' });
    expect(example).toHaveValue('123.45678');
    expect(example).toHaveAttribute('readonly');
    await select('数字格式', '小数位数');
    expect(example).toHaveValue('123.457');
    fireEvent.change(screen.getByRole('textbox', { name: '小数位数' }), { target: { value: '0' } });
    expect(example).toHaveValue('123');
    await select('数字格式', '有效数字');
    expect(example).toHaveValue('123');
    const digits = screen.getByRole('textbox', { name: '有效数字' });
    fireEvent.change(digits, { target: { value: '4' } });
    expect(example).toHaveValue('123.5');
    fireEvent.change(digits, { target: { value: '0' } });
    expect(example).toHaveValue('—');
    expect(screen.getByRole('button', { name: '应用格式' })).toBeDisabled();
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
    expect(screen.getByText('V2 · 只读修订')).toBeVisible();
    const factor = within(screen.getByRole('list', { name: '列顺序' })).getByRole('button', { name: '因子（已隐藏）' });
    expect(factor).toBeEnabled();
    factor.focus();
    await user.keyboard('{Enter}');
    expect(factor).toHaveAttribute('aria-pressed', 'true');
    expect(factor).toHaveFocus();
    const setting = screen.getByRole('combobox', { name: '数字格式' });
    expect(setting).toHaveTextContent('有效数字');
    expect(setting).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('textbox', { name: '有效数字' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: '显示因子' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: '显示因子' })).not.toBeChecked();
    expect(screen.getByRole('button', { name: '下移列' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: '格式示例' })).toHaveValue('123.5');
    expect(screen.queryByRole('button', { name: '应用格式' })).toBeNull();
    await user.click(screen.getByRole('button', { name: '关闭' }));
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
    const up = screen.getByRole('button', { name: '上移列' });
    const down = screen.getByRole('button', { name: '下移列' });
    const select = (name: string) => user.click(columnButton(name));
    expect(up).toBeDisabled();
    expect(down).toBeDisabled();
    await select('类型');
    expect(up).toBeDisabled();
    expect(down).toBeDisabled();
    await select('说明');
    expect(up).toBeDisabled();
    expect(down).toBeEnabled();
    await select('路径长度');
    for (let i = 0; i < 3; i++) await user.click(up);
    expect(up).toBeDisabled();
    expect(down).toBeEnabled();
    await user.click(screen.getByRole('button', { name: '应用格式' }));
    expect(props.onApply.mock.calls[0]?.[0].columns.map((item: { columnId: string }) => item.columnId))
      .toEqual(['sampleId', 'type', custom.id, 'description', 'factor', 'comments']);
  });

  it('does not rearrange a stored legacy layout and leaves its existing move controls available', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const custom = { id: '62282eb7-9c5b-4a95-913a-cdf92c9e49a3', name: '路径长度', kind: 'DataEntry',
      fieldType: 'Number', required: false, unit: 'mm', choices: [] };
    const display = { columns: [{ columnId: 'sampleId' }, { columnId: custom.id, precisionMode: 'DecimalPlaces', digits: 2 },
      { columnId: 'type' }, { columnId: 'description', hidden: true }, { columnId: 'factor' }, { columnId: 'comments' }] };
    const template = { ...props.template, columns: [custom], display };
    const stored = JSON.stringify(template);
    const view = render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} />);
    const apply = () => screen.getByRole('button', { name: '应用格式' });
    const select = (name: string) => user.click(columnButton(name));
    expect(apply()).toBeDisabled();
    await select('类型');
    expect(screen.getByRole('button', { name: '上移列' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: '取消' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(props.onApply).not.toHaveBeenCalled();
    expect(JSON.stringify(template)).toBe(stored);
    view.unmount();
    render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" template={template} />);
    await select('路径长度');
    fireEvent.change(screen.getByRole('textbox', { name: '小数位数' }), { target: { value: '4' } });
    await user.click(apply());
    expect(props.onApply).toHaveBeenCalledExactlyOnceWith({ columns: display.columns.map(item =>
      item.columnId === custom.id ? { ...item, digits: 4 } : item) });
    expect(JSON.stringify(template)).toBe(stored);
  });

  it('retains staged ordering through inactive state and never applies a stale base', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const page = render(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" />);
    const apply = () => screen.getByRole('button', { name: '应用格式' });
    await user.click(columnButton('说明'));
    await user.click(screen.getByRole('button', { name: '下移列' }));
    expect(apply()).toBeEnabled();
    page.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" active={false} />);
    page.rerender(<MethodSampleDisplayWorkspace {...props} initialColumnId="sampleId" stale />);
    expect(screen.getByRole('alert')).toHaveTextContent('当前样品模板已变化');
    expect(apply()).toBeDisabled();
    await user.click(screen.getByRole('button', { name: '取消' }));
    expect(screen.getByRole('dialog', { name: '放弃未应用的表格格式？' })).toBeVisible();
    await user.click(screen.getByRole('button', { name: '放弃格式更改' }));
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
    const repeats = screen.getByRole('textbox', { name: '每个样品的重复次数' });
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

    await user.click(screen.getByRole('tab', { name: '列' }));
    await user.click(columnButton('因子'));
    fireEvent.keyDown(screen.getByRole('combobox', { name: '数字格式' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: '小数位数' }));
    const digits = screen.getByRole('textbox', { name: '小数位数' });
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
    const cleanRepeats = screen.getByRole('textbox', { name: '每个样品的重复次数' });
    cleanRepeats.focus();
    await user.keyboard('{Escape}');
    expect(cleanProps.onClose).toHaveBeenCalledOnce();
    cleanView.unmount();

    const dirtyProps = fixture();
    render(<MethodSampleDisplayWorkspace {...dirtyProps} initialColumnId="factor" />);
    const formatSelect = screen.getByRole('combobox', { name: '数字格式' });
    fireEvent.keyDown(formatSelect, { key: 'ArrowDown' });
    await screen.findByRole('option', { name: '小数位数' });
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('option', { name: '小数位数' })).toBeNull();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(dirtyProps.onClose).not.toHaveBeenCalled();

    fireEvent.keyDown(formatSelect, { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: '小数位数' }));
    const digits = screen.getByRole('textbox', { name: '小数位数' });
    digits.focus();
    await user.keyboard('{Escape}');
    expect(screen.getByRole('dialog', { name: '放弃未应用的表格格式？' })).toBeVisible();
    expect(dirtyProps.onClose).not.toHaveBeenCalled();

    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(dirtyProps.onClose).not.toHaveBeenCalled();
  });
});
