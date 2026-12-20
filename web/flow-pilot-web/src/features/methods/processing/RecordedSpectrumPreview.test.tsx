import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import vectors from '../../../../../../tests/fixtures/spectral-filter-preview.json';
import transforms from '../../../../../../tests/fixtures/spectral-transform-preview.json';
import { RecordedSpectrumPreview, type RecordedSpectrumPreviewPorts } from './RecordedSpectrumPreview';
import type { ProcessingStep } from './processingChains';

const http = vi.hoisted(() => ({ POST: vi.fn() }));
vi.mock('../../../infrastructure/http/client', () => ({ createApiClient: () => http }));
const ports: RecordedSpectrumPreviewPorts = {
  listSources: vi.fn(),
  renderCurve: ({ name, points, xUnit, yUnit, highlight }) => <section aria-label={name}>
    <output>{JSON.stringify({ points, xUnit, yUnit, highlight })}</output>
  </section>,
};

describe('Recorded spectrum preview', () => {
  const vector = vectors.vectors.find((item) => item.name === 'derivative-descending-1')!;
  const sourceId = '00000000-0000-4000-8000-000000000039';
  const steps: ProcessingStep[] = vector.steps.map((step) => ({
    ...step, parameters: Object.fromEntries(Object.entries(step.parameters).filter((entry): entry is [string, string] => typeof entry[1] === 'string')),
  }));

  beforeEach(() => {
    vi.resetAllMocks();
    vi.mocked(ports.listSources).mockResolvedValue([{
      acquisitionId: sourceId, label: 'Recorded F4 test', createdAtUtc: '2026-12-01T00:00:00Z',
    }]);
  });

  it('uses shared vector values without recalculating or relabeling raw readings and hides stale data after editing', async () => {
    http.POST.mockResolvedValue({ data: {
      raw: vector.input, output: vector.expected, xUnit: vector.xUnit, yUnit: vector.yUnit,
      rawOverlayCompatible: vector.rawOverlayCompatible, issue: null,
    } });
    const user = userEvent.setup();
    const { rerender } = render(<RecordedSpectrumPreview ports={ports} steps={steps} selectedId={steps[0].id} />);
    expect(http.POST).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
    await user.click(await screen.findByRole('combobox', { name: 'Recorded spectrum' }));
    await user.click(await screen.findByRole('option', { name: /Recorded F4 test/ }));
    await user.click(screen.getByRole('button', { name: 'Calculate preview' }));
    expect(http.POST).toHaveBeenCalledWith('/api/methods/processing-preview', {
      body: { acquisitionId: sourceId, steps, throughStepId: steps[0].id },
    });
    const curve = (key: string) => JSON.parse(within(screen.getByRole('region', { name: key })).getByRole('status').textContent!);
    await screen.findByText(/Derivative changes the ordinate scale/);
    expect(curve('Original spectrum')).toEqual({
      points: vector.input,
      xUnit: vector.xUnit, yUnit: vector.yUnit,
    });
    expect(curve('Processed preview').points).toEqual(vector.expected);
    rerender(<RecordedSpectrumPreview ports={ports} steps={[{ ...steps[0], parameters: { width: '13', order: '1' } }]} selectedId={steps[0].id} />);
    expect(screen.queryByRole('region', { name: 'Processed preview' })).not.toBeInTheDocument();
  });

  it('does not relabel peaks or pass rounded labels to the chart marker', async () => {
    const xTransform = transforms.positiveVectors.find(item => item.name === 'nm-reciprocal')!;
    const feature = { x: 202.000049, y: 0.400014567, kind: 'Peak', position: 'CurrentGridPoint' };
    const prefix = { raw: xTransform.input, output: [{ x: feature.x, y: feature.y }], xUnit: 'nm', yUnit: 'A',
      rawOverlayCompatible: true, issue: null,
      transformOutput: { xUnit: 'nm', yUnit: 'A', derivedGrid: true, derivedSignal: true },
      peakTable: { stepId: sourceId, basis: { xUnit: 'nm', yUnit: 'A', derivedGrid: true, derivedSignal: true },
        rows: [feature], canHighlight: true, xDecimals: 1, yDecimals: 4 },
    };
    http.POST.mockResolvedValueOnce({ data: prefix }).mockResolvedValueOnce({ data: {
      ...prefix, output: xTransform.displayOutput, rawOverlayCompatible: false,
      transformOutput: { ...prefix.transformOutput, xUnit: 'cm-1', yUnit: '%T' },
      peakTable: { ...prefix.peakTable, canHighlight: false },
    } });
    const user = userEvent.setup();
    render(<RecordedSpectrumPreview ports={ports} steps={[{ ...steps[0], id: sourceId, type: 'PeakTable' }]} selectedId={sourceId} />);
    await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
    await user.click(await screen.findByRole('combobox', { name: 'Recorded spectrum' }));
    await user.click(await screen.findByRole('option', { name: /Recorded F4 test/ }));
    await user.click(screen.getByRole('button', { name: 'Calculate preview' }));
    const display = within(await screen.findByRole('table', { name: 'Detected peak features' }));
    expect(display.getByRole('cell', { name: '202.0' })).toBeInTheDocument();
    await user.click(display.getByRole('cell', { name: 'Peak' }));
    const curve = (name: string) => JSON.parse(within(screen.getByRole('region', { name })).getByRole('status').textContent!);
    expect(curve('Processed preview').highlight).toEqual({ x: feature.x, y: feature.y });
    expect(curve('Original spectrum').highlight).toBeUndefined();
    await user.click(screen.getByRole('combobox', { name: 'Preview scope' }));
    await user.click(screen.getByRole('option', { name: 'Final chain' }));
    await user.click(screen.getByRole('button', { name: 'Calculate preview' }));
    await screen.findByText(/Preview through Peak Table/);
    expect(screen.getByRole('columnheader', { name: 'Abscissa (nm)' })).toBeInTheDocument();
    expect(curve('Processed preview')).toMatchObject({ xUnit: 'cm⁻¹', yUnit: '%T' });
    expect(curve('Processed preview').highlight).toBeUndefined();
    expect(screen.queryByText(/Derivative changes/)).not.toBeInTheDocument();
  });

  it('uses projected significant figures without merging equal display labels or moving raw highlights', async () => {
    const features = [ { x: 508, y: .742138539 }, { x: 513, y: .740509498 } ];
    const basis = { xUnit: 'nm', yUnit: 'A', derivedGrid: false, derivedSignal: false };
    http.POST.mockResolvedValue({ data: {
      raw: features, output: features, ...basis, rawOverlayCompatible: true, issue: null,
      peakTable: { stepId: sourceId, basis, rows: features.map(feature => ({
        ...feature, kind: 'Peak', position: 'CurrentGridPoint',
      })), canHighlight: true, xDecimals: 1, yDecimals: 4, xSignificantFigures: 2 },
    } });
    const user = userEvent.setup();
    render(<RecordedSpectrumPreview ports={ports} selectedId={sourceId} steps={[
      { ...steps[0], id: sourceId, type: 'PeakTable' },
    ]} />);
    await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
    await user.click(await screen.findByRole('combobox', { name: 'Recorded spectrum' }));
    await user.click(await screen.findByRole('option', { name: /Recorded F4 test/ }));
    await user.click(screen.getByRole('button', { name: 'Calculate preview' }));
    const table = within(await screen.findByRole('table', { name: 'Detected peak features' }));
    expect(table.getAllByRole('cell', { name: '510' })).toHaveLength(2);
    const rows = table.getAllByRole('row').slice(1);
    const chart = within(screen.getByRole('region', { name: 'Processed preview' }));
    for (const [index, row] of rows.entries()) {
      row.focus();
      await user.keyboard(index === 0 ? '{Enter}' : ' ');
      expect(JSON.parse(chart.getByRole('status').textContent!).highlight).toEqual(features[index]);
    }
  });

  it('has an explicit empty state without making a synthetic preview', async () => {
    vi.mocked(ports.listSources).mockResolvedValue([]);
    const user = userEvent.setup();
    render(<RecordedSpectrumPreview ports={ports} steps={steps} selectedId={steps[0].id} />);
    await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
    expect(await screen.findByText(/No complete saved scans/)).toBeInTheDocument();
    expect(http.POST).not.toHaveBeenCalled();
  });
});
