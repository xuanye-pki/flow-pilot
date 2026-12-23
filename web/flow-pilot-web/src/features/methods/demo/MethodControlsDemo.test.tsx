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
  await user.click(screen.getByRole('button', { name: 'New method demo' }));
  const dialog = within(screen.getByRole('dialog', { name: 'New method demo' }));
  expect(dialog.getByRole('combobox', { name: 'Instrument model' })).toBeDisabled();
  await user.click(dialog.getByRole('combobox', { name: 'Instrument type' }));
  expect(screen.getByRole('option', { name: /High-end/ })).toHaveAttribute('aria-disabled', 'true');
  await user.click(screen.getByRole('option', { name: 'Mid-range' }));
  await choose(user, 'Instrument model', 'Lambda 35 Peak');
  await choose(user, 'Method type', 'Timedrive');
  await choose(user, 'Instrument model', 'Lambda 365(+)');
  expect(dialog.getByRole('combobox', { name: 'Method type' })).toHaveValue('');
  expect(dialog.getByRole('combobox', { name: 'Method type' })).toHaveAccessibleDescription('Instrument model changed. Select a method type again.');
  expect(dialog.getByRole('button', { name: 'Create and open editor' })).toBeDisabled();
  await user.click(dialog.getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('textbox', { name: 'Method type' })).toBeNull();
  expect(save).not.toHaveBeenCalled();
});

it('opens a local editor, locks the method type, validates the range and projects only the selected parameter branch', async () => {
  const user = userEvent.setup();
  const save = vi.fn();
  render(<MethodControlsDemo showInstrumentType={false} onSave={save} />);
  await user.click(screen.getByRole('button', { name: 'New method demo' }));
  expect(screen.queryByRole('combobox', { name: 'Instrument type' })).toBeNull();
  await choose(user, 'Instrument model', 'Lambda 35 Peak');
  await choose(user, 'Method type', 'Scan');
  await user.click(screen.getByRole('button', { name: 'Create and open editor' }));
  expect(save).not.toHaveBeenCalled();
  const method = screen.getByRole('textbox', { name: 'Method type' });
  expect(method).toHaveValue('Scan');
  expect(method).toHaveAttribute('readonly');
  const end = screen.getByRole('textbox', { name: 'End wavelength' });
  await user.clear(end);
  await user.type(end, '350{Enter}');
  expect(save).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Save demo' }));
  await user.click(await screen.findByRole('button', { name: 'End value must be greater than start value.' }));
  expect(end).toHaveFocus();
  expect(end).toHaveValue('350');
  expect(save).not.toHaveBeenCalled();

  await user.clear(end);
  await user.type(end, '750.00');
  await user.click(screen.getByRole('button', { name: 'Save demo' }));
  await waitFor(() => expect(save).toHaveBeenCalledExactlyOnceWith({
    modelId: 'lambda-35-peak', methodId: 'scan', section: 'scan',
    parameters: { range: { start: { magnitude: '400', unit: 'nm' }, end: { magnitude: '750.00', unit: 'nm' } }, step: { magnitude: '1', unit: 'nm' } },
  }));
  await user.clear(end);
  await user.click(screen.getByRole('button', { name: 'Restore saved values' }));
  expect(end).toHaveValue('750.00');
});
