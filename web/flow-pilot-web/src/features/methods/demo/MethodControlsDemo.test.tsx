import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { MethodControlsDemo } from './MethodControlsDemo';

async function choose(user: ReturnType<typeof userEvent.setup>, field: string, option: string) {
  await user.click(screen.getByRole('combobox', { name: field }));
  await user.click(screen.getByRole('option', { name: option }));
}

it('supports the visible instrument type, clears an incompatible method, and cancels without creating an editor', async () => {
  const user = userEvent.setup();
  const save = vi.fn();
  render(<MethodControlsDemo showInstrumentType onSave={save} />);
  await user.click(screen.getByRole('button', { name: '新建方法示例' }));
  const dialog = within(screen.getByRole('dialog', { name: '新建方法示例' }));
  expect(dialog.getByRole('combobox', { name: '仪器型号' })).toBeDisabled();
  await user.click(dialog.getByRole('combobox', { name: '仪器类型' }));
  expect(screen.getByRole('option', { name: /High-end/ })).toHaveAttribute('aria-disabled', 'true');
  await user.click(screen.getByRole('option', { name: 'Mid-range' }));
  await choose(user, '仪器型号', 'Lambda 35 Peak');
  await choose(user, '方法类型', 'Timedrive');
  await choose(user, '仪器型号', 'Lambda 365(+)');
  expect(dialog.getByRole('combobox', { name: '方法类型' })).toHaveValue('');
  expect(dialog.getByRole('combobox', { name: '方法类型' })).toHaveAccessibleDescription('仪器型号已变更，请重新选择方法类型。');
  expect(dialog.getByRole('button', { name: '创建并打开编辑器' })).toBeDisabled();
  await user.click(dialog.getByRole('button', { name: '取消' }));
  expect(screen.queryByRole('textbox', { name: '方法类型' })).toBeNull();
  expect(save).not.toHaveBeenCalled();
});

it('opens a local editor, locks the method type, validates the range and projects only the selected parameter branch', async () => {
  const user = userEvent.setup();
  const save = vi.fn();
  render(<MethodControlsDemo showInstrumentType={false} onSave={save} />);
  await user.click(screen.getByRole('button', { name: '新建方法示例' }));
  expect(screen.queryByRole('combobox', { name: '仪器类型' })).toBeNull();
  await choose(user, '仪器型号', 'Lambda 35 Peak');
  await choose(user, '方法类型', 'Scan');
  await user.click(screen.getByRole('button', { name: '创建并打开编辑器' }));
  expect(save).not.toHaveBeenCalled();
  const method = screen.getByRole('textbox', { name: '方法类型' });
  expect(method).toHaveValue('Scan');
  expect(method).toHaveAttribute('readonly');
  const end = screen.getByRole('textbox', { name: '结束波长' });
  await user.clear(end);
  await user.type(end, '350{Enter}');
  expect(save).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: '保存示例' }));
  await user.click(await screen.findByRole('button', { name: '结束值必须大于起始值。' }));
  expect(end).toHaveFocus();
  expect(end).toHaveValue('350');
  expect(save).not.toHaveBeenCalled();

  await user.clear(end);
  await user.type(end, '750.00');
  await user.click(screen.getByRole('button', { name: '保存示例' }));
  await waitFor(() => expect(save).toHaveBeenCalledExactlyOnceWith({
    modelId: 'lambda-35-peak', methodId: 'scan', section: 'scan',
    parameters: { range: { start: { magnitude: '400', unit: 'nm' }, end: { magnitude: '750.00', unit: 'nm' } }, step: { magnitude: '1', unit: 'nm' } },
  }));
  await user.clear(end);
  await user.click(screen.getByRole('button', { name: '恢复已保存值' }));
  expect(end).toHaveValue('750.00');
});
