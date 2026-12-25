import { useRef, useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { EquationOperandEditor } from './EquationOperandEditor';
import type { components } from '../../../infrastructure/http/generated/schema';

const catalogFunctions: components['schemas']['EquationFunctionCapability'][] = [
  { name: 'Sqrt', category: 'Math & Trig', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 1,
    previewMaxArguments: 1, previewSignature: 'Sqrt(x)', supportsOfflinePreview: true },
  { name: 'Sqr', category: 'Math & Trig', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 1,
    previewMaxArguments: 1, supportsOfflinePreview: true },
  { name: 'Min', category: 'Math & Trig', spectrumUvMinArguments: 2, spectrumUvMaxArguments: 16,
    previewMaxArguments: 16, supportsOfflinePreview: true },
  { name: 'PeakX', category: 'Spectroscopy', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 7,
    previewMaxArguments: null, supportsOfflinePreview: false },
];

function renderEditor(initial = '', functions?: components['schemas']['EquationFunctionCapability'][]) {
  const changed = vi.fn();
  const forwarded = vi.fn();
  function Fixture() {
    const [text, setText] = useState(initial);
    const input = useRef<HTMLTextAreaElement>(null);
    return <div onKeyDown={forwarded}>
      <EquationOperandEditor text={text} operands={[{ name: 'Alpha' }, { name: 'Beta' }]} functions={functions} input={input}
        onChange={(next) => { setText(next); changed(next); }} />
      <button>Next field</button>
    </div>;
  }
  render(<Fixture />);
  return { field: screen.getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' }), changed, forwarded, user: userEvent.setup() };
}

describe('Equation Formula completion', () => {
  it('pairs brackets and accepts the active option once with Tab, retaining focus and exact caret', async () => {
    const { field, changed, user } = renderEditor();
    await user.click(field);
    await user.keyboard('[[');
    expect(field.value).toBe('[]');
    expect(field.selectionStart).toBe(1);
    const choices = screen.getByRole('listbox', { name: 'Formula input completions' });
    expect(field).toHaveAttribute('aria-controls', choices.id);
    await user.keyboard('{ArrowUp}');
    const option = screen.getByRole('option', { name: '[Beta]', selected: true });
    expect(field).toHaveAttribute('aria-activedescendant', option.id);
    changed.mockClear();
    await user.tab();
    expect(changed.mock.calls).toEqual([['[Beta]']]);
    expect(field).toHaveFocus();
    expect(field.selectionStart).toBe(6);
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    await user.tab();
    expect(screen.getByRole('button', { name: 'Next field' })).toHaveFocus();
  });

  it('dismisses on Escape without modifying text or bubbling, and does not capture ordinary Tab', async () => {
    const { field, user, changed, forwarded } = renderEditor();
    await user.click(field);
    await user.keyboard('[[Al');
    expect(screen.getAllByRole('option')).toHaveLength(1);
    changed.mockClear();
    forwarded.mockClear();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(field.value).toBe('[Al]');
    expect(changed).not.toHaveBeenCalled();
    expect(forwarded).not.toHaveBeenCalled();
    await user.tab();
    expect(screen.getByRole('button', { name: 'Next field' })).toHaveFocus();
  });

  it('preserves shifted navigation and dismissal while matching literal brackets on shifted layouts', async () => {
    const { field, user, changed, forwarded } = renderEditor();
    await user.click(field);
    expect(fireEvent.keyDown(field, { key: '[', shiftKey: true })).toBe(false);
    expect(field.value).toBe('[]');
    expect(screen.getByRole('option', { name: '[Alpha]', selected: true })).toBeInTheDocument();
    changed.mockClear();
    forwarded.mockClear();
    for (const key of ['ArrowUp', 'ArrowDown', 'Tab', 'Enter', 'Escape', 'Backspace']) {
      expect(fireEvent.keyDown(field, { key, shiftKey: true })).toBe(true);
    }
    expect(forwarded).toHaveBeenCalledTimes(6);
    expect(changed).not.toHaveBeenCalled();
    expect(screen.getByRole('option', { name: '[Alpha]', selected: true })).toBeInTheDocument();
  });

  it('allows IME and modifiers to keep native behavior and accepts Enter only with a match', async () => {
    const { field, user, changed } = renderEditor();
    await user.click(field);
    await user.keyboard('[[');
    expect(screen.getByRole('listbox')).toBeInTheDocument();
    changed.mockClear();
    expect(fireEvent.keyDown(field, { key: 'Enter', shiftKey: true })).toBe(true);
    expect(fireEvent.keyDown(field, { key: 'Enter', ctrlKey: true })).toBe(true);
    fireEvent.compositionStart(field);
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(fireEvent.keyDown(field, { key: 'Enter', isComposing: true })).toBe(true);
    expect(changed).not.toHaveBeenCalled();
    fireEvent.compositionEnd(field);
    await user.keyboard('Be{Enter}');
    expect(field.value).toBe('[Beta]');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(fireEvent.keyDown(field, { key: 'Enter' })).toBe(true);
  });

  it('retains unrecognized text and leaves Tab native if there is no match', async () => {
    const { field, user } = renderEditor();
    await user.click(field);
    await user.keyboard('[[unknown');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    await user.tab();
    expect(field.value).toBe('[unknown]');
    expect(screen.getByRole('button', { name: 'Next field' })).toHaveFocus();
  });

  it('completes function prefixes with Arrow/Tab/Enter, keeps caret inside (), and ignores open bracket tokens', async () => {
    const { field, user, changed, forwarded } = renderEditor('', catalogFunctions);
    await user.click(field);
    await user.keyboard('sq');
    const choices = screen.getByRole('listbox', { name: 'Formula function completions' });
    expect(field).toHaveAttribute('aria-controls', choices.id);
    expect(screen.getAllByRole('option').map((item) => item.querySelector('span')?.textContent)).toEqual(['Sqrt(x)', 'Sqr()']);
    await user.keyboard('{ArrowDown}');
    expect(screen.getByRole('option', { name: 'Sqr()', selected: true })).toBeInTheDocument();
    changed.mockClear();
    await user.tab();
    expect(changed.mock.calls).toEqual([['Sqr()']]);
    expect(field).toHaveFocus();
    expect([field.selectionStart, field.selectionEnd]).toEqual([4, 4]);
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();

    await user.keyboard('mi');
    expect(screen.getByRole('option', { name: 'Min(, )', selected: true })).toBeInTheDocument();
    await user.keyboard('{Enter}');
    expect(field.value).toBe('Sqr(Min(, ))');
    expect([field.selectionStart, field.selectionEnd]).toEqual([8, 8]);
    await user.tab();
    expect(screen.getByRole('button', { name: 'About Min' })).toHaveFocus();
    await user.tab();
    expect(screen.getByRole('button', { name: 'Next field' })).toHaveFocus();

    await user.click(field);
    field.setSelectionRange(field.value.length, field.value.length);
    await user.keyboard('+[[sq');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(fireEvent.keyDown(field, { key: 'Tab' })).toBe(true);

    await user.keyboard(']]+sq');
    expect(screen.getAllByRole('option')).toHaveLength(2);
    forwarded.mockClear();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(forwarded).not.toHaveBeenCalled();

    fireEvent.compositionStart(field);
    await user.keyboard('s');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    fireEvent.compositionEnd(field);
  });

  it('shows a real-time function parameter signature hint highlighting the active argument', async () => {
    const { field, user } = renderEditor('Yval([Sample], 260)', catalogFunctions);
    await user.click(field);
    field.setSelectionRange(16, 16);
    fireEvent.select(field);
    const hint = await screen.findByRole('note', { name: 'Yval signature hint' });
    expect(hint).toHaveTextContent('Yval(Spectrum or Series, X Position / Index)');
    expect(hint.querySelector('mark')).toHaveTextContent('X Position / Index');
  });
});
