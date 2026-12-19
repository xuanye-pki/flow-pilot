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

  it('retains staged ordering through inactive state and never applies a stale base', async () => {
    const user = userEvent.setup();
    const props = fixture();
    const page = render(<MethodSampleDisplayWorkspace {...props} />);
    const apply = () => screen.getByRole('button', { name: '应用格式' });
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
