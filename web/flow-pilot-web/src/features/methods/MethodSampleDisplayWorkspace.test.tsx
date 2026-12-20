import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { MethodSampleDisplayWorkspace } from './MethodSampleDisplayWorkspace';
import { addSampleRow, EMPTY_SAMPLE_TEMPLATE } from './methodSampleTemplate';

function fixture() {
  const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
  return {
    template: { ...template, rows: [{ ...row, factor: '0.0250050000010000' }] },
    methodName: '真实方法', methodType: 'Scan', active: true, stale: false,
    onDirty: vi.fn(), onApply: vi.fn(), onClose: vi.fn(),
  };
}

describe('Format Table workspace', () => {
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

  it('keeps a numeric setting local and locates its invalid field across column selection', async () => {
    const user = userEvent.setup();
    const props = fixture();
    render(<MethodSampleDisplayWorkspace {...props} />);
    expect(screen.getByRole('heading', { name: /Format Table/ })).toHaveFocus();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByRole('checkbox', { name: '显示此列' })).toBeDisabled();
    const select = async (name: string, option: string) => {
      fireEvent.keyDown(screen.getByRole('combobox', { name }), { key: 'ArrowDown' });
      await user.click(await screen.findByRole('option', { name: option }));
    };
    await select('列', '因子');
    await select('数字格式', '小数位数');
    const digits = () => screen.getByRole('textbox', { name: '小数位数' });
    fireEvent.change(digits(), { target: { value: '10' } });
    expect(digits()).toHaveValue('10');
    await select('列', '备注');
    expect(screen.getByRole('button', { name: '应用格式' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: '定位位数' }));
    expect(digits()).toHaveFocus();
    expect(digits()).toHaveValue('10');
    fireEvent.change(digits(), { target: { value: '2' } });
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
    render(<MethodSampleDisplayWorkspace {...props} />);
    const select = async (label: string, value: string) => {
      fireEvent.keyDown(screen.getByRole('combobox', { name: label }), { key: 'ArrowDown' });
      await user.click(await screen.findByRole('option', { name: value }));
    };
    expect(screen.queryByRole('textbox', { name: '格式示例' })).toBeNull();
    await select('列', '因子');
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
    const display = { columns: [{ columnId: 'factor', precisionMode: 'SignificantFigures', digits: 4 }] };
    render(<MethodSampleDisplayWorkspace methodName={props.methodName} methodType="Scan"
      active frozenRevision={2} template={{ ...props.template, display }} onClose={props.onClose} />);
    expect(screen.getByText('V2 · 只读修订')).toBeVisible();
    fireEvent.keyDown(screen.getByRole('combobox', { name: '列' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: '因子' }));
    const setting = screen.getByRole('combobox', { name: '数字格式' });
    expect(setting).toHaveTextContent('有效数字');
    expect(setting).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('textbox', { name: '有效数字' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: '显示此列' })).toBeDisabled();
    expect(screen.getByRole('button', { name: '下移列' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: '格式示例' })).toHaveValue('123.5');
    expect(screen.queryByRole('button', { name: '应用格式' })).toBeNull();
    await user.click(screen.getByRole('button', { name: '关闭' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('locks both configured identity columns and keeps other moves after them', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const custom = { id: 'd4538a36-d578-4408-bca0-74e176a94df5', name: '路径长度', kind: 'DataEntry',
      fieldType: 'Number', required: false, unit: 'mm', choices: [] };
    render(<MethodSampleDisplayWorkspace {...props} template={{ ...props.template, columns: [custom] }} cellSlots={[1]} />);
    const up = screen.getByRole('button', { name: '上移列' });
    const down = screen.getByRole('button', { name: '下移列' });
    const select = async (name: string) => {
      fireEvent.keyDown(screen.getByRole('combobox', { name: '列' }), { key: 'ArrowDown' });
      await user.click(await screen.findByRole('option', { name }));
    };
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
    const view = render(<MethodSampleDisplayWorkspace {...props} template={template} />);
    const apply = () => screen.getByRole('button', { name: '应用格式' });
    const select = async (name: string) => {
      fireEvent.keyDown(screen.getByRole('combobox', { name: '列' }), { key: 'ArrowDown' });
      await user.click(await screen.findByRole('option', { name }));
    };
    expect(apply()).toBeDisabled();
    await select('类型');
    expect(screen.getByRole('button', { name: '上移列' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: '取消' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(props.onApply).not.toHaveBeenCalled();
    expect(JSON.stringify(template)).toBe(stored);
    view.unmount();
    render(<MethodSampleDisplayWorkspace {...props} template={template} />);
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
    const page = render(<MethodSampleDisplayWorkspace {...props} />);
    const apply = () => screen.getByRole('button', { name: '应用格式' });
    fireEvent.keyDown(screen.getByRole('combobox', { name: '列' }), { key: 'ArrowDown' });
    await user.click(await screen.findByRole('option', { name: '说明' }));
    await user.click(screen.getByRole('button', { name: '下移列' }));
    expect(apply()).toBeEnabled();
    page.rerender(<MethodSampleDisplayWorkspace {...props} active={false} />);
    page.rerender(<MethodSampleDisplayWorkspace {...props} stale />);
    expect(screen.getByRole('alert')).toHaveTextContent('当前样品模板已变化');
    expect(apply()).toBeDisabled();
    await user.click(screen.getByRole('button', { name: '取消' }));
    expect(screen.getByRole('dialog', { name: '放弃未应用的表格格式？' })).toBeVisible();
    await user.click(screen.getByRole('button', { name: '放弃格式更改' }));
    expect(props.onClose).toHaveBeenCalledOnce();
    expect(props.onApply).not.toHaveBeenCalled();
  });
});
