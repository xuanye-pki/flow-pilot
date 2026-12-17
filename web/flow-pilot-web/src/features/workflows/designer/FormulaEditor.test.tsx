import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { FormulaEditor } from './FormulaEditor';
import type { Formula } from './formulaEditing';

const initial: Formula = {
  spectrumName: 'Spectrum',
  numericVariables: [{ name: 'PathLength', type: 'number', unit: null }],
  steps: [
    { name: 'A420', expression: 'YVal(420)', unit: 'Abs', registerResult: false },
    { name: 'Result', expression: '[A420] / [PathLength]', unit: null, registerResult: true },
  ],
};

function open(overrides: Partial<Parameters<typeof FormulaEditor>[0]> = {}) {
  const onApply = vi.fn();
  const onClose = vi.fn();
  const user = userEvent.setup();
  render(<FormulaEditor initial={initial} title="计算" onApply={onApply} onClose={onClose}
    spectrum={{ source: '扫描', unit: 'Abs', start: 780.2, end: 380.2, interval: 0.1 }} {...overrides} />);
  const button = (name: string | RegExp) => screen.getByRole('button', { name });
  const field = (name: string) => screen.getByLabelText(name, { selector: 'input,textarea' }) as HTMLInputElement | HTMLTextAreaElement;
  return { onApply, onClose, user, button, field };
}

it('rejects off-grid batch points and skips duplicate names before applying', async () => {
  const { user, button, field, onApply } = open();
  await user.click(button('读取光谱值…'));
  fireEvent.change(field('采样位置列表'), { target: { value: '420, 520.01' } });
  await user.click(button('生成步骤'));
  expect(field('采样位置列表')).toHaveAccessibleDescription('不是采样点：520.01');
  fireEvent.change(field('采样位置列表'), { target: { value: '420, 520.1, 620' } });
  await user.click(button('生成步骤'));
  expect(screen.getByRole('status')).toHaveTextContent('已新增 2 步；已跳过 A420');
  expect(button(/A520_1.*YVal\(520.1\)/)).toBeInTheDocument();
  expect(onApply).not.toHaveBeenCalled();
  await user.click(button('应用到草稿'));
  expect(onApply).toHaveBeenCalledWith({ ...initial, steps: [...initial.steps,
    { name: 'A520_1', expression: 'YVal(520.1)', unit: 'Abs', registerResult: false },
    { name: 'A620', expression: 'YVal(620)', unit: 'Abs', registerResult: false },
  ] });
});

it('completes available variables and functions, and handles paired delimiters', async () => {
  const { user, button, field } = open();
  await user.click(button(/^2\. Result/));
  const expression = field('表达式');
  expect(expression).toHaveAttribute('aria-expanded', 'false');
  await user.clear(expression);
  await user.type(expression, '[[ ');
  await user.keyboard('{Backspace}');
  const listbox = screen.getByRole('listbox', { name: '表达式补全' });
  expect(expression).toHaveAttribute('aria-expanded', 'true');
  expect(expression).toHaveAttribute('aria-controls', listbox.id);
  const selected = expression.getAttribute('aria-activedescendant');
  await user.keyboard('{ArrowDown}');
  expect(expression).not.toHaveAttribute('aria-activedescendant', selected);
  expect(expression).toHaveFocus();
  await user.keyboard('{Escape}');
  expect(expression).toHaveAttribute('aria-expanded', 'false');
  expect(expression).not.toHaveAttribute('aria-activedescendant');
  expect(screen.queryByRole('listbox', { name: '表达式补全' })).not.toBeInTheDocument();
  await user.clear(expression);
  await user.type(expression, '[[Pa');
  expect(screen.getByRole('option', { name: '[PathLength]' })).toBeInTheDocument();
  await user.keyboard('{Enter}');
  expect(expression).toHaveValue('[PathLength]');
  expect(expression).toHaveAttribute('aria-expanded', 'false');
  await user.clear(expression);
  await user.type(expression, 'sq');
  await user.keyboard('{Tab}');
  expect(expression).toHaveValue('sqrt()');
  expect(expression.selectionStart).toBe(5);
  expect(expression).toHaveAccessibleDescription('sqrt(x) · 平方根');
  await user.keyboard('{Backspace}');
  expect(expression).toHaveValue('sqrt');
  await user.clear(expression);
  await user.type(expression, '(');
  expect(expression).toHaveValue('()');
  expect(expression.selectionStart).toBe(1);
  await user.keyboard(')');
  expect(expression.selectionStart).toBe(2);
  await user.type(expression, '9');
  expression.setSelectionRange(2, 3);
  await user.keyboard('(');
  expect(expression).toHaveValue('()(9)');
});

it('coalesces field editing and undoes synchronized rename without losing expressions', async () => {
  const { user, button, field } = open();
  await user.clear(field('输出变量名'));
  await user.type(field('输出变量名'), 'Read');
  expect(screen.getByRole('status')).toHaveTextContent('已同步更新 1 处引用');
  await user.keyboard('{Control>}z{/Control}');
  expect(field('输出变量名')).toHaveValue('A420');
  await user.keyboard('{Control>}{Shift>}z{/Shift}{/Control}');
  expect(field('输出变量名')).toHaveValue('Read');
  await user.click(button(/^2\. Result/));
  expect(field('表达式')).toHaveValue('[Read] / [PathLength]');
  await user.click(button('撤销'));
  await user.click(button(/^2\. Result/));
  expect(field('表达式')).toHaveValue('[A420] / [PathLength]');
});

it('keeps reference ownership when typing through a temporary duplicate name', async () => {
  const { user, button, field } = open({ initial: { ...initial, steps: [
    { name: 'Path', expression: '1', registerResult: false },
    ...initial.steps,
  ] } });
  await user.click(button(/^2\. A420/));
  await user.clear(field('输出变量名'));
  await user.type(field('输出变量名'), 'PathRead');
  await user.click(button(/^3\. Result/));
  expect(field('表达式')).toHaveValue('[PathRead] / [PathLength]');
});

it('keeps unsaved changes on Escape until the user chooses to apply or discard', async () => {
  const { user, button, field, onApply, onClose } = open();
  await user.clear(field('单位'));
  await user.keyboard('{Escape}');
  const prompt = screen.getByRole('dialog', { name: '处理步骤有未应用的修改' });
  expect(onClose).not.toHaveBeenCalled();
  await user.click(within(prompt).getByRole('button', { name: '继续编辑' }));
  expect(field('单位')).toHaveValue('');
  await user.click(button('关闭'));
  await user.click(within(screen.getByRole('dialog', { name: '处理步骤有未应用的修改' }))
    .getByRole('button', { name: '应用到草稿' }));
  expect(onApply.mock.calls[0][0].steps[0].unit).toBeNull();
  expect(onClose).toHaveBeenCalledOnce();
});

it('focuses and selects the reported expression span', async () => {
  const { field } = open({ location: { code: 'Unknown', message: '未知变量', stepNumber: 2, field: 'expression', start: 9, length: 12 } });
  const expression = field('表达式');
  await waitFor(() => expect(expression).toHaveFocus());
  expect(expression.value.slice(expression.selectionStart!, expression.selectionEnd!)).toBe('[PathLength]');
});

it('lets published formulas navigate steps without permitting any edits', async () => {
  const { user, button, field, onApply } = open({ readOnly: true });
  await user.click(button(/^2\. Result/));
  expect(field('表达式')).toHaveAttribute('readonly');
  expect(field('输出变量名')).toHaveAttribute('readonly');
  expect(field('字段单位')).toHaveAttribute('readonly');
  expect(screen.getByText('登记为结果')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /应用到草稿|新步骤|读取光谱值/ })).not.toBeInTheDocument();
  expect(onApply).not.toHaveBeenCalled();
});

it('keeps the prototype columns distinct and places each helper with its editing action', async () => {
  const { user, button, field, onApply } = open();
  const dialog = screen.getByRole('dialog', { name: '编辑处理步骤 · 计算' });
  const columns = within(dialog).getAllByRole('region');
  expect(columns.map(column => column.getAttribute('aria-label'))).toEqual(['变量', '有序步骤', '步骤详情']);
  expect(within(columns[0]).getByRole('textbox', { name: '样品行字段名' })).toHaveValue('PathLength');
  expect(within(columns[1]).getByRole('button', { name: /^1\. A420/ })).toHaveAttribute('aria-current', 'step');
  expect(field('表达式').tagName).toBe('TEXTAREA');
  await user.click(button('读取光谱值…'));
  const batch = within(columns[1]).getByRole('form', { name: '读取光谱值' });
  fireEvent.change(within(batch).getByRole('textbox', { name: '采样位置列表' }), { target: { value: '520.1 620' } });
  await user.click(within(batch).getByRole('button', { name: '生成步骤' }));
  expect(within(columns[1]).getByRole('button', { name: /A620.*YVal\(620\)/ })).toBeVisible();
  await user.click(button('YVal 取值…'));
  expect(within(columns[2]).getByRole('form', { name: 'YVal 取值' })).toBeVisible();
  expect(onApply).not.toHaveBeenCalled();
});


it('keeps the original long variable identifier in the row and inserts it in full', async () => {
  const name = 'ColourIntensityFromTheFullAbsorbanceSpectrum';
  const { user, button, field } = open({ initial: { ...initial, steps: [
    { ...initial.steps[0], name },
    initial.steps[1],
  ] } });
  const variables = within(screen.getByRole('region', { name: '变量' }));
  expect(variables.getByRole('button', { name: new RegExp(name) })).toBeDisabled();
  expect(variables.getByTitle(name)).toHaveTextContent(`[${name}]`);
  await user.click(button(/^2\. Result/));
  await user.clear(field('表达式'));
  await user.click(variables.getByRole('button', { name: new RegExp(name) }));
  expect(field('表达式')).toHaveValue(`[${name}]`);
});
