import vectors from '../../../../../../tests/fixtures/equation-preview-vectors.json';
import { Activity, useRef, useState } from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { EquationFormulaFields } from './EquationFormulaFields';
import { EquationSpectrumPreview } from './EquationSpectrumPreview';
import { ProcessingChainSection } from './ProcessingChainSection';
import { newProcessingStep, type ProcessingConfiguration } from './processingChains';

const { post, get } = vi.hoisted(() => ({ post: vi.fn(), get: vi.fn() }));
vi.mock('../../../infrastructure/http/client', () => ({ createApiClient: () => ({ POST: post, GET: get }) }));

const legacy = newProcessingStep('Equation', []);

function editor(onChange = vi.fn()) {
  function Harness() {
    const [state, setState] = useState<ProcessingConfiguration>({ preProcessChain: [legacy], postProcessChain: [] });
    return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
      value={state} onChange={(value) => { setState(value); onChange(value); }} fieldErrors={{}} />;
  }
  return render(<Harness />);
}

beforeEach(() => { post.mockReset(); get.mockReset(); });

describe('Method Equation offline authoring', () => {
  it('stores only explicit typed declarations; changing shape cannot reuse the old preview number', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    editor(onChange);
    expect(onChange).not.toHaveBeenCalled();
    fireEvent.change(screen.getByRole('textbox', { name: 'Formula' }), { target: { value: ' [A] * 2 ' } });
    await user.click(screen.getByRole('button', { name: 'Add input' }));
    await user.type(screen.getByRole('textbox', { name: 'Name · 1' }), 'A');
    await user.type(screen.getByRole('textbox', { name: 'Preview value: A' }), '6.25');

    const expected = { kind: 'Formula', text: ' [A] * 2 ', operands: [{ name: 'A', shape: 'Scalar', scope: 'Sample' }] };
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].equation).toEqual(expected);
    expect(JSON.stringify(onChange.mock.lastCall)).not.toContain('6.25');

    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', scalar: 12.5 } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(await screen.findByText('12.5')).toBeInTheDocument();
    expect(post).toHaveBeenLastCalledWith('/api/methods/equation-preview', {
      body: { equation: expected, values: [{ name: 'A', scalar: 6.25, rows: null }] },
    });

    await user.click(screen.getByRole('combobox', { name: 'Shape · 1' }));
    await user.click(screen.getByRole('option', { name: 'Numeric series' }));
    expect(screen.queryByText('12.5')).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Preview value: A' })).toHaveValue('');
    fireEvent.change(screen.getByRole('textbox', { name: 'Preview value: A' }), { target: { value: 'S1,2\nS2,' } });
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'Sample', rows: [
      { sampleId: 'S1', value: 4 }, { sampleId: 'S2', value: null, diagnostic: {
        code: 'MissingNumericValue', message: 'No value supplied.', start: 1, length: 3,
      } },
    ] } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(await screen.findByRole('table', { name: 'Offline Equation rows' })).toHaveTextContent('S2— · Missing');
    expect(post).toHaveBeenLastCalledWith('/api/methods/equation-preview', {
      body: { equation: { ...expected, operands: [{ ...expected.operands[0], shape: 'NumericSeries' }] },
        values: [{ name: 'A', scalar: null, rows: [{ sampleId: 'S1', value: 2 }, { sampleId: 'S2', value: null }] }] },
    });
  });

  it('selects the exact server diagnostic span and does not keep stale response after a local edit', async () => {
    const user = userEvent.setup();
    editor();
    const formula = screen.getByRole('textbox', { name: 'Formula' }) as HTMLTextAreaElement;
    fireEvent.change(formula, { target: { value: '  Yval([A], 260)' } });
    let resolve: (value: object) => void = () => {};
    post.mockReturnValueOnce(new Promise((settle) => { resolve = settle; }));
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    fireEvent.change(formula, { target: { value: '1 + 2' } });
    const failure = { data: { state: 'Unsupported', target: 'Pending', diagnostic: {
      message: 'Unavailable in numeric preview', code: 'FunctionUnavailable', start: 2, length: 4,
    } } };
    resolve(failure);
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Go to formula' })).not.toBeInTheDocument());
    fireEvent.change(formula, { target: { value: '  Yval([A], 260)' } });
    post.mockResolvedValueOnce(failure);
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    await user.click(await screen.findByRole('button', { name: 'Go to formula' }));
    expect(formula).toHaveFocus();
    expect([formula.selectionStart, formula.selectionEnd]).toEqual([2, 6]);
  });

  it('locates a bad row while a missing row does not claim a numeric error', async () => {
    const user = userEvent.setup();
    editor();
    const formula = screen.getByRole('textbox', { name: 'Formula' }) as HTMLTextAreaElement;
    fireEvent.change(formula, { target: { value: '  Sqrt([A])' } });
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'Sample', rows: [
      { sampleId: 'S1', value: null, diagnostic: { code: 'InvalidNumericDomain', message: 'Sqrt is undefined for this input.', start: 2, length: 4 } },
      { sampleId: 'S2', value: null, diagnostic: { code: 'MissingNumericValue', message: 'No value was supplied.', start: 7, length: 3 } },
      { sampleId: 'S3', value: 2 },
    ] } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(await screen.findByText('Sqrt is undefined for this input.')).toBeInTheDocument();
    expect(screen.getByText('· Missing')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Go to S2 formula issue' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Go to S1 formula issue' }));
    expect(formula).toHaveFocus();
    expect([formula.selectionStart, formula.selectionEnd]).toEqual([2, 6]);
  });

  it('keeps signed preview operands and literal labels intact through serialization', async () => {
    const user = userEvent.setup();
    editor();
    const name = 'Y "SIGNED_ZERO"';
    const sampleId = 'row "-0.0"';
    const text = `Atan2([${name}], -1)`;
    fireEvent.change(screen.getByRole('textbox', { name: 'Formula' }), { target: { value: text } });
    await user.click(screen.getByRole('button', { name: 'Add input' }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Name · 1' }), { target: { value: name } });
    await user.click(screen.getByRole('combobox', { name: 'Shape · 1' }));
    await user.click(screen.getByRole('option', { name: 'Numeric series' }));
    fireEvent.change(screen.getByRole('textbox', { name: `Preview value: ${name}` }),
      { target: { value: `${sampleId},-0\npos,0` } });
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'Sample', rows: [
      { sampleId, value: -Math.PI }, { sampleId: 'pos', value: Math.PI },
    ] } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(await screen.findByText(String(-Math.PI))).toBeInTheDocument();
    const request = post.mock.lastCall?.[1];
    const wire = request.bodySerializer(request.body);
    expect(wire).toContain('"value":-0.0');
    const actual = JSON.parse(wire);
    expect(actual.equation.text).toBe(text);
    expect(actual.equation.operands[0].name).toBe(name);
    expect(actual.values[0].rows[0].sampleId).toBe(sampleId);
    expect(Object.is(actual.values[0].rows[0].value, -0)).toBe(true);
    expect(Object.is(actual.values[0].rows[1].value, 0)).toBe(true);
  });

  it('distinguishes a missing Index selection from undefined regression and locates the source', async () => {
    const user = userEvent.setup();
    editor();
    const formula = screen.getByRole('textbox', { name: 'Formula' }) as HTMLTextAreaElement;
    fireEvent.change(formula, { target: { value: '  Index([A],2)' } });
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'SampleCustom', diagnostic: {
      code: 'MissingNumericValue', message: 'The selected value is missing.', start: 8, length: 3,
    } } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    const missing = await screen.findByRole('alert');
    expect(missing).toHaveClass('MuiAlert-colorInfo');
    await user.click(screen.getByRole('button', { name: 'Go to formula' }));
    expect(formula).toHaveFocus();
    expect([formula.selectionStart, formula.selectionEnd]).toEqual([8, 11]);

    fireEvent.change(formula, { target: { value: '  Gradient([X],[Y])' } });
    post.mockResolvedValueOnce({ data: { state: 'Invalid', target: 'SampleCustom', diagnostic: {
      code: 'UndefinedGradient', message: 'The x input has no variation.', start: 2, length: 8,
    } } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    const invalid = await screen.findByRole('alert');
    expect(invalid).toHaveClass('MuiAlert-colorError');
    await user.click(screen.getByRole('button', { name: 'Go to formula' }));
    expect(formula).toHaveFocus();
    expect([formula.selectionStart, formula.selectionEnd]).toEqual([2, 10]);
  });

  it('lists the pinned catalogue without enabling an unsupported function', async () => {
    const user = userEvent.setup();
    get.mockResolvedValueOnce({ data: { version: 'equation-numeric-preview/4', functions: [
      { name: 'Mean', category: 'Statistics', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 3, previewMaxArguments: 1, supportsOfflinePreview: true },
      { name: 'Atan2', category: 'Math & Trig', spectrumUvMinArguments: 2, spectrumUvMaxArguments: 2, previewMaxArguments: 2, supportsOfflinePreview: true },
      { name: 'Index', category: 'Spectroscopy', spectrumUvMinArguments: 2, spectrumUvMaxArguments: 2, previewMaxArguments: 2,
        supportsOfflinePreview: true, previewSignature: 'Numeric series, unitless scalar position' },
      { name: 'Yval', category: 'Spectroscopy', spectrumUvMinArguments: 2, spectrumUvMaxArguments: 2, previewMaxArguments: 2,
        supportsOfflinePreview: true, previewSignature: 'Numeric series, unitless scalar position' },
      { name: 'PeakX', category: 'Spectroscopy', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 7, previewMaxArguments: null, supportsOfflinePreview: false },
    ] } });
    editor();
    await user.click(screen.getByRole('button', { name: 'Functions' }));
    expect(await screen.findByRole('row', { name: 'Mean Statistics 1 arguments Insert' })).toBeInTheDocument();
    expect(screen.getByRole('row', { name: 'Yval Spectroscopy Numeric series, unitless scalar position Insert' })).toBeInTheDocument();
    expect(screen.getByRole('row', { name: 'PeakX Spectroscopy CSV / draft only Insert' })).toBeInTheDocument();
    expect(screen.getByRole('row', { name: 'Index Spectroscopy Numeric series, unitless scalar position Insert' })).toBeInTheDocument();
    expect(screen.getByText('Trigonometric angles are in radians. Atan2 takes y, then x.')).toBeInTheDocument();
    expect(get).toHaveBeenCalledWith('/api/methods/equation-functions', { signal: expect.any(AbortSignal) });
  });
});

describe('Method Equation function selection', () => {
  const catalogue = { data: { version: 'equation-numeric-preview/3', functions: [
    { name: 'Sqrt', category: 'Math & Trig', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 1, previewMaxArguments: 1, supportsOfflinePreview: true },
    { name: 'Mean', category: 'Statistics', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 3, previewMaxArguments: 1, supportsOfflinePreview: true },
    { name: 'PeakX', category: 'Spectroscopy', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 7, previewMaxArguments: null, supportsOfflinePreview: false },
  ] } };
  const row = () => screen.getByRole('dialog', { name: 'Equation functions' });
  const findSearch = () => within(row()).findByRole('textbox', { name: 'Search functions' });
  const open = async (user: ReturnType<typeof userEvent.setup>) => {
    await user.click(screen.getByRole('button', { name: 'Functions' }));
    return findSearch();
  };
  const formula = { kind: 'Formula', text: '2+old+[A]', operands: [] };

  it('filters by category/name and edits the captured selection exactly once without preview or save', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    get.mockResolvedValueOnce(catalogue);
    const view = render(<EquationFormulaFields formula={formula} onChange={(next) => {
      onChange(next);
      view.rerender(<EquationFormulaFields formula={next} onChange={onChange} />);
    }} />);
    const input = screen.getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    await user.click(input);
    input.setSelectionRange(2, 5);
    const search = await open(user);
    await user.click(within(row()).getByRole('combobox', { name: 'Category' }));
    await user.click(screen.getByRole('option', { name: 'Statistics' }));
    expect(within(row()).getByRole('row', { name: 'Mean Statistics 1 arguments Insert' })).toBeInTheDocument();
    expect(within(row()).getByRole('button', { name: 'Insert Mean' })).toBeEnabled();
    await user.click(within(row()).getByRole('combobox', { name: 'Category' }));
    await user.click(screen.getByRole('option', { name: 'All categories' }));
    await user.type(search, 'SQr');
    const insert = within(row()).getByRole('button', { name: 'Insert Sqrt' });
    await user.click(insert);
    await waitFor(() => expect(input).toHaveFocus());
    expect(input).toHaveValue('2+Sqrt()+[A]');
    expect([input.selectionStart, input.selectionEnd]).toEqual([7, 7]);
    expect(onChange.mock.calls).toEqual([[{ ...formula, text: '2+Sqrt()+[A]' }]]);
    expect(post).not.toHaveBeenCalled();
  });

  it('keeps an unsupported row searchable and preserves text and selection on Escape', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    get.mockResolvedValueOnce(catalogue);
    render(<EquationFormulaFields formula={formula} onChange={onChange} />);
    const input = screen.getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    await user.click(input);
    input.setSelectionRange(2, 5);
    const search = await open(user);
    await user.type(search, 'PeakX');
    expect(within(row()).getByRole('row', { name: 'PeakX Spectroscopy CSV / draft only Insert' })).toBeInTheDocument();
    expect(within(row()).getByRole('button', { name: 'Insert PeakX' })).toBeEnabled();
    await user.type(search, 'None');
    expect(within(row()).getByRole('status')).toHaveTextContent('No matching functions.');
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(input).toHaveValue(formula.text);
    expect([input.selectionStart, input.selectionEnd]).toEqual([2,5]);
    expect(onChange).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });

  it('invalidates an open context through A→B→A and on Workbench hide, and never inserts in CSV mode', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    get.mockResolvedValueOnce(catalogue);
    const content = (current: typeof formula, mode: 'visible' | 'hidden' = 'visible') => <Activity mode={mode}>
      <EquationFormulaFields formula={current} onChange={onChange} />
    </Activity>;
    const view = render(content(formula));
    await open(user);
    view.rerender(content({ ...formula, text: 'new source' }));
    view.rerender(content(formula));
    expect(within(row()).getByRole('button', { name: 'Insert Sqrt' })).toBeDisabled();
    view.rerender(content(formula, 'hidden'));
    view.rerender(content(formula));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Preview a CSV spectrum' }));
    await open(user);
    expect(within(row()).getByRole('row', { name: /Sqrt Math/ })).toBeInTheDocument();
    expect(within(row()).queryByRole('button', { name: 'Insert Sqrt' })).not.toBeInTheDocument();
    expect(within(row()).getByText(/Index \(one-based stored point position\)/u)).toBeVisible();
    expect(onChange).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });

  it('offers retry after a failed load and refuses insertion beyond the exact Formula limit', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const full = { ...formula, text: 'x'.repeat(512) };
    let fail: (reason: Error) => void = () => {};
    get.mockReturnValueOnce(new Promise((_, reject) => { fail = reject; })).mockResolvedValueOnce(catalogue);
    render(<EquationFormulaFields formula={full} onChange={onChange} />);
    await user.click(screen.getByRole('button', { name: 'Functions' }));
    expect(within(row()).getByRole('status')).toHaveTextContent('Loading functions');
    fail(new Error('Missing catalog'));
    expect(await within(row()).findByRole('alert')).toHaveTextContent('Missing catalog');
    await user.click(within(row()).getByRole('button', { name: 'Retry' }));
    await user.click(await within(row()).findByRole('button', { name: 'Insert Sqrt' }));
    expect(within(row()).getByRole('alert')).toHaveTextContent('512 characters');
    expect(onChange).not.toHaveBeenCalled();
    expect(post).not.toHaveBeenCalled();
  });
});

function selectCsv(container: HTMLElement, text: string, name = 'temporary.csv') {
  const bytes = new TextEncoder().encode(text);
  const file = new File([bytes], name, { type: 'text/csv' });
  Object.defineProperty(file, 'arrayBuffer', { value: () => Promise.resolve(bytes.buffer) });
  fireEvent.change(container.querySelector('input[type=file]')!, { target: { files: [file] } });
}

describe('Method Equation temporary spectrum preview', () => {
  it('sends explicit discrete lookup only for this CSV and preserves signed zero', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const { container } = editor(onChange);
    await user.click(screen.getByRole('button', { name: 'Preview a CSV spectrum' }));
    const option = screen.getByRole('checkbox', { name: /Prefer recorded wavelengths/ });
    expect(option).toBeDisabled();
    selectCsv(container, 'wavelength_nm,absorbance\n256,12\n255,-0', 'first.csv');
    expect(await screen.findByText('first.csv · 2 points · nm / A')).toBeInTheDocument();
    expect(option).not.toBeChecked();
    await user.click(option);
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', unit: 'A', scalar: 12 } });
    await user.click(screen.getByRole('button', { name: 'Calculate Spectrum Preview' }));
    expect(await screen.findByText('SampleCustom · A')).toBeInTheDocument();
    const [route, request] = post.mock.lastCall!;
    expect(route).toBe('/api/methods/equation-spectrum-preview');
    expect(request.body.preferDiscreteWavelengths).toBe(true);
    expect(request.bodySerializer()).toContain('"preferDiscreteWavelengths":true');
    expect(request.bodySerializer()).toContain('"y":-0');
    selectCsv(container, 'wavelength_nm,absorbance\n250,3\n252,5', 'replacement.csv');
    expect(await screen.findByText('replacement.csv · 2 points · nm / A')).toBeInTheDocument();
    expect(option).not.toBeChecked();
    expect(screen.queryByText('SampleCustom · A')).not.toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();
  });

  it('opts in without changing the draft, sends only bounded typed points, and focuses the preview formula', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const { container } = editor(onChange);
    expect(screen.queryByRole('textbox', { name: 'Preview formula' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Preview a CSV spectrum' }));
    expect(screen.getByRole('button', { name: 'Calculate Spectrum Preview' })).toBeDisabled();
    const formula = screen.getByRole('textbox', { name: 'Preview formula' }) as HTMLTextAreaElement;
    fireEvent.change(formula, { target: { value: '  Yval([Spectrum], 520)' } });
    selectCsv(container, 'wavelength_nm,percent_transmittance\n540,18.5\n520,-0', 'not-transmitted.csv');
    expect(await screen.findByText('not-transmitted.csv · 2 points · nm / %T')).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();
    expect(onChange).not.toHaveBeenCalled();
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', unit: '%T', scalar: 18.5 } });
    await user.click(screen.getByRole('button', { name: 'Calculate Spectrum Preview' }));
    expect(await screen.findByText('SampleCustom · %T')).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('18.5');
    expect(post.mock.lastCall?.[0]).toBe('/api/methods/equation-spectrum-preview');
    const request = post.mock.lastCall?.[1];
    expect(Object.keys(request.body)).toEqual(['formula', 'operandName', 'yUnit', 'points']);
    const wire = request.bodySerializer(request.body);
    expect(wire).not.toContain('not-transmitted.csv');
    expect(JSON.parse(wire)).toEqual({ formula: '  Yval([Spectrum], 520)', operandName: 'Spectrum', yUnit: '%T',
      points: [{ x: 540, y: 18.5 }, { x: 520, y: -0 }] });

    post.mockResolvedValueOnce({ data: { state: 'Invalid', diagnostic: {
      code: 'SpectrumWavelengthOutsideRange', message: 'Out of range.', length: 3, start: 19,
    } } });
    await user.click(screen.getByRole('button', { name: 'Calculate Spectrum Preview' }));
    await user.click(await screen.findByRole('button', { name: 'Go to formula' }));
    expect(formula).toHaveFocus();
    expect([formula.selectionStart, formula.selectionEnd]).toEqual([19, 22]);
    expect(onChange).not.toHaveBeenCalled();
  });

  it('lists only point-derived MetaD keys and gives a same-trace composition example in the CSV guidance', async () => {
    const user = userEvent.setup();
    editor();
    await user.click(screen.getByRole('button', { name: 'Functions' }));
    expect(screen.queryByText('MetaD([Spectrum], "npts")')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Close' }));
    await user.click(await screen.findByRole('button', { name: 'Preview a CSV spectrum' }));
    await user.click(screen.getByRole('button', { name: 'Functions' }));
    expect(await screen.findByText('MetaD([Spectrum], "npts")')).toBeInTheDocument();
    expect(screen.getByText('Ymax([Spectrum]) - Ymin([Spectrum])', { exact: true })).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toHaveTextContent('"start", "end" or "interval", from CSV points only.');
  });

  it('invalidates a replaced trace instead of calculating the previous file', async () => {
    const user = userEvent.setup();
    const { container } = editor();
    await user.click(screen.getByRole('button', { name: 'Preview a CSV spectrum' }));
    selectCsv(container, 'wavelength_nm,absorbance\n260,.4');
    expect(await screen.findByText('temporary.csv · 1 point · nm / A')).toBeInTheDocument();
    let resolve: (value: object) => void = () => {};
    post.mockReturnValueOnce(new Promise((complete) => { resolve = complete; }));
    await user.click(screen.getByRole('button', { name: 'Calculate Spectrum Preview' }));
    const signal = post.mock.lastCall?.[1].signal;
    selectCsv(container, 'wavelength_nm,absorbance\n260,.4\n260,.6', 'invalid.csv');
    expect(await screen.findByRole('alert')).toHaveTextContent('Line 3:');
    expect(screen.getByRole('button', { name: 'Calculate Spectrum Preview' })).toBeDisabled();
    expect(screen.queryByText('temporary.csv', { exact: false })).not.toBeInTheDocument();
    expect(signal.aborted).toBe(true);
    resolve({ data: { state: 'Ready', scalar: 7.75 } });
    await waitFor(() => expect(screen.queryByText('7.75')).not.toBeInTheDocument());
    await user.click(screen.getByRole('button', { name: 'Close CSV preview' }));
    expect(screen.getByRole('button', { name: 'Calculate Equation Preview' })).toBeEnabled();
  });

  it('discards the temporary trace and formula when Workbench hides a live tab', async () => {
    const user = userEvent.setup();
    const section = (mode: 'visible' | 'hidden') => <Activity mode={mode}>
      <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={{ preProcessChain: [legacy], postProcessChain: [] }} onChange={vi.fn()} fieldErrors={{}} />
    </Activity>;
    const view = render(section('visible'));
    await user.click(screen.getByRole('button', { name: 'Preview a CSV spectrum' }));
    const formula = screen.getByRole('textbox', { name: 'Preview formula' });
    fireEvent.change(formula, { target: { value: 'Height([Spectrum], 350)' } });
    selectCsv(view.container, 'wavelength_nm,absorbance\n260,.4');
    expect(await screen.findByText('temporary.csv · 1 point · nm / A')).toBeInTheDocument();
    view.rerender(section('hidden'));
    view.rerender(section('visible'));
    expect(screen.queryByRole('textbox', { name: 'Preview formula' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Preview a CSV spectrum' }));
    expect(screen.getByRole('textbox', { name: 'Preview formula' })).toHaveValue('Yval([Spectrum], 520)');
    expect(screen.getByRole('button', { name: 'Calculate Spectrum Preview' })).toBeDisabled();
  });
});


describe('Equation Studio temporary spectrum preview', () => {
  const goodText = 'Ymax("Spectrum") - Ymin("Spectrum")';
  const badText = 'Ymax("Spectrum") - Ymin("Other")';
  const previewCsv = 'wavelength_nm,percent_transmittance\n260,10\n255,6\n252,5\n250,1';
  const calculate = () => screen.getByRole('button', { name: 'Calculate Spectrum Preview' });

  it('uses the authored shadow text only after explicit calculation, without a second formula or a saved result', async () => {
    const user = userEvent.setup();
    const view = render(<EquationSpectrumPreview mode="studio" formulaText={goodText} active available />);
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Temporary CSV spectrum' })).toHaveTextContent('nothing is saved.');
    expect(calculate()).toBeDisabled();
    selectCsv(view.container, previewCsv, 'local-name.csv');
    expect(await screen.findByText('local-name.csv · 4 points · nm / %T')).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();

    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', unit: '%T', scalar: 9 } });
    await user.click(calculate());
    expect(await screen.findByRole('status')).toHaveTextContent('9');
    expect(screen.getByText('Preview result (%T)')).toBeInTheDocument();
    expect(screen.getByText('Single trace')).toBeInTheDocument();
    expect(screen.queryByText('SampleCustom', { exact: false })).not.toBeInTheDocument();
    const request = post.mock.lastCall?.[1];
    expect(post).toHaveBeenCalledExactlyOnceWith('/api/methods/equation-spectrum-preview', {
      signal: expect.any(AbortSignal), bodySerializer: expect.any(Function), body: {
        formula: goodText, operandName: 'Spectrum', yUnit: '%T', points: [{ x: 260, y: 10 }, { x: 255, y: 6 }, { x: 252, y: 5 }, { x: 250, y: 1 }],
      },
    });
    expect(request.bodySerializer()).not.toContain('local-name.csv');
  });

  it('aborts a stale preview on formula edit, then locates the new temporary diagnostic without changing shadow text', async () => {
    const user = userEvent.setup();
    function Harness() {
      const [formula, setFormula] = useState(goodText);
      const input = useRef<HTMLTextAreaElement>(null);
      return <>
        <textarea aria-label="Formula" ref={input} value={formula} onChange={(event) => setFormula(event.currentTarget.value)} />
        <EquationSpectrumPreview mode="studio" formulaText={formula} active available onFocusFormulaRange={(start, length) => {
          input.current?.focus();
          input.current?.setSelectionRange(start, start + length);
        }} />
      </>;
    }
    const view = render(<Harness />);
    const formula = screen.getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    selectCsv(view.container, previewCsv);
    await screen.findByText('temporary.csv · 4 points · nm / %T');
    let resolve!: (value: object) => void;
    post.mockReturnValueOnce(new Promise((settle) => { resolve = settle; }));
    await user.click(calculate());
    expect(screen.getByRole('button', { name: 'Calculating…' })).toBeDisabled();
    const signal = post.mock.lastCall?.[1].signal;
    fireEvent.change(formula, { target: { value: badText } });
    expect(signal.aborted).toBe(true);
    await act(() => resolve({ data: { state: 'Ready', unit: '%T', scalar: 9 } }));
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
    expect(calculate()).toBeEnabled();
    expect(post).toHaveBeenCalledTimes(1);

    post.mockResolvedValueOnce({ data: { state: 'Pending', target: 'Pending', diagnostic: {
      code: 'UnboundSpectrumLabel', message: 'The label does not match the supplied preview spectrum.', start: 24, length: 7,
    } } });
    await user.click(calculate());
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveClass('MuiAlert-colorWarning');
    await user.click(within(alert).getByRole('button', { name: 'Locate' }));
    expect(formula).toHaveFocus();
    expect(formula.value.slice(formula.selectionStart, formula.selectionEnd)).toBe('"Other"');
    expect(formula).toHaveValue(badText);
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('keeps the source while controls are unavailable, but releases it when the Studio closes or its document hides', async () => {
    function canvas(available: boolean, opened = true, visible = true) {
      return <Activity mode={visible ? 'visible' : 'hidden'}>
        <EquationSpectrumPreview mode="studio" formulaText={goodText} active={opened} available={available} />
      </Activity>;
    }
    const view = render(canvas(true));
    selectCsv(view.container, previewCsv);
    await screen.findByText('temporary.csv · 4 points · nm / %T');
    view.rerender(canvas(false));
    expect(calculate()).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Replace CSV' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Remove CSV' })).toBeDisabled();
    expect(screen.getByText('temporary.csv · 4 points · nm / %T')).toBeInTheDocument();

    view.rerender(canvas(true, false));
    view.rerender(canvas(true));
    expect(calculate()).toBeDisabled();
    expect(screen.queryByText('temporary.csv', { exact: false })).not.toBeInTheDocument();

    selectCsv(view.container, previewCsv);
    await screen.findByText('temporary.csv · 4 points · nm / %T');
    view.rerender(canvas(true, true, false));
    view.rerender(canvas(true));
    expect(calculate()).toBeDisabled();
    expect(screen.queryByText('temporary.csv', { exact: false })).not.toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();
  });
});

describe('shared Equation preview vectors', () => {
  type Expected = (typeof vectors.numeric)[number]['expected'] | (typeof vectors.spectrum)[number]['expected'];

  async function expectRendered(expected: Expected, input: HTMLTextAreaElement) {
    if (expected.diagnostic) {
      await userEvent.click(await screen.findByRole('button', { name: 'Go to formula' }));
      expect(input).toHaveFocus();
      expect([input.selectionStart, input.selectionEnd]).toEqual([
        expected.diagnostic.start, expected.diagnostic.start + expected.diagnostic.length,
      ]);
    } else {
      const label = expected.unit ? expected.target + ' · ' + expected.unit : expected.target!;
      expect(await screen.findByText(label)).toBeInTheDocument();
      if ('rows' in expected && expected.rows) {
        const table = await screen.findByRole('table', { name: 'Offline Equation rows' });
        const cells = within(table).getAllByRole('row').slice(1)
          .map(row => within(row).getAllByRole('cell').map(cell => cell.textContent));
        expect(cells).toEqual(expected.rows.map(row => [row.sampleId, String(row.value)]));
      } else if ('scalar' in expected) {
        expect(await screen.findByText(String(expected.scalar), { selector: 'output' })).toBeInTheDocument();
      }
    }
  }

  const previewResponse = (expected: Expected) => ({ data: { ...expected,
    ...(expected.diagnostic ? { diagnostic: { ...expected.diagnostic, message: expected.diagnostic.code } } : {}),
  } });

  it.each(vectors.numeric)('serializes and renders $name', async ({ request, expected }) => {
    const onChange = vi.fn();
    render(<EquationFormulaFields formula={request.equation} onChange={onChange} />);
    for (const { name, rows, scalar } of request.values) {
      const raw = rows ? rows.map(row => row.sampleId + ',' + (row.value ?? '')).join('\n') : String(scalar);
      fireEvent.change(screen.getByRole('textbox', { name: 'Preview value: ' + name }), { target: { value: raw } });
    }
    post.mockResolvedValueOnce(previewResponse(expected));
    await userEvent.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    const [route, options] = post.mock.lastCall!;
    expect(route).toBe('/api/methods/equation-preview');
    expect(options.body).toEqual(request);
    await expectRendered(expected, screen.getByRole('textbox', { name: 'Formula' }) as HTMLTextAreaElement);
    expect(onChange).not.toHaveBeenCalled();
  });

  // MethodEquationApiTests evaluates every formula. Exercise distinct client result and selection paths here.
  const spectrumCases = [
    'descending-spectrum-interpolates',
    'descending-spectrum-geometry-metadata',
    'quoted-label-and-geometry-key',
    'aggregate-of-one-trace-area',
    'nested-spectrum-range-diagnostic',
    'quoted-label-mismatch-does-not-fall-back',
    'scratch-right-failure-precedes-incompatible-units',
  ].map(name => {
    const vector = vectors.spectrum.find(candidate => candidate.name === name);
    if (!vector) throw new Error(`Missing spectrum vector: ${name}`);
    return vector;
  });

  it.each(spectrumCases)('parses and renders $name without persisting a trace', async ({ request, expected }) => {
    const onChange = vi.fn();
    const { container } = render(<EquationFormulaFields formula={legacy.equation} onChange={onChange} />);
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Preview a CSV spectrum' }));
    const formula = screen.getByRole('textbox', { name: 'Preview formula' }) as HTMLTextAreaElement;
    fireEvent.change(formula, { target: { value: request.formula } });
    selectCsv(container, 'wavelength_nm,percent_transmittance\n' + request.points.map(({ x, y }) => x + ',' + y).join('\n'));
    await screen.findByText('temporary.csv · 4 points · nm / %T');
    post.mockResolvedValueOnce(previewResponse(expected));
    await user.click(screen.getByRole('button', { name: 'Calculate Spectrum Preview' }));
    const [route, options] = post.mock.lastCall!;
    expect(route).toBe('/api/methods/equation-spectrum-preview');
    expect(JSON.parse(options.bodySerializer(options.body))).toEqual(request);
    await expectRendered(expected, formula);
    expect(onChange).not.toHaveBeenCalled();
  });
});

describe('Equation inline workspace & preview pane (P1-02)', () => {
  function twoEquationEditor(options?: {
    onEditFormula?: (stepId: string) => void;
    previewPorts?: { listSources: () => Promise<[]>; renderCurve: () => null };
    includeSmooth?: boolean;
  }) {
    const eq1 = newProcessingStep('Equation', []);
    const eq2 = newProcessingStep('Equation', [eq1]);
    const initialSteps = options?.includeSmooth
      ? [newProcessingStep('Smooth', []), eq1, eq2]
      : [eq1, eq2];
    function Harness() {
      const [state, setState] = useState<ProcessingConfiguration>({
        preProcessChain: initialSteps,
        postProcessChain: [],
      });
      return (
        <ProcessingChainSection
          methodType="Scan"
          chain="preProcessChain"
          label="Processing"
          value={state}
          onChange={setState}
          onEditFormula={options?.onEditFormula}
          previewPorts={options?.previewPorts}
          fieldErrors={{}}
        />
      );
    }
    return { eq1, eq2, ...render(<Harness />) };
  }

  it('edits inline, switches between Current and All Results with two Equation steps, shows variable drafts, no-data and Spectrum tab', async () => {
    const user = userEvent.setup();
    const onEditFormula = vi.fn();
    const previewPorts = { listSources: vi.fn().mockResolvedValue([]), renderCurve: () => null };
    const { eq1 } = twoEquationEditor({ onEditFormula, previewPorts, includeSmooth: true });

    await user.click(screen.getByRole('option', { name: /^2\. Equation/u }));
    expect(screen.getByRole('heading', { name: 'Equation Results' })).toBeInTheDocument();
    const tabs = screen.getByRole('tablist', { name: 'Equation preview view' });
    expect(within(tabs).getByRole('tab', { name: 'Current' })).toHaveAttribute('aria-selected', 'true');
    expect(within(tabs).getByRole('tab', { name: 'All Results (2)' })).toBeInTheDocument();
    expect(within(tabs).getByRole('tab', { name: 'Spectrum' })).toBeInTheDocument();
    expect(screen.getByText('No formula entered.')).toBeInTheDocument();

    const formula = screen.getByRole('textbox', { name: 'Formula' });
    const expandButton = screen.getByRole('button', { name: 'Expand' });
    expect(expandButton).toBeInTheDocument();

    fireEvent.change(formula, { target: { value: '[A] * 2' } });
    expect(screen.getByText('No preview data calculated.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Add input' }));
    await user.type(screen.getByRole('textbox', { name: 'Name · 1' }), 'A');
    await user.type(screen.getByRole('textbox', { name: 'Preview value: A' }), '6.25');

    const drafts = within(screen.getByRole('table', { name: 'Equation variable drafts' }));
    expect(drafts.getByText('6.25')).toBeInTheDocument();

    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', scalar: 12.5, unit: 'A' } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(await screen.findByText('12.5', { selector: 'output' })).toBeInTheDocument();

    // Switch to Equation2 inline and calculate a separate preview
    await user.click(screen.getByRole('option', { name: /^3\. Equation/u }));
    expect(screen.getByText('No formula entered.')).toBeInTheDocument();
    expect(screen.queryByText('12.5', { selector: 'output' })).not.toBeInTheDocument();
    fireEvent.change(screen.getByRole('textbox', { name: 'Formula' }), { target: { value: '10 + 5' } });
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', scalar: 15 } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(await screen.findByText('15', { selector: 'output' })).toBeInTheDocument();

    // All Results shows both equations side by side with explicit server batch gap note
    await user.click(within(tabs).getByRole('tab', { name: 'All Results (2)' }));
    expect(screen.getByText(/Chain-wide batch equation evaluation is unavailable/)).toBeInTheDocument();
    const allTable = within(screen.getByRole('table', { name: 'All equation results' }));
    expect(allTable.getByText('Equation1')).toBeInTheDocument();
    expect(allTable.getByText('12.5 A')).toBeInTheDocument();
    expect(allTable.getByText('Equation2')).toBeInTheDocument();
    expect(allTable.getByText('15')).toBeInTheDocument();

    // Clicking Equation1 row in All Results switches selection back
    await user.click(allTable.getByText('Equation1'));
    await user.click(within(tabs).getByRole('tab', { name: 'Current' }));
    expect(screen.getByText('12.5', { selector: 'output' })).toBeInTheDocument();

    // Optional separate editor button still invokes callback for Equation1
    await user.click(screen.getByRole('button', { name: 'Expand' }));
    expect(onEditFormula).toHaveBeenCalledWith(eq1.id);
  });

  it('hides the Spectrum tab when no recorded preview ports are available and shows disabled state', async () => {
    const user = userEvent.setup();
    twoEquationEditor();

    const tabs = screen.getByRole('tablist', { name: 'Equation preview view' });
    expect(within(tabs).queryByRole('tab', { name: 'Spectrum' })).not.toBeInTheDocument();

    await user.click(screen.getAllByRole('checkbox', { name: 'Enable Equation' })[0]);
    expect(screen.getByText(/disabled and excluded from execution/)).toBeInTheDocument();
  });

  it('locates a diagnostic span in Equation1 directly from All Results', async () => {
    const user = userEvent.setup();
    twoEquationEditor();

    fireEvent.change(screen.getByRole('textbox', { name: 'Formula' }), { target: { value: '  Sqrt(-1)' } });
    post.mockResolvedValueOnce({
      data: {
        state: 'Invalid',
        target: 'Sample',
        diagnostic: { code: 'InvalidNumericDomain', message: 'Sqrt is undefined.', start: 2, length: 4 },
      },
    });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(await screen.findByText('Sqrt is undefined.')).toBeInTheDocument();

    await user.click(screen.getByRole('option', { name: /^2\. Equation/u }));
    const tabs = screen.getByRole('tablist', { name: 'Equation preview view' });
    await user.click(within(tabs).getByRole('tab', { name: 'All Results (2)' }));
    await user.click(screen.getByRole('button', { name: 'Locate issue in Equation1' }));

    const formula = await screen.findByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' });
    await waitFor(() => {
      expect(formula).toHaveFocus();
      expect([formula.selectionStart, formula.selectionEnd]).toEqual([2, 6]);
    });
  });

  it('ignores a stale Equation preview response that arrives after switching steps', async () => {
    const user = userEvent.setup();
    twoEquationEditor();

    fireEvent.change(screen.getByRole('textbox', { name: 'Formula' }), { target: { value: '100' } });
    let resolveEq1: (value: object) => void = () => {};
    post.mockReturnValueOnce(new Promise((settle) => { resolveEq1 = settle; }));
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(screen.getByRole('button', { name: 'Calculating…' })).toBeDisabled();

    // Switch to Equation2 while Equation1 preview is still in flight
    await user.click(screen.getByRole('option', { name: /^2\. Equation/u }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Formula' }), { target: { value: '20' } });
    post.mockResolvedValueOnce({ data: { state: 'Ready', target: 'SampleCustom', scalar: 20 } });
    await user.click(screen.getByRole('button', { name: 'Calculate Equation Preview' }));
    expect(await screen.findByText('20', { selector: 'output' })).toBeInTheDocument();

    // Late response for Equation1 resolves
    await act(async () => {
      resolveEq1({ data: { state: 'Ready', target: 'SampleCustom', scalar: 999 } });
    });

    // Equation2 must stay at 20
    expect(screen.getByText('20', { selector: 'output' })).toBeInTheDocument();
    expect(screen.queryByText('999', { selector: 'output' })).not.toBeInTheDocument();

    // Switching back to Equation1 must not show the discarded stale result or stay calculating
    await user.click(screen.getByRole('option', { name: /^1\. Equation/u }));
    expect(screen.queryByText('999', { selector: 'output' })).not.toBeInTheDocument();
    expect(screen.queryByText('Calculating…')).not.toBeInTheDocument();
    expect(screen.getByText('No preview data calculated.')).toBeInTheDocument();
  });
});
