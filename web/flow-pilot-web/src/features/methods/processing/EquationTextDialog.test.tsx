import { useState, type Dispatch, type SetStateAction } from 'react';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { EquationTextDraft } from '../store/methodEditorStore';
import { EquationTextDialog } from './EquationTextDialog';
import { firstEquationOperandIssue } from './equationOperandCompletion';
import { newProcessingStep } from './processingChains';

const { get, post } = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));
vi.mock('../../../infrastructure/http/client', () => ({ createApiClient: () => ({ GET: get, POST: post }) }));

const catalog = { data: { version: 'equation-numeric-preview/3', functions: [
  { name: 'Sqrt', category: 'Math & Trig', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 1,
    previewMaxArguments: 1, supportsOfflinePreview: true },
  { name: 'PeakX', category: 'Spectroscopy', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 7,
    previewMaxArguments: null, supportsOfflinePreview: false },
] } };
beforeEach(() => { get.mockReset().mockResolvedValue(catalog); post.mockReset(); });

function fixture(
  text = '2',
  sampleColumns?: readonly { id: string; title: string }[],
  options?: { methodType?: string; chain?: EquationTextDraft['chain']; preProcessChain?: ReturnType<typeof newProcessingStep>[] },
) {
  const step = newProcessingStep('Equation', []);
  step.equation = { kind: 'Formula', text, operands: [{ name: 'Alpha', shape: 'Scalar', scope: 'Sample' }] };
  const chain = options?.chain ?? 'preProcessChain';
  const configuration: EquationTextDraft['configuration'] = chain === 'postProcessChain'
    ? { preProcessChain: options?.preProcessChain ?? [], postProcessChain: [step] }
    : { preProcessChain: [...(options?.preProcessChain ?? []), step], postProcessChain: [] };
  const draft: EquationTextDraft = {
    chain, step, configuration,
    methodId: 'method', editSeq: 0, draftVersion: 1, processingRevision: null,
    name: step.name ?? '', variableName: step.parameters.variableName ?? '', originalText: text, text,
    operands: step.equation.operands, visible: true,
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
    return <EquationTextDialog draft={state} active={active} methodType={options?.methodType} sampleColumns={sampleColumns}
      onEdit={(change) => setState((current) => ({ ...current, ...change, operandIssue: undefined }))} onFinish={(apply) => {
      const operandIssue = apply ? firstEquationOperandIssue(state.operands) : undefined;
      if (operandIssue) {
        setState({ ...state, operandIssue });
        return;
      }
      finish(apply);
      if (apply) applied(state.text);
    }} />;
  }
  const modal = () => within(screen.getByRole('dialog', { name: /^Equation Studio/ }));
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
    expect(get.mock.calls.every(([url]) => url === '/api/methods/equation-functions')).toBe(true);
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
    expect(get.mock.calls.every(([url]) => url === '/api/methods/equation-functions')).toBe(true);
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
    const restored = await screen.findByRole('dialog', { name: /^Equation Studio/ });
    expect(input).toHaveValue('2[]');
    await user.click(within(restored).getByRole('button', { name: 'Cancel' }));
    await user.click(confirm().getByRole('button', { name: 'Discard' }));
    expect(finish.mock.calls).toEqual([[false]]);
  });

  it('checks staged declarations after collapse and treats input-only changes as a dirty edit', async () => {
    const { modal, confirm, user, finish, applied } = fixture('[Alpha]');
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', scalar: 2 } });
    const inputs = modal().getByRole('button', { name: 'Declared inputs (1)' });
    await user.click(inputs);
    const name = modal().getByRole('textbox', { name: 'Name · 1' });
    await user.clear(name);
    await user.type(name, 'Beta');
    await user.click(inputs);
    expect(inputs).toHaveAttribute('aria-expanded', 'false');
    expect(modal().queryByRole('textbox', { name: 'Name · 1' })).not.toBeInTheDocument();
    expect(modal().getByRole('textbox', { name: 'Formula' })).toHaveValue('[Alpha]');
    expect(post).not.toHaveBeenCalled();
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(post).toHaveBeenCalledExactlyOnceWith('/api/methods/equation-preview', {
      body: { equation: { kind: 'Formula', text: '[Alpha]', operands: [{ name: 'Beta', shape: 'Scalar', scope: 'Sample' }] }, values: [] },
      signal: expect.any(AbortSignal),
    });
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    await user.click(confirm().getByRole('button', { name: 'Discard' }));
    expect(finish.mock.calls).toEqual([[false]]);
    expect(applied).not.toHaveBeenCalled();
  });

  it('expands and focuses an invalid input on Apply without applying or dropping the name', async () => {
    const { modal, user, finish } = fixture();
    await user.click(modal().getByRole('button', { name: 'Declared inputs (1)' }));
    await user.click(modal().getByRole('button', { name: 'Add input' }));
    await user.type(modal().getByRole('textbox', { name: 'Name · 2' }), 'alpha');
    await user.click(modal().getByRole('button', { name: 'Declared inputs (2)' }));
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    const duplicate = modal().getByRole('textbox', { name: 'Name · 2' });
    expect(duplicate).toHaveFocus();
    expect(duplicate).toHaveValue('alpha');
    expect(duplicate).toHaveAccessibleDescription('Use a unique input name.');
    expect(finish).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });

  it('closes an unchanged edit without confirmation and keeps declaration editing collapsed by default', async () => {
    const { modal, user, finish } = fixture();
    expect(modal().getByRole('button', { name: 'Declared inputs (1)' })).toHaveAttribute('aria-expanded', 'false');
    expect(modal().queryByRole('textbox', { name: 'Name · 1' })).not.toBeInTheDocument();
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    expect(finish.mock.calls).toEqual([[false]]);
  });
});

const functions = () => within(screen.getByRole('region', { name: /^Function Library/ }));

describe('Function Library inside Equation Studio', () => {
  it('inserts only the verified template into the shadow range and only hands off on Apply', async () => {
    const { user, modal, finish, applied } = fixture('2+old+[Alpha]');
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    input.focus();
    input.setSelectionRange(2, 5);
    const search = await functions().findByRole('textbox', { name: 'Search functions' });
    await user.type(search, 'PeakX');
    expect(functions().getByRole('button', { name: 'PeakX' })).toBeEnabled();
    await user.clear(search);
    await user.type(search, 'SQr');
    await user.click(functions().getByRole('button', { name: 'Sqrt' }));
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

  it('keeps staged text and size on Escape then Keep editing while browsing the inline catalog', async () => {
    const { user, modal, confirm, finish, applied } = fixture();
    const input = modal().getByRole('textbox', { name: 'Formula' });
    await user.type(input, '+1');
    await user.click(modal().getByRole('button', { name: 'Maximize Formula editor' }));
    const search = await functions().findByRole('textbox', { name: 'Search functions' });
    await user.type(search, 'Sq');
    await user.keyboard('{Escape}');
    await user.click(confirm().getByRole('button', { name: 'Keep editing' }));
    await screen.findByRole('dialog', { name: /^Equation Studio/ });
    expect(modal().getByRole('button', { name: 'Restore Formula editor' })).toBeInTheDocument();
    expect(input).toHaveValue('2+1');
    expect(finish).not.toHaveBeenCalled();
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    await user.click(confirm().getByRole('button', { name: 'Discard' }));
    expect(finish.mock.calls).toEqual([[false]]);
    expect(applied).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });

  it('aborts a hidden catalog, ignores the late response, and refuses insertion for a stale shadow', async () => {
    let resolve!: (result: typeof catalog) => void;
    get.mockReturnValueOnce(new Promise((ready) => { resolve = ready; })).mockResolvedValueOnce({
      data: { ...catalog.data, functions: catalog.data.functions.filter(({ name }) => name === 'Sqrt') },
    });
    const { modal, update, finish } = fixture();
    expect(functions().getByRole('status')).toHaveTextContent('Loading functions');
    const signal = get.mock.calls[0]![1].signal as AbortSignal;
    update((old) => ({ ...old, visible: false }));
    expect(signal.aborted).toBe(true);
    update((old) => ({ ...old, visible: true }));
    await act(async () => resolve(catalog));
    expect(await functions().findByRole('button', { name: 'Sqrt' })).toBeInTheDocument();
    expect(functions().queryByRole('button', { name: 'PeakX' })).not.toBeInTheDocument();
    expect(modal().getByRole('textbox', { name: 'Formula' })).toHaveValue('2');

    update((old) => ({ ...old, stale: true }));
    expect(functions().getByRole('button', { name: 'Sqrt' })).toBeDisabled();
    expect(modal().getByRole('button', { name: 'Apply to draft' })).toBeDisabled();
    expect(finish).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });

  it('completes function prefixes from the single loaded catalog, keeps Escape local, and applies once', async () => {
    const { user, modal, finish, applied } = fixture('');
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    await functions().findByRole('button', { name: 'Sqrt' });
    await user.click(input);
    await user.keyboard('sq');
    expect(modal().getByRole('option', { name: 'Sqrt()', selected: true })).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(modal().queryByRole('listbox')).not.toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: /^Equation Studio/ })).toBeVisible();
    await user.keyboard('{Backspace}q');
    await user.tab();
    expect(input).toHaveValue('Sqrt()');
    expect([input.selectionStart, input.selectionEnd]).toEqual([5, 5]);
    expect(finish).not.toHaveBeenCalled();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish.mock.calls).toEqual([[true]]);
    expect(applied.mock.calls).toEqual([['Sqrt()']]);
    expect(get).toHaveBeenCalledExactlyOnceWith('/api/methods/equation-functions', { signal: expect.any(AbortSignal) });
    expect(post).not.toHaveBeenCalled();
  });

  it('edits Column and Conditional settings in the Studio right pane and tracks dirty state', async () => {
    const { user, modal, finish } = fixture('2');
    const output = within(modal().getByRole('region', { name: 'Output and results' }));
    const colName = output.getByRole('textbox', { name: /Column name/ });
    await user.clear(colName);
    await user.type(colName, 'Purity');
    await user.click(output.getByRole('button', { name: 'Set text color Teal' }));
    expect(modal().getByText('Unapplied Studio changes')).toBeVisible();

    await user.click(output.getByRole('button', { name: 'Conditional' }));
    await user.click(output.getByRole('combobox', { name: 'Operator' }));
    await user.click(screen.getByRole('option', { name: 'Between' }));
    expect(output.getByRole('combobox', { name: 'Value 2' })).toBeVisible();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish.mock.calls).toEqual([[true]]);
  });
});

describe('Equation Studio panels', () => {
  it('keeps one center editor while both rails can be hidden, shown, and searched', async () => {
    const { user, modal, finish } = fixture();
    const editor = modal().getByRole('textbox', { name: 'Formula' });
    expect(screen.getByRole('dialog', { name: 'Equation Studio · Equation' })).toBeVisible();
    expect(modal().getByRole('textbox', { name: 'Equation name' })).toHaveValue('Equation');
    expect(modal().getByRole('region', { name: 'Variables' })).toBeVisible();
    expect(modal().getByRole('region', { name: 'Output and results' })).toBeVisible();
    await user.type(modal().getByRole('textbox', { name: 'Search variables' }), 'nothing');
    expect(modal().queryByRole('button', { name: 'Insert [Alpha]' })).not.toBeInTheDocument();
    await user.click(modal().getByRole('button', { name: 'Hide Variables panel' }));
    expect(modal().queryByRole('region', { name: 'Variables' })).not.toBeInTheDocument();
    await user.click(modal().getByRole('button', { name: 'Hide Output & Results panel' }));
    expect(modal().queryByRole('region', { name: 'Output and results' })).not.toBeInTheDocument();
    expect(modal().getByRole('textbox', { name: 'Formula' })).toBe(editor);
    await user.click(modal().getByRole('button', { name: 'Show Variables panel' }));
    expect(modal().getByRole('textbox', { name: 'Search variables' })).toHaveValue('nothing');
    await user.click(modal().getByRole('button', { name: 'Show Output & Results panel' }));
    expect(modal().getByRole('region', { name: 'Output and results' })).toBeVisible();
    expect(finish).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });

  it('separates searchable real method fields from insertable declarations and unavailable sources', async () => {
    const { modal, user, update, finish } = fixture('2', [{ id: 'c1', title: 'Dose' }, { id: 'c2', title: 'Notes' }]);
    const previous = newProcessingStep('Equation', []);
    update((current) => ({ ...current, configuration: { ...current.configuration,
      preProcessChain: [{ ...previous, name: 'Earlier reduction' }, current.step] } }));
    const scope = modal();
    const source = within(scope.getByRole('region', { name: 'Method sample columns' }));
    expect(source.getByRole('button', { name: 'Dose' })).toBeDisabled();
    expect(source.getByText('These sample-table fields are not bound to this Formula.')).toBeVisible();
    const earlier = within(scope.getByRole('region', { name: 'Earlier steps' }));
    expect(earlier.getByRole('button', { name: 'Earlier reduction' })).toBeDisabled();
    expect(scope.getByRole('button', { name: 'Insert [Alpha]' })).toBeEnabled();
    expect(scope.getByRole('region', { name: 'Managed spectra' })).toHaveTextContent('No managed spectrum binding is connected.');
    expect(scope.getByRole('region', { name: 'Favorites' })).toHaveTextContent('Personal Equation favorites are not connected.');
    await user.type(scope.getByRole('textbox', { name: 'Search variables' }), 'Dose');
    expect(source.getByRole('button', { name: 'Dose' })).toBeDisabled();
    expect(source.queryByRole('button', { name: 'Notes' })).not.toBeInTheDocument();
    expect(scope.queryByRole('button', { name: 'Insert [Alpha]' })).not.toBeInTheDocument();
    expect(scope.getByRole('textbox', { name: 'Formula' })).toHaveValue('2');
    expect(finish).not.toHaveBeenCalled();
  });

  it('inserts a real declaration at the Formula selection without changing untouched CRLF', async () => {
    const { user, modal, applied } = fixture('2+\r\nold');
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    input.focus();
    input.setSelectionRange(3, 6);
    await user.click(modal().getByRole('button', { name: 'Insert [Alpha]' }));
    expect(input).toHaveFocus();
    expect(input).toHaveValue('2+\n[Alpha]');
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(applied).toHaveBeenCalledExactlyOnceWith('2+\r\n[Alpha]');
  });

  it('uses the ASCII operator at the actual current selection without making a separate Apply', async () => {
    const { user, modal, applied } = fixture('2+3');
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    input.focus();
    input.setSelectionRange(1, 2);
    await user.click(modal().getByRole('button', { name: 'Multiply' }));
    expect(input).toHaveFocus();
    expect(input).toHaveValue('2*3');
    expect(applied).not.toHaveBeenCalled();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(applied).toHaveBeenCalledExactlyOnceWith('2*3');
  });

  it.each([
    ['Scan', 'preProcessChain', 'Processing'],
    ['WavelengthProgram', 'preProcessChain', 'Processing'],
    ['ThermalDenaturation', 'preProcessChain', 'Processing'],
    ['WavelengthQuant', 'postProcessChain', 'Processing'],
    ['ScanningQuant', 'preProcessChain', 'Pre-Processing'],
    ['ScanningQuant', 'postProcessChain', 'Post-Processing'],
    ['TimeDrive', 'preProcessChain', 'Processing'],
    ['TimeDrive', 'postProcessChain', 'Post-Processing'],
  ] as const)('displays the %s %s header chip as %s', (methodType, chain, label) => {
    const { modal } = fixture('2', undefined, { methodType, chain });
    expect(modal().getByText(label)).toBeInTheDocument();
  });

  it('lists preProcessChain steps under Earlier steps for a postProcessChain Equation', () => {
    const preStep = { ...newProcessingStep('Smooth', []), name: 'Baseline smooth' };
    const { modal } = fixture('2', undefined, {
      methodType: 'ScanningQuant', chain: 'postProcessChain', preProcessChain: [preStep],
    });
    const earlier = within(modal().getByRole('region', { name: 'Earlier steps' }));
    expect(earlier.getByRole('button', { name: 'Smooth' })).toBeDisabled();
  });
});

describe('explicit offline Formula check in the shadow editor', () => {
  it.each([
    { text: '2+@', at: 2, length: 1 },
    { text: '2^', at: 2, length: 0 },
  ])('refuses Apply for a checked syntax error and selects its exact range ($text)', async ({ text, at, length }) => {
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'Pending', diagnostic: {
      code: 'UnexpectedToken', message: 'Unexpected formula character.', start: at, length,
    } } });
    const { user, modal, finish, applied } = fixture(text);
    const formula = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(await modal().findByText('Unexpected formula character.')).toBeVisible();
    const output = within(modal().getByRole('region', { name: 'Output and results' }));
    expect(output.getByText(/Target table:/i)).toHaveTextContent('Not inferred');
    expect(output.queryByText('Pending')).not.toBeInTheDocument();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish).not.toHaveBeenCalled();
    expect(formula).toHaveValue(text);
    expect(formula).toHaveFocus();
    expect([formula.selectionStart, formula.selectionEnd]).toEqual([at, at + length]);
    expect(modal().getByText('Fix this syntax error before applying.')).toBeVisible();
    expect(formula).toBeInvalid();
    expect(formula).toHaveAccessibleDescription('Fix this syntax error before applying. Unexpected formula character.');

    await user.clear(formula);
    await user.type(formula, '2+1');
    expect(modal().queryByText('Fix this syntax error before applying.')).not.toBeInTheDocument();
    expect(formula).toBeValid();
    expect(formula).not.toHaveAttribute('aria-describedby');
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish.mock.calls).toEqual([[true]]);
    expect(applied.mock.calls).toEqual([['2+1']]);
    expect(post).toHaveBeenCalledOnce(); // A new Check is not mandatory.
  });

  it('does not forget an existing syntax refusal after metadata-only edits', async () => {
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'Pending', diagnostic: {
      code: 'UnexpectedToken', message: 'Unexpected formula character.', start: 2, length: 1,
    } } });
    const { user, modal, update, applied } = fixture('2+@');
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    await modal().findByText('Unexpected formula character.');
    update((current) => ({ ...current, name: 'New label', variableName: 'NewAlias' }));
    expect(modal().getByRole('textbox', { name: 'Formula' })).toBeInvalid();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(applied).not.toHaveBeenCalled();
    expect(modal().getByRole('textbox', { name: 'Formula' })).toHaveFocus();
    expect(post).toHaveBeenCalledOnce();
  });

  it('keeps the proven syntax refusal for the same shadow through retry failure and Keep Editing', async () => {
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'Pending', diagnostic: {
      code: 'UnexpectedToken', message: 'Unexpected formula character.', start: 2, length: 1,
    } } }).mockRejectedValueOnce(new Error('Check offline.'));
    const { user, modal, confirm, finish, update } = fixture();
    update((current) => ({ ...current, text: '2+@' }));
    const formula = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    await modal().findByText('Unexpected formula character.');
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(await modal().findByText('Check offline.')).toBeVisible();
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    await user.click(confirm().getByRole('button', { name: 'Keep editing' }));
    await screen.findByRole('dialog', { name: /^Equation Studio/ });
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish).not.toHaveBeenCalled();
    expect(formula).toHaveFocus();
    expect([formula.selectionStart, formula.selectionEnd]).toEqual([2, 3]);
    expect(post).toHaveBeenCalledTimes(2);
  });

  it('aborts a retry when the editor asks to discard and keeps the same proven syntax error after Keep editing', async () => {
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'Pending', diagnostic: {
      code: 'UnexpectedToken', message: 'Unexpected formula character.', start: 2, length: 1,
    } } }).mockReturnValueOnce(new Promise(() => {}));
    const { user, modal, confirm, finish, update } = fixture();
    update((current) => ({ ...current, text: '2+@' }));
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    await modal().findByText('Unexpected formula character.');
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(modal().getByRole('button', { name: 'Checking Formula…' })).toBeDisabled();
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    expect(post.mock.calls[1]![1].signal.aborted).toBe(true);
    await user.click(confirm().getByRole('button', { name: 'Keep editing' }));
    await screen.findByRole('dialog', { name: /^Equation Studio/ });
    expect(modal().getByRole('button', { name: 'Check Formula' })).toBeEnabled();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish).not.toHaveBeenCalled();
  });

  it('does not require a second Check after an unavailable first request', async () => {
    post.mockRejectedValueOnce(new Error('Check offline.'));
    const { user, modal, applied } = fixture('2+3');
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(await modal().findByText('Check offline.')).toBeVisible();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(applied.mock.calls).toEqual([['2+3']]);
    expect(post).toHaveBeenCalledOnce();
  });

  it.each([
    { text: '[Alpha]', state: 'Pending', code: 'UnboundOperand', start: 0, length: 7 },
    { text: 'Mean("Saved Trace")', state: 'Unsupported', code: 'SyntaxUnavailable', start: 5, length: 1 },
    { text: '1/0', state: 'Invalid', code: 'DivisionByZero', start: 1, length: 1 },
    { text: '2 + \uFEFF3', state: 'Invalid', code: 'UnexpectedToken', start: 4, length: 1 },
    { text: '_alpha', state: 'Invalid', code: 'UnexpectedToken', start: 0, length: 1 },
  ])('does not turn a limited Check result ($code in $text) into an Apply requirement', async ({ text, state, code, start, length }) => {
    post.mockResolvedValueOnce({ data: { state, target: 'Pending', diagnostic: { code, message: 'Limited Check.', start, length } } });
    const { user, modal, finish, applied } = fixture(text);
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(await modal().findByText('Limited Check.')).toBeVisible();
    expect(modal().queryByText('Fix this syntax error before applying.')).not.toBeInTheDocument();
    expect(modal().getByRole('textbox', { name: 'Formula' })).toBeValid();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish.mock.calls).toEqual([[true]]);
    expect(applied.mock.calls).toEqual([[text]]);
    expect(post).toHaveBeenCalledOnce();
  });

  it('sends the exact shadow and declarations without values only when asked and locates UTF-16 text without applying', async () => {
    const text = '  [🔬] + @';
    const at = text.indexOf('@');
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'Pending', diagnostic: {
      code: 'UnexpectedToken', message: 'Unexpected formula character.', start: at, length: 1,
    } } });
    const { user, modal, update, finish, confirm, applied } = fixture();
    update((current) => ({ ...current, text }));
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    expect(input).toHaveValue(text);
    expect(post).not.toHaveBeenCalled();
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(await modal().findByText('Unexpected formula character.')).toBeVisible();
    expect(post).toHaveBeenCalledExactlyOnceWith('/api/methods/equation-preview', {
      body: { equation: { kind: 'Formula', text, operands: [{ name: 'Alpha', shape: 'Scalar', scope: 'Sample' }] }, values: [] },
      signal: expect.any(AbortSignal),
    });
    await user.click(modal().getByRole('button', { name: 'Go to formula' }));
    expect(input).toHaveFocus();
    expect([input.selectionStart, input.selectionEnd]).toEqual([at, at + 1]);
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    await user.click(confirm().getByRole('button', { name: 'Discard' }));
    expect(finish.mock.calls).toEqual([[false]]);
    expect(applied).not.toHaveBeenCalled();
  });

  it('does not request for blank text or expose a numeric result or claim comprehensive validity', async () => {
    const { user, modal, update, finish, applied } = fixture('  ');
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(await modal().findByText('Enter a formula to check.')).toBeVisible();
    expect(input).toHaveFocus();
    expect(post).not.toHaveBeenCalled();

    update((current) => ({ ...current, text: '[Alpha] + 1' }));
    await waitFor(() => expect(modal().queryByText('Enter a formula to check.')).not.toBeInTheDocument());
    post.mockResolvedValueOnce({ data: { state: 'Pending', target: 'Pending', diagnostic: {
      code: 'UnboundOperand', message: 'Supply a local preview input for [Alpha].', start: 0, length: 7,
    } } });
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(await modal().findByText('Supply a local preview input for [Alpha].')).toBeVisible();
    expect(modal().getByText(/Check incomplete/u)).toBeVisible();

    update((current) => ({ ...current, text: '900000 + 38' }));
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', scalar: 900038 } });
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(await modal().findByText(/No diagnostic reported/u)).toBeVisible();
    expect(modal().queryByText('900038')).not.toBeInTheDocument();
    expect(modal().queryByText(/Syntax valid/u)).not.toBeInTheDocument();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish.mock.calls).toEqual([[true]]);
    expect(applied.mock.calls).toEqual([['900000 + 38']]);
    expect(post).toHaveBeenCalledTimes(2);
  });

  it.each(['text A–B–A', 'input A–B–A', 'document visibility A–B–A', 'document source A–B–A'])('aborts and never restores a delayed check across %s', async (change) => {
    let resolve!: (result: { data: unknown }) => void;
    post.mockReturnValueOnce(new Promise((ready) => { resolve = ready; }));
    const { user, modal, update, setActive, finish } = fixture('2^');
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    const signal = post.mock.calls[0]![1].signal as AbortSignal;
    if (change === 'text A–B–A') {
      update((current) => ({ ...current, text: '2^3' }));
      update((current) => ({ ...current, text: '2^' }));
    } else if (change === 'input A–B–A') {
      update((current) => ({ ...current, operands: [{ name: 'Beta', shape: 'Scalar', scope: 'Sample' }] }));
      update((current) => ({ ...current, operands: [{ name: 'Alpha', shape: 'Scalar', scope: 'Sample' }] }));
    } else if (change === 'document visibility A–B–A') {
      setActive(false);
      setActive(true);
    } else {
      update((current) => ({ ...current, methodId: 'other' }));
      update((current) => ({ ...current, methodId: 'method' }));
    }
    expect(signal.aborted).toBe(true);
    await act(async () => resolve({ data: { state: 'Invalid', target: 'Pending', diagnostic: {
      code: 'UnexpectedToken', message: 'A result from the old draft.', start: 2, length: 0,
    } } }));
    expect(modal().queryByText('A result from the old draft.')).not.toBeInTheDocument();
    expect(modal().queryByRole('button', { name: 'Go to formula' })).not.toBeInTheDocument();
    expect(modal().getByRole('button', { name: 'Check Formula' })).toBeEnabled();
    expect(finish).not.toHaveBeenCalled();
    expect(post).toHaveBeenCalledOnce();
    await user.click(modal().getByRole('button', { name: 'Apply to draft' }));
    expect(finish.mock.calls).toEqual([[true]]);
  });

  it.each([
    { raw: '1+\r\n@', start: 4, length: 1, selected: '@', dom: [3, 4] },
    { raw: '1+\r@', start: 3, length: 1, selected: '@', dom: [3, 4] },
    { raw: '[\r\n ]', start: 0, length: 5, selected: '[\n ]', dom: [0, 4] },
  ])('locates a saved Windows-line-ending span at the DOM position, preserving the exact wire ($raw)', async (
    { raw, start, length, selected, dom },
  ) => {
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'Pending', diagnostic: {
      code: 'UnexpectedToken', message: 'Formula diagnostic.', start, length,
    } } });
    const { user, modal } = fixture(raw);
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    expect(input).toHaveValue(raw.replace(/\r\n?/gu, '\n'));
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    expect(post.mock.calls[0]![1].body.equation.text).toBe(raw);
    const locate = await modal().findByRole('button', { name: 'Go to formula' });
    locate.focus();
    await user.keyboard('{Enter}');
    expect(input).toHaveFocus();
    expect([input.selectionStart, input.selectionEnd]).toEqual(dom);
    expect(input.value.slice(input.selectionStart, input.selectionEnd)).toBe(selected);
  });

  it('shows a check request error and allows retry without mutating the shadow', async () => {
    post.mockRejectedValueOnce(new Error('The check timed out.')).mockResolvedValueOnce({
      data: { state: 'Ready', target: 'SampleCustom', scalar: 2 },
    });
    const { user, modal, finish } = fixture();
    const check = modal().getByRole('button', { name: 'Check Formula' });
    await user.click(check);
    expect(await modal().findByText('The check timed out.')).toBeVisible();
    expect(check).toBeEnabled();
    await user.click(check);
    expect(await modal().findByText(/No diagnostic reported/u)).toBeVisible();
    expect(modal().getByRole('textbox', { name: 'Formula' })).toHaveValue('2');
    expect(finish).not.toHaveBeenCalled();
  });

  it('restores the real end position for a zero-length EOF diagnostic', async () => {
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'Pending', diagnostic: {
      code: 'UnexpectedToken', message: 'Unexpected formula character.', start: 2, length: 0,
    } } });
    const { user, modal } = fixture('2^');
    const input = modal().getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    await user.click(modal().getByRole('button', { name: 'Check Formula' }));
    await user.click(await modal().findByRole('button', { name: 'Go to formula' }));
    expect(input).toHaveFocus();
    expect([input.selectionStart, input.selectionEnd]).toEqual([2, 2]);
  });
});
