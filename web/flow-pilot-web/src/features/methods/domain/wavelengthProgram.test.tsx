import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { WavelengthProgramPreview, WavelengthProgramSection, type WavelengthBatchDraft } from '../components/WavelengthProgramSection';
import { discreteWavelengthLimits, readWavelengthBatch, readWavelengthDraft, type WavelengthDraftRow } from './wavelengthProgram';
import { resolveMethodIssueTarget } from '../components/MethodIssuesInspector';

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

  it('shows one Quant estimate above chips and blocks deleting referenced wavelengths', async () => {
    const user = userEvent.setup();
    const bcaRows = [{ id: 'signal', input: '562' }, { id: 'baseline', input: '650' }];
    function View({ rows, quant = true }: { rows: WavelengthDraftRow[]; quant?: boolean }) {
      const [batch, setBatch] = useState<WavelengthBatchDraft>({ input: '', error: '', notice: '' });
      return <>
        <WavelengthProgramSection rows={rows} referencedIds={quant ? ['signal', 'baseline'] : undefined}
          batch={batch} fieldErrors={{}}
          onChange={() => {}} onBatchChange={setBatch} batchInputRef={() => {}} rowInputRef={() => () => {}} />
        <WavelengthProgramPreview rows={rows} />
      </>;
    }
    const { rerender } = render(<View rows={bcaRows} />);
    const measurement = screen.getByRole('region', { name: /Measurement/ });
    const estimate = screen.getByRole('group', { name: 'Discrete acquisition estimate' });
    expect(estimate).toHaveTextContent('Wavelengths: 2');
    expect(estimate).not.toHaveTextContent('Est. Scan Time');
    expect(within(measurement).getByText('562 nm')).toBeInTheDocument();
    expect(within(measurement).getByText('650 nm')).toBeInTheDocument();

    const chipDelete = within(measurement).getByText('562 nm').closest('.MuiChip-root')?.querySelector('.MuiChip-deleteIcon');
    expect(chipDelete).toBeTruthy();
    await user.click(chipDelete!);
    expect(screen.getByText(/562 nm is referenced by Beer's Law Quant/i)).toBeVisible();

    for (const rows of [[], ...['', '562.', '189.999', '1100.001'].map(input => [{ id: 'signal', input }, bcaRows[1]])]) {
      rerender(<View rows={rows} />);
      expect(estimate).toHaveTextContent('Wavelengths: —');
      expect(screen.queryByRole('img', { name: /Discrete wavelength preview/u })).not.toBeInTheDocument();
    }

    const third = [{ id: 'new', input: '500.0000000000000000001' }, ...bcaRows];
    rerender(<View rows={third} />);
    expect(estimate).toHaveTextContent('Wavelengths: 3');
    expect(screen.getByRole('img', { name: /3 configured points/u })).toBeVisible();

    rerender(<View rows={bcaRows} quant={false} />);
    expect(screen.getByRole('group', { name: 'Discrete acquisition estimate' })).toHaveTextContent('Wavelengths: 2');
    expect(screen.getByRole('region', { name: /Measurement/ })).toBeVisible();
    expect(screen.getByRole('img', { name: /2 configured points/u })).toBeVisible();
  });

  it('replaces no rows on rejected input, sorts ascending preserving IDs, and deletes unreferenced chips', async () => {
    const modified = vi.fn();
    function Harness() {
      const [rows, setRows] = useState<readonly WavelengthDraftRow[]>(seed);
      const [batch, setBatch] = useState<WavelengthBatchDraft>({ input: '', error: '', notice: '' });
      return <><WavelengthProgramSection rows={rows} onChange={next => { modified(next); setRows(next); }}
        fieldErrors={{}} batch={batch} onBatchChange={setBatch} batchInputRef={() => {}} rowInputRef={() => () => {}} /><WavelengthProgramPreview rows={rows} /></>;
    }
    const user = userEvent.setup();
    render(<Harness />);
    const batch = screen.getByRole('textbox', { name: 'Add wavelengths (nm)' });
    await user.click(batch);
    await user.paste('1150\n280.375');
    await user.click(screen.getByRole('button', { name: /Add$/u }));
    expect(await screen.findByText(/no rows were added/u)).toBeVisible();
    expect(modified).not.toHaveBeenCalled();

    await user.clear(batch);
    await user.paste('1100\n280.375，190');
    await user.click(screen.getByRole('button', { name: /Add$/u }));
    expect(modified).toHaveBeenCalledTimes(1);
    expect(modified.mock.calls[0]![0].map((r: WavelengthDraftRow) => r.input)).toEqual(['190', '260.125', '280.375', '320.15', '1100']);
    const updated = modified.mock.calls[0]![0] as WavelengthDraftRow[];
    expect(updated.find((r) => r.input === '260.125')?.id).toBe('point-2');
    expect(updated.find((r) => r.input === '320.15')?.id).toBe('point-1');
    expect(screen.getByRole('img', { name: /5 configured points/u })).toBeVisible();

    const chipDelete = screen.getByText('280.375 nm').closest('.MuiChip-root')?.querySelector('.MuiChip-deleteIcon');
    await user.click(chipDelete!);
    expect(screen.queryByText('280.375 nm')).not.toBeInTheDocument();
  });

  it('adds wavelengths via single-line input and updates preview count', async () => {
    const user = userEvent.setup();
    function Harness() {
      const [rows, setRows] = useState<readonly WavelengthDraftRow[]>([{ id: 'only', input: '260' }]);
      const [batch, setBatch] = useState<WavelengthBatchDraft>({ input: '', error: '', notice: '' });
      return <WavelengthProgramSection rows={rows} onChange={setRows} batch={batch} onBatchChange={setBatch}
        fieldErrors={{}} batchInputRef={() => {}} rowInputRef={() => () => {}} />;
    }
    render(<Harness />);
    expect(screen.getByRole('group', { name: 'Discrete acquisition estimate' })).toHaveTextContent('Wavelengths: 1');
    const batch = screen.getByRole('textbox', { name: 'Add wavelengths (nm)' });
    await user.type(batch, '280');
    await user.click(screen.getByRole('button', { name: /Add$/u }));
    expect(screen.getByRole('group', { name: 'Discrete acquisition estimate' })).toHaveTextContent('Wavelengths: 2');
    expect(screen.getByText('280 nm')).toBeInTheDocument();
  });

  it('renders 4-card optics/cycles mode and shows E1 energy alert', () => {
    const onFieldChange = vi.fn();
    function Harness() {
      const [rows, setRows] = useState<readonly WavelengthDraftRow[]>(seed);
      const [batch, setBatch] = useState<WavelengthBatchDraft>({ input: '', error: '', notice: '' });
      return (
        <WavelengthProgramSection
          rows={rows}
          onChange={setRows}
          batch={batch}
          onBatchChange={setBatch}
          fieldErrors={{}}
          batchInputRef={() => {}}
          rowInputRef={() => () => {}}
          showCycles
          opticsFields={{
            measurementMode: 'E1',
            slitBandwidthNm: 1,
            uvLampEnabled: true,
            visibleLampEnabled: true,
            lampSwitchWavelengthInput: '326',
            cycleCountInput: '3',
            cycleMode: 'Immediate',
            cycleIntervalInput: '1',
            cycleUnit: 'min',
          }}
          onFieldChange={onFieldChange}
        />
      );
    }
    render(<Harness />);
    expect(screen.getByRole('alert')).toHaveTextContent(/E1|energy/i);
    expect(screen.getByRole('group', { name: 'Discrete acquisition estimate' })).toHaveTextContent(/Wavelengths: 2.*3/);
    expect(screen.getByRole('combobox', { name: /Slit/i })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: /UV|Deuterium/i })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Cycle/i })).toHaveValue('3');
  });
});
