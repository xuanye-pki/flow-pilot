import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { WavelengthProgramPreview, WavelengthProgramSection, type WavelengthBatchDraft } from './WavelengthProgramSection';
import { discreteWavelengthLimits, readWavelengthBatch, readWavelengthDraft, type WavelengthDraftRow } from './wavelengthProgram';
import { resolveMethodIssueTarget } from './MethodIssuesInspector';

const seed = [{ id: 'point-1', input: '320.15' }, { id: 'point-2', input: '260.125' }];

describe('discrete wavelength editor', () => {
  it('uses inclusive raw wavelength bounds, retains precision and addresses the actual row', () => {
    const edge = readWavelengthDraft([{ id: 'min', input: '190' }, ...seed, { id: 'max', input: '1100' }]);
    expect(edge.issues).toEqual([]);
    expect(edge.values.map(({ wavelengthNm }) => wavelengthNm)).toEqual([190, 320.15, 260.125, 1100]);
    for (const invalid of ['189.999', '1100.001', 'NaN', '0xff', '260.', '260.125000000000000000000000000001']) {
      const rows = [seed[0], { id: seed[1].id, input: invalid }];
      const result = readWavelengthDraft(rows);
      expect(result.issues).toHaveLength(1);
      expect(resolveMethodIssueTarget(result.issues[0].field, undefined, undefined, rows)).toEqual({
        kind: 'wavelength', id: 'point-2', field: 'wavelengthNm',
      });
    }
    const precise = '260.1234567890123456789';
    const high = readWavelengthDraft([{ id: 'precise', input: precise }]);
    expect(high.issues).toEqual([]);
    expect(high.decimalText).toEqual([{ id: 'precise', text: precise }]);
    expect(readWavelengthBatch(`${precise}, 260.123456789012345679`, [{ id: 'precise', input: precise }]))
      .toEqual({ values: ['260.123456789012345679'], skipped: 1 });
    expect(readWavelengthDraft([]).issues).toHaveLength(1);
    expect(readWavelengthDraft([{ id: 'only', input: '260.125' }]).values).toEqual([{ id: 'only', wavelengthNm: 260.125 }]);
  });

  it('rejects the entire bad batch and appends unique values without sorting or changing earlier rows', () => {
    const rejected = readWavelengthBatch('290.375 ， bad\n190', seed);
    expect(rejected).toMatchObject({ values: [], error: expect.stringContaining('Value 2') });
    expect(readWavelengthBatch('290.375, 1100\n260.125，190 290.375', seed)).toEqual({ values: ['290.375', '1100', '190'], skipped: 2 });
    const full = Array.from({ length: discreteWavelengthLimits.count }, (_, index) => ({ id: String(index), input: '260.125' }));
    expect(readWavelengthBatch('650', full)).toMatchObject({ values: [], error: expect.stringContaining('exceed') });
  });

  it('shows one Quant estimate above the actual editable rows, with no numeric estimate for incomplete input', () => {
    const bcaRows = [{ id: 'signal', input: '562' }, { id: 'baseline', input: '650' }];
    function View({ rows, quant = true }: { rows: WavelengthDraftRow[]; quant?: boolean }) {
      return <>
        <WavelengthProgramSection rows={rows} referencedIds={quant ? ['signal', 'baseline'] : undefined}
          batch={{ input: '', error: '', notice: '' }} fieldErrors={{}}
          onChange={() => {}} onBatchChange={() => {}} batchInputRef={() => {}} rowInputRef={() => () => {}} />
        <WavelengthProgramPreview rows={rows} />
      </>;
    }
    const { rerender } = render(<View rows={bcaRows} />);
    const measurement = screen.getByRole('region', { name: 'Measurement' });
    const estimate = screen.getByRole('group', { name: 'Discrete acquisition estimate' });
    expect(estimate).toHaveTextContent('Estimated points: 2 pts');
    expect(estimate).toHaveTextContent('Reference single-run time: ~3.0 s');
    expect(screen.getAllByText('Reference single-run time:')).toHaveLength(1);
    expect(estimate).toHaveTextContent(/does not represent measured duration or executability/u);
    expect(within(measurement).getByRole('textbox', { name: 'Row 1 wavelength' })).toHaveValue('562');
    expect(within(measurement).getByRole('textbox', { name: 'Row 2 wavelength' })).toHaveValue('650');

    for (const rows of [[], ...['', '562.', '189.999', '1100.001'].map(input => [{ id: 'signal', input }, bcaRows[1]])]) {
      rerender(<View rows={rows} />);
      expect(estimate).toHaveTextContent('Estimated points: —');
      expect(estimate).toHaveTextContent('Reference single-run time: —');
      expect(screen.queryByRole('img', { name: /Discrete wavelength preview/u })).not.toBeInTheDocument();
      const previewHint = screen.getByText('Enter complete, valid discrete wavelengths to show preview.');
      expect(previewHint.closest('[role="alert"]')).toBeVisible();
      if (rows.length === 0) {
        const batch = screen.getByRole('textbox', { name: 'Add or paste wavelengths (nm)' });
        expect(batch).toBeInvalid();
        expect(batch).toHaveAccessibleDescription('Enter 1 to 1,000 discrete wavelengths.');
      }
    }

    const third = [{ id: 'new', input: '500.0000000000000000001' }, ...bcaRows];
    rerender(<View rows={third} />);
    expect(estimate).toHaveTextContent('Estimated points: 3 pts');
    expect(estimate).toHaveTextContent('Reference single-run time: ~4.5 s');
    expect(screen.getByRole('img', { name: /3 configured points/u })).toBeVisible();

    rerender(<View rows={bcaRows} quant={false} />);
    expect(screen.queryByRole('group', { name: 'Discrete acquisition estimate' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Measurement' })).not.toBeInTheDocument();
    expect(screen.getByText('2 wavelengths')).toBeVisible();
    expect(screen.getByRole('img', { name: /2 configured points/u })).toBeVisible();
  });

  it('replaces no rows on rejected input and renders only the valid configured points', async () => {
    const modified = vi.fn();
    function Harness() {
      const [rows, setRows] = useState<readonly WavelengthDraftRow[]>(seed);
      const [batch, setBatch] = useState<WavelengthBatchDraft>({ input: '', error: '', notice: '' });
      return <><WavelengthProgramSection rows={rows} onChange={next => { modified(next); setRows(next); }}
        fieldErrors={{}} batch={batch} onBatchChange={setBatch} batchInputRef={() => {}} rowInputRef={() => () => {}} /><WavelengthProgramPreview rows={rows} /></>;
    }
    const user = userEvent.setup();
    render(<Harness />);
    const batch = screen.getByRole('textbox', { name: 'Add or paste wavelengths (nm)' });
    await user.click(batch);
    await user.paste('1150\n280.375');
    await user.click(screen.getByRole('button', { name: /^Add$/u }));
    expect(await screen.findByText(/no rows were added/u)).toBeVisible();
    expect(modified).not.toHaveBeenCalled();

    await user.clear(batch);
    await user.paste('1100\n280.375，190');
    await user.click(screen.getByRole('button', { name: /^Add$/u }));
    expect(modified).toHaveBeenCalledTimes(1);
    const markup = screen.getByRole('img', { name: /5 configured points/u });
    expect(Array.from(markup.querySelectorAll('circle'), item => item.dataset.wavelengthPoint))
      .toEqual(['320.15', '260.125', '1100', '280.375', '190']);
    expect(markup.querySelectorAll('path, polyline')).toHaveLength(0);

    const list = screen.getByRole('list', { name: 'Discrete wavelength order' });
    await user.click(within(list).getByRole('button', { name: 'Delete row 3 wavelength' }));
    const row = within(list).getByRole('textbox', { name: 'Row 2 wavelength' });
    await user.clear(row);
    await user.type(row, '260.');
    expect(row).toHaveValue('260.');
    expect(screen.queryByRole('img', { name: /Discrete wavelength preview/u })).not.toBeInTheDocument();
  });
});
