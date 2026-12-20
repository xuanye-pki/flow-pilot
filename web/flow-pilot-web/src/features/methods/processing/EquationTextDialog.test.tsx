import { useState, type Dispatch, type SetStateAction } from 'react';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { EquationTextDraft } from '../methodEditorStore';
import { EquationTextDialog } from './EquationTextDialog';
import { newProcessingStep } from './processingChains';

const { get, post } = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));
vi.mock('../../../infrastructure/http/client', () => ({ createApiClient: () => ({ GET: get, POST: post }) }));

const catalog = { data: { version: 'equation-numeric-preview/3', functions: [
  { name: 'Sqrt', category: 'Math & Trig', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 1,
    previewMaxArguments: 1, supportsOfflinePreview: true },
  { name: 'PeakX', category: 'Spectroscopy', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 7,
    previewMaxArguments: null, supportsOfflinePreview: false },
] } };
beforeEach(() => { get.mockReset(); post.mockReset(); });

function fixture(text = '2') {
  const step = newProcessingStep('Equation', []);
  step.equation = { kind: 'Formula', text, operands: [{ name: 'Alpha', shape: 'Scalar', scope: 'Sample' }] };
  const draft: EquationTextDraft = {
    chain: 'preProcessChain', step, configuration: { preProcessChain: [step], postProcessChain: [] },
    methodId: 'method', editSeq: 0, draftVersion: 1, processingRevision: null,
    originalText: text, text, visible: true,
  };
  const finish = vi.fn();
  const applied = vi.fn();
  let update!: Dispatch<SetStateAction<EquationTextDraft>>;
  let setActive!: Dispatch<SetStateAction<boolean>>;
  function Harness() {
    const [state, setState] = useState(draft);
    const [active, setVisible] = useState(true);
    update = setState;
    setActive = setVisible;
    return <EquationTextDialog draft={state} active={active} onEdit={(text) => setState({ ...state, text })} onFinish={(apply) => {
      finish(apply);
      if (apply) applied(state.text);
    }} />;
  }
  const modal = () => within(screen.getByRole('dialog', { name: /^Edit Formula separately$/ }));
  const confirm = () => within(screen.getByRole('dialog', { name: 'Discard separate Formula changes?' }));
  render(<Harness />);
  return {
    user: userEvent.setup(), finish, applied, modal, confirm,
    update: (next: SetStateAction<EquationTextDraft>) => act(() => update(next)),
    setActive: (active: boolean) => act(() => setActive(active)),
  };
}

describe('separate Formula dialog', () => {
  it('resizes the same textarea without moving its selection or applying the shadow', async () => {
    const { modal, user, finish, applied } = fixture('2+old+[Alpha]');
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    input.focus();
    input.setSelectionRange(2, 5, 'backward');
    await user.click(modal().getByRole('button', { name: 'Maximize Formula editor' }));
    expect(modal().getByRole('textbox', { name: 'Formula' })).toBe(input);
    expect([input.selectionStart, input.selectionEnd, input.selectionDirection]).toEqual([2, 5, 'backward']);
    await user.click(modal().getByRole('button', { name: 'Restore Formula editor' }));
    expect(modal().getByRole('textbox', { name: 'Formula' })).toBe(input);
    expect([input.selectionStart, input.selectionEnd, input.selectionDirection]).toEqual([2, 5, 'backward']);
    expect(input).toHaveValue('2+old+[Alpha]');
    expect(finish).not.toHaveBeenCalled();
    expect(get).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish.mock.calls).toEqual([[true]]);
    expect(applied.mock.calls).toEqual([['2+old+[Alpha]']]);
  });

  it.each(['Workbench activity', 'draft visibility'])('resets size but keeps shadow text after hiding the %s', async (source) => {
    const { modal, user, update, setActive, finish } = fixture();
    await user.type(modal().getByRole('textbox', { name: 'Formula' }), '+1');
    await user.click(modal().getByRole('button', { name: 'Maximize Formula editor' }));
    expect(modal().getByRole('button', { name: 'Restore Formula editor' })).toBeInTheDocument();
    if (source === 'Workbench activity') {
      setActive(false);
      setActive(true);
    } else {
      update((old) => ({ ...old, visible: false }));
      update((old) => ({ ...old, visible: true }));
    }
    expect(modal().getByRole('button', { name: 'Maximize Formula editor' })).toBeInTheDocument();
    expect(modal().getByRole('textbox', { name: 'Formula' })).toHaveValue('2+1');
    expect(finish).not.toHaveBeenCalled();
    expect(get).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });

  it('dismisses an open operand suggestion before showing the dirty discard confirmation', async () => {
    const { modal, confirm, user, finish } = fixture();
    const input = modal().getByRole('textbox', { name: 'Formula' });
    await user.click(input);
    await user.keyboard('[[');
    expect(modal().getByRole('option', { name: '[Alpha]' })).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(modal().queryByRole('listbox')).not.toBeInTheDocument();
    expect(finish).not.toHaveBeenCalled();
    await user.keyboard('{Escape}');
    await user.click(confirm().getByRole('button', { name: 'Keep editing' }));
    const restored = await screen.findByRole('dialog', { name: 'Edit Formula separately' });
    expect(input).toHaveValue('2[]');
    await user.click(within(restored).getByRole('button', { name: 'Cancel' }));
    await user.click(confirm().getByRole('button', { name: 'Discard' }));
    expect(finish.mock.calls).toEqual([[false]]);
  });

  it('closes an unchanged edit without confirmation and does not offer variable renames', async () => {
    const { modal, user, finish } = fixture();
    expect(modal().getByText(/Inputs: Alpha/)).toBeInTheDocument();
    expect(modal().getAllByRole('textbox')).toHaveLength(1);
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    expect(finish.mock.calls).toEqual([[false]]);
  });
});

const functions = () => within(screen.getByRole('dialog', { name: 'Equation functions' }));

describe('Function Library inside the separate Formula editor', () => {
  it('inserts only the verified template into the shadow range and only hands off on Apply', async () => {
    get.mockResolvedValueOnce(catalog);
    const { user, modal, finish, applied } = fixture('2+old+[Alpha]');
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    input.focus();
    input.setSelectionRange(2, 5);
    await user.click(modal().getByRole('button', { name: 'Functions' }));
    const search = await functions().findByRole('textbox', { name: 'Search functions' });
    await user.type(search, 'PeakX');
    expect(functions().getByRole('row', { name: 'PeakX Spectroscopy Not available' })).toBeInTheDocument();
    expect(functions().queryByRole('button', { name: 'Insert PeakX' })).not.toBeInTheDocument();
    await user.clear(search);
    await user.type(search, 'SQr');
    await user.click(functions().getByRole('button', { name: 'Insert Sqrt' }));
    await waitFor(() => expect(input).toHaveFocus());
    expect(input).toHaveValue('2+Sqrt()+[Alpha]');
    await waitFor(() => expect([input.selectionStart, input.selectionEnd]).toEqual([7, 7]));
    expect(finish).not.toHaveBeenCalled();
    expect(applied).not.toHaveBeenCalled();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish.mock.calls).toEqual([[true]]);
    expect(applied.mock.calls).toEqual([['2+Sqrt()+[Alpha]']]);
    expect(get).toHaveBeenCalledExactlyOnceWith('/api/methods/equation-functions', { signal: expect.any(AbortSignal) });
    expect(post).not.toHaveBeenCalled();
  });

  it('closes the nested library with Escape without discarding, then honors dirty Cancel', async () => {
    get.mockResolvedValueOnce(catalog);
    const { user, modal, confirm, finish, applied } = fixture();
    const input = modal().getByRole('textbox', { name: 'Formula' });
    await user.type(input, '+1');
    await user.click(modal().getByRole('button', { name: 'Maximize Formula editor' }));
    await user.click(modal().getByRole('button', { name: 'Functions' }));
    await functions().findByRole('textbox', { name: 'Search functions' });
    await user.keyboard('{Escape}');
    await screen.findByRole('dialog', { name: 'Edit Formula separately' });
    expect(screen.queryByRole('dialog', { name: 'Discard separate Formula changes?' })).not.toBeInTheDocument();
    expect(modal().getByRole('button', { name: 'Restore Formula editor' })).toBeInTheDocument();
    expect(input).toHaveValue('2+1');
    expect(finish).not.toHaveBeenCalled();
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    await user.click(confirm().getByRole('button', { name: 'Discard' }));
    expect(finish.mock.calls).toEqual([[false]]);
    expect(applied).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });

  it('aborts a hidden library, ignores the late catalog, and refuses reopening for a stale shadow', async () => {
    let resolve!: (result: typeof catalog) => void;
    get.mockReturnValueOnce(new Promise((ready) => { resolve = ready; }));
    const { user, modal, update, finish } = fixture();
    await user.click(modal().getByRole('button', { name: 'Functions' }));
    expect(functions().getByRole('status')).toHaveTextContent('Loading functions');
    const signal = get.mock.calls[0]![1].signal as AbortSignal;
    update((old) => ({ ...old, visible: false }));
    expect(signal.aborted).toBe(true);
    update((old) => ({ ...old, visible: true }));
    await act(async () => resolve(catalog));
    await screen.findByRole('dialog', { name: 'Edit Formula separately' });
    expect(screen.queryByRole('dialog', { name: 'Equation functions' })).not.toBeInTheDocument();
    expect(modal().getByRole('textbox', { name: 'Formula' })).toHaveValue('2');

    update((old) => ({ ...old, stale: true }));
    expect(modal().getByRole('button', { name: 'Functions' })).toBeDisabled();
    expect(modal().getByRole('button', { name: 'Apply to draft' })).toBeDisabled();
    expect(finish).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });
});
