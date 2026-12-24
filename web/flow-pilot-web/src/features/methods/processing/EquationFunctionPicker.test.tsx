import { useRef, useState } from 'react';
import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { EquationFunctionPicker } from './EquationFunctionPicker';
import { formulaTextareaValue } from './equationOperandCompletion';

const { get } = vi.hoisted(() => ({ get: vi.fn() }));
vi.mock('../../../infrastructure/http/client', () => ({ createApiClient: () => ({ GET: get }) }));

const catalog = { data: { version: 'equation-numeric-preview', functions: [
  { name: 'Area', category: 'Spectroscopy', spectrumUvMinArguments: 3, spectrumUvMaxArguments: 5,
    previewMaxArguments: null, supportsOfflinePreview: false },
  { name: 'Yval', category: 'Spectroscopy', spectrumUvMinArguments: 2, spectrumUvMaxArguments: 2,
    previewMaxArguments: 2, supportsOfflinePreview: true, previewSignature: 'Numeric series, unitless scalar position' },
  { name: 'Mean', category: 'Statistics', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 3,
    previewMaxArguments: 1, supportsOfflinePreview: true },
  { name: 'Sqrt', category: 'Math & Trig', spectrumUvMinArguments: 1, spectrumUvMaxArguments: 1,
    previewMaxArguments: 1, supportsOfflinePreview: true },
] } };
const initialScope = {};

beforeEach(() => get.mockReset());

function fixture(initialText = '0+old', insert = vi.fn()) {
  function Harness({ scope = initialScope, available = true, allowInsert = true }: {
    scope?: object; available?: boolean; allowInsert?: boolean;
  }) {
    const input = useRef<HTMLTextAreaElement>(null);
    const [text, setText] = useState(initialText);
    return <>
      <textarea ref={input} aria-label="Formula" value={formulaTextareaValue(text)}
        onChange={(event) => setText(event.currentTarget.value)} />
      <EquationFunctionPicker variant="inline" input={input} text={text} scope={scope}
        available={available} allowInsert={allowInsert} onInsert={(value) => { insert(value); setText(value); }} />
    </>;
  }

  const view = render(<Harness />);
  return {
    input: screen.getByRole<HTMLTextAreaElement>('textbox', { name: 'Formula' }),
    library: () => within(screen.getByRole('region', { name: /Function Library/ })),
    user: userEvent.setup(), insert,
    update: (props: Parameters<typeof Harness>[0]) => view.rerender(<Harness {...props} />),
  };
}

describe('Studio inline Equation function library', () => {
  it('lists actual capabilities, with category buttons, signature search, and unavailable entries', async () => {
    get.mockResolvedValueOnce(catalog);
    const { input, library, user, insert } = fixture();
    await library().findByRole('button', { name: 'Area' });
    await user.click(input);
    expect(library().getByRole('button', { name: 'Area' })).toBeEnabled();
    expect(library().getByRole('button', { name: 'Yval' })).toBeEnabled();
    expect(library().getByRole('button', { name: 'Sqrt' })).toBeEnabled();
    expect(screen.getByRole('heading', { name: 'Function Library (4 / 4)' })).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Functions' })).not.toBeInTheDocument();

    const spectroscopy = library().getByRole('button', { name: 'Spectroscopy' });
    await user.click(spectroscopy);
    expect(spectroscopy).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('heading', { name: 'Function Library (2 / 4)' })).toBeVisible();
    const search = library().getByRole('textbox', { name: 'Search functions' });
    await user.type(search, 'unitless');
    expect(screen.getByRole('heading', { name: 'Function Library (1 / 4)' })).toBeVisible();
    expect(library().getByRole('button', { name: 'Yval' })).toBeEnabled();
    expect(library().queryByRole('button', { name: 'Area' })).not.toBeInTheDocument();
    await user.clear(search);
    await user.type(search, 'no match');
    expect(library().getByRole('status')).toHaveTextContent('No matching functions.');
    expect(insert).not.toHaveBeenCalled();
    expect(get.mock.calls).toHaveLength(1);
    expect(get.mock.calls[0][0]).toBe('/api/methods/equation-functions');
  });

  it('inserts through keyboard navigation, preserving raw line endings and the exact inner caret', async () => {
    get.mockResolvedValueOnce(catalog);
    const { input, library, user, insert } = fixture('1 +\r\nold + 2');
    await library().findByRole('button', { name: 'Sqrt' });
    await user.click(input);
    input.setSelectionRange(4, 7, 'backward');
    await user.tab();
    expect(library().getByRole('textbox', { name: 'Search functions' })).toHaveFocus();
    await user.type(library().getByRole('textbox', { name: 'Search functions' }), 'sqrt');
    // Search → All → Spectroscopy → Statistics → Math & Trig → Sqrt.
    for (let tab = 0; tab < 5; tab++) await user.tab();
    expect(library().getByRole('button', { name: 'Sqrt' })).toHaveFocus();
    await user.keyboard('{Enter}');

    expect(insert.mock.calls).toEqual([['1 +\r\nSqrt() + 2']]);
    expect(input).toHaveValue('1 +\nSqrt() + 2');
    expect(input).toHaveFocus();
    expect([input.selectionStart, input.selectionEnd]).toEqual([9, 9]);
    expect(library().getByRole('button', { name: 'Sqrt' })).toBeVisible();
  });

  it('refuses stale selection, unavailable editing, and insertion beyond the wire length limit', async () => {
    get.mockResolvedValueOnce(catalog);
    const long = '1'.repeat(512);
    const { input, library, update, user, insert } = fixture(long);
    await library().findByRole('button', { name: 'Sqrt' });
    const sqrt = () => library().getByRole('button', { name: 'Sqrt' });
    await user.click(input);
    input.setSelectionRange(512, 512);
    await user.click(sqrt());
    expect(library().getByRole('alert')).toHaveTextContent('512 characters');
    expect(insert).not.toHaveBeenCalled();

    const newScope = {};
    update({ scope: newScope });
    expect(sqrt()).toBeDisabled();
    await user.click(sqrt().parentElement!);
    expect(insert).not.toHaveBeenCalled();
    update({ scope: newScope, allowInsert: false });
    await user.click(input);
    expect(sqrt()).toBeDisabled();
    update({ scope: newScope });
    expect(sqrt()).toBeEnabled();
    input.setSelectionRange(506, 512);
    await user.click(sqrt());
    expect(insert.mock.calls).toEqual([[long.slice(0, 506) + 'Sqrt()']]);
    expect(library().queryByRole('alert')).not.toBeInTheDocument();
    expect(input).toHaveFocus();
    expect([input.selectionStart, input.selectionEnd]).toEqual([511, 511]);
  });

  it('aborts the in-flight catalog when unavailable and retries a visible failure without committing a stale response', async () => {
    let resolveOld!: (value: object) => void;
    get.mockReturnValueOnce(new Promise((resolve) => { resolveOld = resolve; }));
    get.mockRejectedValueOnce(new Error('Catalog unavailable'));
    get.mockResolvedValueOnce(catalog);
    const { library, update, user, insert } = fixture();
    expect(library().getByRole('status')).toHaveTextContent('Loading functions');
    const signal = get.mock.calls[0][1].signal as AbortSignal;
    update({ available: false });
    expect(signal.aborted).toBe(true);
    update({ available: true });
    expect(await library().findByRole('alert')).toHaveTextContent('Catalog unavailable');

    await act(async () => resolveOld({ data: { version: 'stale', functions: [] } }));
    expect(library().getByRole('alert')).toHaveTextContent('Catalog unavailable');
    await user.click(library().getByRole('button', { name: 'Retry' }));
    expect(await library().findByRole('button', { name: 'Sqrt' })).toBeVisible();
    expect(library().queryByRole('alert')).not.toBeInTheDocument();
    expect(insert).not.toHaveBeenCalled();
  });
});
