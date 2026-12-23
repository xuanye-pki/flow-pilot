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
  render(<FormulaEditor initial={initial} title="Calculation" onApply={onApply} onClose={onClose}
    spectrum={{ source: 'Scan', unit: 'Abs', start: 780.2, end: 380.2, interval: 0.1 }} {...overrides} />);
  const button = (name: string | RegExp) => screen.getByRole('button', { name });
  const field = (name: string) => screen.getByLabelText(name, { selector: 'input,textarea' }) as HTMLInputElement | HTMLTextAreaElement;
  return { onApply, onClose, user, button, field };
}

it('rejects off-grid batch points and skips duplicate names before applying', async () => {
  const { user, button, field, onApply } = open();
  await user.click(button('Read spectrum values…'));
  fireEvent.change(field('Sample positions'), { target: { value: '420, 520.01' } });
  await user.click(button('Generate steps'));
  expect(field('Sample positions')).toHaveAccessibleDescription('Not sampled point(s): 520.01');
  fireEvent.change(field('Sample positions'), { target: { value: '420, 520.1, 620' } });
  await user.click(button('Generate steps'));
  expect(screen.getByRole('status')).toHaveTextContent('Added 2 step(s); skipped A420.');
  expect(button(/A520_1.*YVal\(520.1\)/)).toBeInTheDocument();
  expect(onApply).not.toHaveBeenCalled();
  await user.click(button('Apply to draft'));
  expect(onApply).toHaveBeenCalledWith({ ...initial, steps: [...initial.steps,
    { name: 'A520_1', expression: 'YVal(520.1)', unit: 'Abs', registerResult: false },
    { name: 'A620', expression: 'YVal(620)', unit: 'Abs', registerResult: false },
  ] });
});

it('completes available variables and functions, and handles paired delimiters', async () => {
  const { user, button, field } = open();
  await user.click(button(/^2\. Result/));
  const expression = field('Expression');
  expect(expression).toHaveAttribute('aria-expanded', 'false');
  await user.clear(expression);
  await user.type(expression, '[[ ');
  await user.keyboard('{Backspace}');
  const listbox = screen.getByRole('listbox', { name: 'Expression completions' });
  expect(expression).toHaveAttribute('aria-expanded', 'true');
  expect(expression).toHaveAttribute('aria-controls', listbox.id);
  const selected = expression.getAttribute('aria-activedescendant');
  await user.keyboard('{ArrowDown}');
  expect(expression).not.toHaveAttribute('aria-activedescendant', selected);
  expect(expression).toHaveFocus();
  await user.keyboard('{Escape}');
  expect(expression).toHaveAttribute('aria-expanded', 'false');
  expect(expression).not.toHaveAttribute('aria-activedescendant');
  expect(screen.queryByRole('listbox', { name: 'Expression completions' })).not.toBeInTheDocument();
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
  expect(expression).toHaveAccessibleDescription('sqrt(x) · Square root');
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
  await user.clear(field('Output variable'));
  await user.type(field('Output variable'), 'Read');
  expect(screen.getByRole('status')).toHaveTextContent('Updated 1 reference(s).');
  await user.keyboard('{Control>}z{/Control}');
  expect(field('Output variable')).toHaveValue('A420');
  await user.keyboard('{Control>}{Shift>}z{/Shift}{/Control}');
  expect(field('Output variable')).toHaveValue('Read');
  await user.click(button(/^2\. Result/));
  expect(field('Expression')).toHaveValue('[Read] / [PathLength]');
  await user.click(button('Undo'));
  await user.click(button(/^2\. Result/));
  expect(field('Expression')).toHaveValue('[A420] / [PathLength]');
});

it('keeps reference ownership when typing through a temporary duplicate name', async () => {
  const { user, button, field } = open({ initial: { ...initial, steps: [
    { name: 'Path', expression: '1', registerResult: false },
    ...initial.steps,
  ] } });
  await user.click(button(/^2\. A420/));
  await user.clear(field('Output variable'));
  await user.type(field('Output variable'), 'PathRead');
  await user.click(button(/^3\. Result/));
  expect(field('Expression')).toHaveValue('[PathRead] / [PathLength]');
});

it('keeps unsaved changes on Escape until the user chooses to apply or discard', async () => {
  const { user, button, field, onApply, onClose } = open();
  await user.clear(field('Unit'));
  await user.keyboard('{Escape}');
  const prompt = screen.getByRole('dialog', { name: 'Unapplied changes in processing steps' });
  expect(onClose).not.toHaveBeenCalled();
  await user.click(within(prompt).getByRole('button', { name: 'Keep editing' }));
  expect(field('Unit')).toHaveValue('');
  await user.click(button('Close'));
  await user.click(within(screen.getByRole('dialog', { name: 'Unapplied changes in processing steps' }))
    .getByRole('button', { name: 'Apply to draft' }));
  expect(onApply.mock.calls[0][0].steps[0].unit).toBeNull();
  expect(onClose).toHaveBeenCalledOnce();
});

it('focuses and selects the reported expression span', async () => {
  const { field } = open({ location: { code: 'Unknown', message: 'Unknown variable', stepNumber: 2, field: 'expression', start: 9, length: 12 } });
  const expression = field('Expression');
  await waitFor(() => expect(expression).toHaveFocus());
  expect(expression.value.slice(expression.selectionStart!, expression.selectionEnd!)).toBe('[PathLength]');
});

it('lets published formulas navigate steps without permitting any edits', async () => {
  const { user, button, field, onApply } = open({ readOnly: true });
  await user.click(button(/^2\. Result/));
  expect(field('Expression')).toHaveAttribute('readonly');
  expect(field('Output variable')).toHaveAttribute('readonly');
  expect(field('Field unit')).toHaveAttribute('readonly');
  expect(screen.getByText('Register as result')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Apply to draft|New step|Read spectrum values/ })).not.toBeInTheDocument();
  expect(onApply).not.toHaveBeenCalled();
});

it('keeps the prototype columns distinct and places each helper with its editing action', async () => {
  const { user, button, field, onApply } = open();
  const dialog = screen.getByRole('dialog', { name: 'Edit processing steps · Calculation' });
  const columns = within(dialog).getAllByRole('region');
  expect(columns.map(column => column.getAttribute('aria-label'))).toEqual(['Variables', 'Ordered steps', 'Step details']);
  expect(within(columns[0]).getByRole('textbox', { name: 'Sample row field name' })).toHaveValue('PathLength');
  expect(within(columns[1]).getByRole('button', { name: /^1\. A420/ })).toHaveAttribute('aria-current', 'step');
  expect(field('Expression').tagName).toBe('TEXTAREA');
  await user.click(button('Read spectrum values…'));
  const batch = within(columns[1]).getByRole('form', { name: 'Read spectrum values' });
  fireEvent.change(within(batch).getByRole('textbox', { name: 'Sample positions' }), { target: { value: '520.1 620' } });
  await user.click(within(batch).getByRole('button', { name: 'Generate steps' }));
  expect(within(columns[1]).getByRole('button', { name: /A620.*YVal\(620\)/ })).toBeVisible();
  await user.click(button('YVal lookup…'));
  expect(within(columns[2]).getByRole('form', { name: 'YVal lookup' })).toBeVisible();
  expect(onApply).not.toHaveBeenCalled();
});


it('keeps the original long variable identifier in the row and inserts it in full', async () => {
  const name = 'ColourIntensityFromTheFullAbsorbanceSpectrum';
  const { user, button, field } = open({ initial: { ...initial, steps: [
    { ...initial.steps[0], name },
    initial.steps[1],
  ] } });
  const variables = within(screen.getByRole('region', { name: 'Variables' }));
  expect(variables.getByRole('button', { name: new RegExp(name) })).toBeDisabled();
  expect(variables.getByTitle(name)).toHaveTextContent(`[${name}]`);
  await user.click(button(/^2\. Result/));
  await user.clear(field('Expression'));
  await user.click(variables.getByRole('button', { name: new RegExp(name) }));
  expect(field('Expression')).toHaveValue(`[${name}]`);
});
