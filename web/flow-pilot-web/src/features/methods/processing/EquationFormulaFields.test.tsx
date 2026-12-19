import { useState } from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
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
    get.mockResolvedValueOnce({ data: { version: 'equation-numeric-preview/3', functions: [
      { name: 'Mean', category: 'Statistics', spectrumUvMinArguments: 1, previewMaxArguments: 1, supportsOfflinePreview: true },
      { name: 'Atan2', category: 'Math & Trig', spectrumUvMinArguments: 2, previewMaxArguments: 2, supportsOfflinePreview: true },
      { name: 'Index', category: 'Spectroscopy', spectrumUvMinArguments: 2, previewMaxArguments: 2,
        supportsOfflinePreview: true, previewSignature: 'Numeric series, unitless scalar position' },
      { name: 'Yval', category: 'Spectroscopy', spectrumUvMinArguments: 2, previewMaxArguments: null, supportsOfflinePreview: false },
    ] } });
    editor();
    await user.click(screen.getByRole('button', { name: 'Functions' }));
    expect(await screen.findByRole('row', { name: 'Mean Statistics 1 arguments' })).toBeInTheDocument();
    expect(screen.getByRole('row', { name: 'Yval Spectroscopy Not available' })).toBeInTheDocument();
    expect(screen.getByRole('row', { name: 'Index Spectroscopy Numeric series, unitless scalar position' })).toBeInTheDocument();
    expect(screen.getByText('Trigonometric angles are in radians. Atan2 takes y, then x.')).toBeInTheDocument();
    expect(get).toHaveBeenCalledWith('/api/methods/equation-functions');
  });
});
