import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import vectors from '../../../../../../tests/fixtures/spectral-filter-preview.json';
import { RecordedSpectrumPreview, type RecordedSpectrumPreviewPorts } from './RecordedSpectrumPreview';
import type { ProcessingStep } from './processingChains';

const http = vi.hoisted(() => ({ POST: vi.fn() }));
vi.mock('../../../infrastructure/http/client', () => ({ createApiClient: () => http }));
const ports: RecordedSpectrumPreviewPorts = {
  listSources: vi.fn(),
  renderCurve: ({ name, points, xUnit, yUnit }) => <section aria-label={name}>
    <output>{JSON.stringify({ points, xUnit, yUnit })}</output>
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

  it('has an explicit empty state without making a synthetic preview', async () => {
    vi.mocked(ports.listSources).mockResolvedValue([]);
    const user = userEvent.setup();
    render(<RecordedSpectrumPreview ports={ports} steps={steps} selectedId={steps[0].id} />);
    await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
    expect(await screen.findByText(/No complete saved scans/)).toBeInTheDocument();
    expect(http.POST).not.toHaveBeenCalled();
  });
});
