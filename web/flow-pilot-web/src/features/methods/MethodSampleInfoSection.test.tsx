import { useState } from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { MethodSampleInfoSection } from './MethodSampleInfoSection';
import {
  addSampleRow, changeSampleGroup, duplicateSampleGroup, editSampleRow, EMPTY_SAMPLE_TEMPLATE, SAMPLE_PATH,
  moveSampleGroup, removeSampleColumn, removeSampleGroup, sampleGroupId, type SampleTemplate,
} from './methodSampleTemplate';

function Fixture({ methodType = 'Scan', locate, fieldErrors = {} }: {
  methodType?: string; locate?: { path: string }; fieldErrors?: Record<string, string>;
}) {
  const [template, setTemplate] = useState<SampleTemplate | undefined>();
  return <MethodSampleInfoSection value={template} methodType={methodType} onChange={setTemplate}
    locate={locate} fieldErrors={fieldErrors} />;
}

describe('Method Sample Info', () => {
  it('stages visual precision until Apply, retains raw cells, and requires explicit discard', async () => {
    const user = userEvent.setup();
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const original = { ...template, rows: [{ ...row, factor: '0.0250050000010000' }] };
    const update = vi.fn();
    render(<MethodSampleInfoSection value={original} methodType="Scan" onChange={update} />);
    async function select(label: string, option: string) {
      await user.click(screen.getByRole('combobox', { name: label }));
      await user.click(screen.getByRole('option', { name: option }));
    }
    await user.click(screen.getByRole('button', { name: 'Format Table' }));
    const format = within(screen.getByRole('dialog', { name: /Format Table/ }));
    expect(format.getByRole('checkbox', { name: '显示此列' })).toBeDisabled();
    await select('列', '因子');
    await select('数字格式', '小数位数');
    const digits = format.getByRole('textbox', { name: '小数位数' });
    await user.clear(digits);
    await user.type(digits, '10');
    expect(digits).toHaveValue('10');
    expect(format.getByRole('button', { name: '应用格式' })).toBeDisabled();
    await user.clear(digits);
    await user.type(digits, '2');
    expect(format.getByRole('cell', { name: '0.03' })).toBeVisible();
    expect(update).not.toHaveBeenCalled();
    await user.click(format.getByRole('button', { name: '取消' }));
    expect(format.getByRole('alert')).toHaveTextContent('放弃未应用的表格格式');
    await user.click(format.getByRole('button', { name: '继续编辑' }));
    await user.click(format.getByRole('button', { name: '应用格式' }));
    expect(update).toHaveBeenCalledOnce();
    expect(update.mock.calls[0]?.[0].rows).toBe(original.rows);
    expect(update.mock.calls[0]?.[0].display.columns.find((col: { columnId: string }) => col.columnId === 'factor'))
      .toEqual({ columnId: 'factor', precisionMode: 'DecimalPlaces', digits: 2 });
  });

  it('keeps unapplied formats on the original view and refuses to apply a stale copy', async () => {
    const user = userEvent.setup();
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const update = vi.fn();
    const editor = render(<MethodSampleInfoSection value={template} methodType="Scan" onChange={update} />);
    const open = () => user.click(screen.getByRole('button', { name: 'Format Table' }));
    await open();
    const modal = () => within(screen.getByRole('dialog', { name: /Format Table/ }));
    await user.click(modal().getByRole('button', { name: '下移列' }));
    expect(modal().getByRole('button', { name: '应用格式' })).toBeEnabled();
    editor.rerender(<MethodSampleInfoSection value={template} methodType="Scan" active={false} onChange={update} />);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    const changed = { ...template, rows: [{ ...row, factor: '2' }] };
    editor.rerender(<MethodSampleInfoSection value={changed} methodType="Scan" active onChange={update} />);
    expect(modal().getByRole('alert')).toHaveTextContent('样品模板已在其他操作中变化');
    expect(modal().getByRole('button', { name: '应用格式' })).toBeDisabled();
    await user.click(modal().getByRole('button', { name: '取消' }));
    await user.click(modal().getByRole('button', { name: '放弃格式更改' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await open();
    expect(modal().getByRole('button', { name: '应用格式' })).toBeDisabled();
    expect(update).not.toHaveBeenCalled();
  });

  it('defaults to empty method rows, adds a standard row, and adapts concentration to the role', async () => {
    const user = userEvent.setup();
    render(<Fixture methodType="WavelengthQuant" />);
    expect(await screen.findByText(/暂无默认样品行/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '新增样品行' }));
    const inspector = within(screen.getByRole('complementary', { name: '样品检查器' }));
    expect(inspector.getByRole('textbox', { name: /样品名称/ })).toHaveValue('Sample_1');
    expect(inspector.getByRole('combobox', { name: '样品类型' })).toHaveTextContent('Sample');
    expect(inspector.getByRole('textbox', { name: '浓度' })).not.toBeRequired();
    expect(inspector.queryByRole('textbox', { name: '因子' })).not.toBeInTheDocument();
    await user.click(inspector.getByRole('combobox', { name: '样品类型' }));
    await user.click(screen.getByRole('option', { name: 'Standard' }));
    expect(inspector.getByRole('textbox', { name: /浓度/ })).toBeRequired();
    await user.click(inspector.getByRole('combobox', { name: '样品类型' }));
    await user.click(screen.getByRole('option', { name: 'Control' }));
    expect(inspector.getByRole('textbox', { name: /浓度/ })).toBeRequired();
    expect(inspector.queryByRole('combobox', { name: '重复样品组' })).not.toBeInTheDocument();
    await user.click(inspector.getByRole('combobox', { name: '样品类型' }));
    await user.click(screen.getByRole('option', { name: 'Blank' }));
    expect(inspector.getByRole('textbox', { name: '浓度' })).not.toBeRequired();
  });

  it('locates an issue in a previously unselected row and retains invalid working values', async () => {
    const user = userEvent.setup();
    const fixture = render(<Fixture />);
    await user.click(screen.getByRole('button', { name: '新增样品行' }));
    await user.type(screen.getByRole('textbox', { name: '因子' }), 'bad');
    await user.click(screen.getByRole('button', { name: '新增样品行' }));
    expect(screen.getByRole('textbox', { name: '因子' })).toHaveValue('1');
    const path = `${SAMPLE_PATH}.rows[0].factor`;
    fixture.rerender(<Fixture locate={{ path }} fieldErrors={{ [path]: '因子必须为有效数字。' }} />);
    expect(screen.getByRole('textbox', { name: '因子' })).toHaveFocus();
    expect(screen.getByRole('textbox', { name: '因子' })).toHaveValue('1bad');
    expect(screen.getByText('因子必须为有效数字。')).toBeInTheDocument();
  });

  it('locates the same row by UUID even if its old server index now belongs to another row', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const bad = { ...second.row, factor: 'not-a-number' };
    render(<MethodSampleInfoSection value={{ ...second.template, rows: [bad, first.row] }}
      methodType="Scan" onChange={() => undefined}
      locate={{ path: `${SAMPLE_PATH}.rows[1].factor`, target: { kind: 'row', id: bad.id, field: 'factor' } }} />);
    const input = screen.getByRole('textbox', { name: '因子' });
    expect(input).toHaveFocus();
    expect(input).toHaveValue('not-a-number');
  });

  it('hides dormant Routine values, then focuses the exact invalid row; zero is not inheritance', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const value = { ...template, rows: [{ ...row, targetTemperatureCOverride: '37 invalid' }] };
    const change = vi.fn();
    const path = `${SAMPLE_PATH}.rows[0].targetTemperatureCOverride`;
    const editor = render(<MethodSampleInfoSection value={value} methodType="Scan" onChange={change} />);
    expect(screen.queryByRole('columnheader', { name: '样品目标温度 (°C)' })).not.toBeInTheDocument();
    editor.rerender(<MethodSampleInfoSection value={value} methodType="Scan" targetTemperature={25}
      onChange={change} locate={{ path, target: { kind: 'row', id: row.id, field: 'targetTemperatureCOverride' } }} />);
    const input = screen.getByRole('textbox', { name: '样品目标温度 (°C)' });
    expect(input).toHaveFocus();
    expect(input).toHaveValue('37 invalid');
    fireEvent.change(input, { target: { value: '0' } });
    expect(change).toHaveBeenLastCalledWith(expect.objectContaining({ rows: [expect.objectContaining({ targetTemperatureCOverride: '0' })] }));
    fireEvent.change(input, { target: { value: '默认' } });
    expect(change).toHaveBeenLastCalledWith(expect.objectContaining({ rows: [expect.objectContaining({ targetTemperatureCOverride: null })] }));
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
    const input = screen.getByRole('textbox', { name: '进样针深度 (mm)' });
    expect(input).toHaveFocus();
    expect(input).toHaveValue('bad input');
    fireEvent.change(input, { target: { value: '0' } });
    expect(change).toHaveBeenLastCalledWith(expect.objectContaining({
      rows: [expect.objectContaining({ id: bad.id, autoSampler: { position: 3, probeDepthMmOverride: '0' } }), template.rows[1]],
    }));
    editor.rerender(<MethodSampleInfoSection value={template} methodType="Scan" onChange={change} />);
    expect(screen.queryByRole('columnheader', { name: '进样位置' })).not.toBeInTheDocument();
  });

  it('reveals the exact Sipper sample timing issue on re-enable without showing a dormant column', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const bad = { ...second.row, sipper: { fillSecondsOverride: 'unfinished' } };
    const value = { ...second.template, rows: [bad, first.row] };
    const change = vi.fn();
    const path = `${SAMPLE_PATH}.rows[1].sipper.fillSecondsOverride`;
    const ui = render(<MethodSampleInfoSection value={value} methodType="Scan" onChange={change} />);
    expect(screen.queryByRole('columnheader', { name: 'Sipper 吸样时间 (s)' })).not.toBeInTheDocument();
    ui.rerender(<MethodSampleInfoSection value={value} methodType="Scan" sipper={{ enabled: true, fillSeconds: 2 }}
      onChange={change} locate={{ path, target: { kind: 'row', id: bad.id, field: 'sipper.fillSecondsOverride' } }} />);
    const input = screen.getByRole('textbox', { name: 'Sipper 吸样时间 (s)' });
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
    expect(screen.getByRole('textbox', { name: '因子' })).toHaveFocus();
    editor.rerender(<MethodSampleInfoSection value={template} methodType="Scan" onChange={() => undefined}
      locate={{ path, target: { kind: 'row', id: 'removed-uuid', field: 'factor' } }} />);
    expect(screen.getByLabelText('样品信息编辑器')).toHaveFocus();
    expect(document.activeElement).not.toBe(screen.queryByRole('textbox', { name: '因子' }));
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
    const { template } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    render(<MethodSampleInfoSection value={template} methodType="Scan" />);
    expect(screen.getByRole('heading', { name: '冻结的样品信息' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /检查第 1 行/ }));
    expect(screen.getByRole('textbox', { name: /样品名称/ })).toHaveValue('Sample_1');
    expect(screen.getByRole('textbox', { name: /样品名称/ })).toBeDisabled();
    expect(screen.queryByRole('button', { name: '新增样品行' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: '移除样品行' })).not.toBeInTheDocument();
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

  it('selects the copied or neighboring row in the inspector after a toolbar mutation', async () => {
    const user = userEvent.setup();
    render(<Fixture />);
    const add = screen.getByRole('button', { name: '新增样品行' });
    const duplicate = screen.getByRole('button', { name: /^复制$/ });
    expect(duplicate).toBeDisabled();
    await user.click(add);
    await user.type(screen.getByRole('textbox', { name: '备注' }), 'retain me');
    await user.click(duplicate);
    expect(screen.getByRole('textbox', { name: /样品名称/ })).toHaveValue('Sample_2');
    expect(screen.getByRole('textbox', { name: '备注' })).toHaveValue('retain me');
    await user.click(screen.getByRole('button', { name: '上移样品组' }));
    expect(screen.getByRole('textbox', { name: /样品名称/ })).toHaveValue('Sample_2');
    await user.click(screen.getByRole('button', { name: '移除样品行' }));
    expect(screen.getByRole('textbox', { name: /样品名称/ })).toHaveValue('Sample_1');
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
    await user.click(screen.getByRole('button', { name: '粘贴 Excel / CSV' }));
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
    await user.click(screen.getByRole('button', { name: '粘贴 Excel / CSV' }));
    const manual = within(await screen.findByRole('dialog', { name: '从 Excel / CSV 粘贴' }));
    const text = 'Factor\n1.0500\ninvalid';
    fireEvent.change(manual.getByRole('textbox', { name: /表格数据/ }), { target: { value: text } });
    await user.click(manual.getByRole('button', { name: /^粘贴$/ }));
    clipboard.mockRestore();
    expect(await screen.findByText('1 行 · 可选默认样品')).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: /粘贴第 3 行 · 因子/ }));
    const dialog = within(await screen.findByRole('dialog', { name: '查看原始粘贴内容' }));
    const source = dialog.getByRole('textbox', { name: /表格数据/ });
    expect(source).toHaveValue(text);
    expect(source).toHaveAttribute('readonly');
    expect(dialog.queryByRole('button', { name: /^粘贴$/ })).not.toBeInTheDocument();
    await user.click(dialog.getByRole('button', { name: '关闭' }));
    expect(screen.getByText('1 行 · 可选默认样品')).toBeInTheDocument();
  });

});
