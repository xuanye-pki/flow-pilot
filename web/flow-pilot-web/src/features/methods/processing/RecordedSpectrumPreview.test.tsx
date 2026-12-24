import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import vectors from '../../../../../../tests/fixtures/spectral-filter-preview.json';
import transforms from '../../../../../../tests/fixtures/spectral-transform-preview.json';
import { ApiError } from '../../../infrastructure/http/apiError';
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

  it('requires an explicit preview version echo even when the old server returns success for skipped Peak', async () => {
    const header = 'X-FlowPilot-Peak-Thresholds';
    const data = {
      raw: vector.input, output: vector.expected, xUnit: vector.xUnit, yUnit: vector.yUnit,
      rawOverlayCompatible: vector.rawOverlayCompatible, issue: null,
    };
    http.POST.mockResolvedValueOnce({ data, response: new Response(null, { status: 200 }) })
      .mockResolvedValueOnce({ data, response: new Response(null, { status: 200, headers: { [header]: '1' } }) });
    const pairedSteps: ProcessingStep[] = [...steps, {
      id: sourceId, type: 'PeakTable', name: 'Peak Table', enabled: false, dependsOn: [steps[0].id],
      parameters: { threshold: '0.1000', thresholdA: '0.72', thresholdT: '98' },
    }];
    const user = userEvent.setup();
    render(<RecordedSpectrumPreview ports={ports} steps={pairedSteps} selectedId={steps[0].id} />);
    await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
    await user.click(await screen.findByRole('combobox', { name: 'Recorded spectrum' }));
    await user.click(await screen.findByRole('option', { name: /Recorded F4 test/ }));
    await user.click(screen.getByRole('button', { name: 'Calculate preview' }));
    expect(http.POST).toHaveBeenCalledWith('/api/methods/processing-preview', {
      body: { acquisitionId: sourceId, steps: pairedSteps, throughStepId: steps[0].id },
      headers: { [header]: '1' },
    });
    await screen.findByText('This server cannot preview separate peak thresholds.');
    expect(screen.queryByRole('region', { name: 'Original spectrum' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Calculate preview' }));
    expect(await screen.findByRole('region', { name: 'Original spectrum' })).toBeInTheDocument();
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

  describe('shared recorded preview fixtures', () => {
    async function renderAndCalculate(fixture: { steps: ReadonlyArray<{ parameters: object } & Omit<ProcessingStep, 'parameters'>> }) {
      const fixtureSteps: ProcessingStep[] = fixture.steps.map(step => ({
        ...step, parameters: Object.fromEntries(Object.entries(step.parameters)
          .filter((entry): entry is [string, string] => typeof entry[1] === 'string')),
      }));
      const user = userEvent.setup();
      render(<RecordedSpectrumPreview ports={ports} steps={fixtureSteps} selectedId={fixtureSteps[0].id} />);
      await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
      await user.click(await screen.findByRole('combobox', { name: 'Recorded spectrum' }));
      await user.click(await screen.findByRole('option', { name: /Recorded F4 test/ }));
      await user.click(screen.getByRole('button', { name: 'Calculate preview' }));
      expect(http.POST).toHaveBeenCalledExactlyOnceWith('/api/methods/processing-preview', {
        body: { acquisitionId: sourceId, steps: fixtureSteps, throughStepId: fixtureSteps[0].id },
      });
    }

    async function readCurve(name: string) {
      const curve = within(await screen.findByRole('region', { name }));
      return JSON.parse(curve.getByRole('status').textContent!);
    }

    it.each(['smooth-constant', 'derivative-constant', 'normalize-constant'])(
      'renders the server contract for %s without substituting or relabeling readings', async name => {
        const fixture = vectors.vectors.find(item => item.name === name)!;
        http.POST.mockResolvedValueOnce({ data: {
          raw: fixture.input, output: fixture.expected, xUnit: fixture.xUnit, yUnit: fixture.yUnit,
          rawOverlayCompatible: fixture.rawOverlayCompatible, issue: null,
        } });
        await renderAndCalculate(fixture);
        expect(await readCurve('Original spectrum')).toEqual({
          points: fixture.input, xUnit: fixture.xUnit, yUnit: fixture.yUnit,
        });
        expect(await readCurve('Processed preview')).toEqual({
          points: fixture.expected, xUnit: fixture.xUnit,
          yUnit: fixture.rawOverlayCompatible ? fixture.yUnit : `Derived scale (input ${fixture.yUnit})`,
        });
      },
    );

    it.each([
      ['invalid-width', 'Filter width must be 5, 9, 13, 19, 25, 37 or 49 points.'],
      ['invalid-normalize-target', 'Normalize target must be 0.001–100.'],
    ])('keeps original readings but no output on shared %s', async (name, message) => {
      const fixture = vectors.failures.find(item => item.name === name)!;
      const failed = fixture.steps[0];
      http.POST.mockResolvedValueOnce({ data: {
        raw: fixture.input, output: null, xUnit: 'nm', yUnit: 'A', rawOverlayCompatible: false,
        issue: { code: fixture.issueCode, stepId: failed.id, message },
      } });
      await renderAndCalculate(fixture);
      expect(await screen.findByRole('alert')).toHaveTextContent(`${failed.name}: ${message}`);
      expect(await readCurve('Original spectrum')).toEqual({ points: fixture.input, xUnit: 'nm', yUnit: 'A' });
      expect(screen.queryByRole('region', { name: 'Processed preview' })).not.toBeInTheDocument();
    });

    it('shows a refused null reading without filling it with a fabricated measurement', async () => {
      const fixture = vectors.failures.find(item => item.name === 'missing-reading')!;
      const message = 'Preview requires 1–20,000 complete, finite spectrum points.';
      http.POST.mockResolvedValueOnce({ data: {
        raw: fixture.input, output: null, xUnit: 'nm', yUnit: 'A', rawOverlayCompatible: false,
        issue: { code: fixture.issueCode, stepId: null, message },
      } });
      await renderAndCalculate(fixture);
      expect(await screen.findByRole('alert')).toHaveTextContent(message);
      expect(await readCurve('Original spectrum')).toEqual({ points: fixture.input, xUnit: 'nm', yUnit: 'A' });
      expect(screen.queryByRole('region', { name: 'Processed preview' })).not.toBeInTheDocument();
    });

    it.each(transforms.negativeVectors)('renders the shared F6 refusal $name without a derived curve', async fixture => {
      const result = fixture.http;
      if (result.retainsRaw) {
        http.POST.mockResolvedValueOnce({ data: {
          raw: fixture.input, output: null, xUnit: fixture.xUnit, yUnit: fixture.yUnit,
          rawOverlayCompatible: false, issue: { stepId: fixture.step.id, code: result.code, message: result.message },
        } });
      } else {
        http.POST.mockRejectedValueOnce(new ApiError(result.status, result.code, result.message));
      }
      await renderAndCalculate({ steps: [fixture.step] });
      const alert = await screen.findByRole('alert');
      const labels: Record<string, string> = { Interpolate: 'Interpolate', ConvertY: 'Convert Y', PeakTable: 'Peak Table' };
      expect(alert).toHaveTextContent(result.retainsRaw ? `${labels[fixture.step.type]}: ${result.message}` : result.message);
      if (result.retainsRaw) {
        expect(await readCurve('Original spectrum')).toEqual({ points: fixture.input, xUnit: fixture.xUnit, yUnit: fixture.yUnit });
      } else {
        expect(screen.queryByRole('region', { name: 'Original spectrum' })).not.toBeInTheDocument();
      }
      expect(screen.queryByRole('region', { name: 'Processed preview' })).not.toBeInTheDocument();
      expect(screen.queryByRole('table', { name: 'Detected peak features' })).not.toBeInTheDocument();
    });

    it.each([
      [404, 'PreviewSpectrumNotFound', 'The recorded spectrum was not found.'],
      [422, 'PreviewSpectrumIncomplete', 'Preview requires a complete, finite saved spectrum with no more than 20,000 points.'],
    ] as const)('uses HTTP %s for an unavailable/empty source without drawing synthetic curves', async (status, code, message) => {
      const fixture = vectors.failures.find(item => item.name === 'missing-input')!;
      expect(fixture.input).toHaveLength(0);
      // The owned HTTP reader rejects missing sources before the pure empty-input vector can be evaluated.
      http.POST.mockRejectedValueOnce(new ApiError(status, code, message));
      await renderAndCalculate(fixture);
      expect(await screen.findByRole('alert')).toHaveTextContent(message);
      expect(screen.queryByRole('region', { name: 'Processed preview' })).not.toBeInTheDocument();
      expect(screen.queryByRole('region', { name: 'Original spectrum' })).not.toBeInTheDocument();
    });
  });

  describe('converted preview X range', () => {
    const convert = { ...steps[0], type: 'ConvertX', name: 'Convert X', parameters: { unit: 'cm-1', delta: '500' } };
    const interp = { ...steps[0], id: '00000000-0000-4000-8000-000000000040',
      type: 'Interpolate', name: 'Interpolate', parameters: { start: '19230.7692', end: '20000', delta: '100' } };
    const raw = [{ x: 520, y: .6 }, { x: 510, y: .5 }, { x: 500, y: .4 }];
    const points = [
      { x: 19230.76923076923, y: .6 }, { x: 19730.76923076923, y: .4696296296296301 },
      { x: 20000, y: .4 },
    ];
    const full = { acquisitionId: sourceId, raw, output: points, xUnit: 'nm', yUnit: 'A',
      rawOverlayCompatible: false, issue: null,
      transformOutput: { xUnit: 'cm-1', yUnit: 'A', derivedGrid: true, derivedSignal: true } };
    const range = () => screen.queryByRole('group', { name: 'Preview output X range' });
    async function choose(user: ReturnType<typeof userEvent.setup>) {
      await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
      await user.click(await screen.findByRole('combobox', { name: 'Recorded spectrum' }));
      await user.click(await screen.findByRole('option', { name: /Recorded F4 test/ }));
    }
    const calc = (user: ReturnType<typeof userEvent.setup>) =>
      user.click(screen.getByRole('button', { name: 'Calculate preview' }));

    it('shows round-trip bounds and point count from the accepted converted preview, never from nominal fields', async () => {
      http.POST.mockResolvedValueOnce({ data: full });
      const user = userEvent.setup();
      const active = [convert, interp];
      const view = render(<RecordedSpectrumPreview ports={ports} steps={active} selectedId={convert.id} />);
      await choose(user);
      await calc(user);
      expect(range()).toHaveTextContent('19230.76923076923');
      expect(range()).toHaveTextContent('20000');
      expect(range()).toHaveTextContent('cm⁻¹');
      expect(range()).toHaveTextContent('3 points');
      expect(range()).not.toHaveTextContent('19230.7692 cm');
      expect(http.POST).toHaveBeenCalledExactlyOnceWith('/api/methods/processing-preview', {
        body: { acquisitionId: sourceId, steps: active, throughStepId: convert.id },
      });
      view.rerender(<RecordedSpectrumPreview ports={ports} steps={active} selectedId={interp.id} />);
      expect(range()).not.toBeInTheDocument();
      http.POST.mockResolvedValueOnce({ data: { ...full, output: null, transformOutput: null,
        issue: { stepId: interp.id, code: 'PreviewTransformExtrapolation', message: 'No extrapolation.' } } });
      await calc(user);
      expect(await screen.findByText(/No extrapolation/)).toBeVisible();
      expect(range()).not.toBeInTheDocument();
    });

    it('omits the range for a wrong source, a nonfinite/incomplete grid, missing metadata or ambiguous scope', async () => {
      const user = userEvent.setup();
      const view = render(<RecordedSpectrumPreview ports={ports} steps={[convert]} selectedId={convert.id} />);
      await choose(user);
      for (const data of [ { ...full, acquisitionId: interp.id }, { ...full, transformOutput: null },
        { ...full, transformOutput: { ...full.transformOutput, xUnit: '' } },
        { ...full, output: [] }, { ...full, output: [points[0]] }, { ...full, output: [...points].reverse() },
        { ...full, output: [{ ...points[0], y: null }, ...points.slice(1)] },
        { ...full, output: [points[0], { ...points[1], x: Infinity }, points[2]] },
        { ...full, output: [points[0], points[2], points[1]] },
      ]) {
        http.POST.mockResolvedValueOnce({ data });
        await calc(user);
        expect(range()).not.toBeInTheDocument();
      }
      http.POST.mockResolvedValueOnce({ data: full });
      view.rerender(<RecordedSpectrumPreview ports={ports} steps={[convert, { ...interp, id: convert.id }]} selectedId={convert.id} />);
      await calc(user);
      expect(range()).not.toBeInTheDocument();
    });
  });

  describe('verified reference provenance', () => {
    const refAcquisition = 'abcdef00-0000-4000-8000-000000000001';
    const refArtifact = 'abcdef00-0000-4000-8000-000000000002';
    const firstId = 'abcdef00-0000-4000-8000-000000000003';
    const secondId = 'abcdef00-0000-4000-8000-000000000004';
    const digest = 'a'.repeat(64);
    const pin = { referenceAcquisitionId: refAcquisition.toUpperCase(), referenceArtifactId: refArtifact,
      referenceFormatId: 'sp.v1', referenceSha256: digest };
    const configured: ProcessingStep[] = [firstId, secondId].map((id, index) => ({
      id, name: 'Repeated reference', type: 'Difference', enabled: true, dependsOn: [],
      parameters: { ...pin, autoFactor: 'false', factor: index === 0 ? '2.123456789012345' : '1' },
    }));
    // Same artifact and duplicate step name, deliberately reversed response order.
    const evidence = [secondId, firstId].map((stepId, index) => ({
      stepId, acquisitionId: refAcquisition, artifactId: refArtifact, formatId: pin.referenceFormatId,
      contentSha256: digest, differenceFactor: index === 0 ? 1 : 2.123456789012345,
    }));
    const preview = { acquisitionId: sourceId, raw: vector.input, output: vector.expected,
      xUnit: 'nm', yUnit: 'A', rawOverlayCompatible: true, issue: null, references: evidence };
    const group = (id: string) => screen.getByRole('group', { name: 'Verified reference for step ' + id });
    const calc = (user: ReturnType<typeof userEvent.setup>) => user.click(screen.getByRole('button', { name: 'Calculate preview' }));
    async function setupPreview() {
      const user = userEvent.setup();
      const renderPreview = (current: ProcessingStep[]) =>
        <RecordedSpectrumPreview ports={ports} steps={current} selectedId={firstId} />;
      const ui = render(renderPreview(configured));
      await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
      await user.click(await screen.findByRole('combobox', { name: 'Recorded spectrum' }));
      await user.click(await screen.findByRole('option', { name: /Recorded F4 test/ }));
      await user.click(screen.getByRole('combobox', { name: 'Preview scope' }));
      await user.click(screen.getByRole('option', { name: 'Final chain' }));
      return { ...ui, user, renderPreview };
    }

    it('binds returned evidence to its stable step instead of the name, order or current edited configuration', async () => {
      http.POST.mockResolvedValueOnce({ data: preview });
      const { user, rerender, renderPreview } = await setupPreview();
      await calc(user);
      expect(group(firstId)).toHaveTextContent('Step ID: ' + firstId);
      expect(group(firstId)).toHaveTextContent('Factor: 2.123456789012345');
      expect(group(secondId)).toHaveTextContent('Factor: 1');
      expect(group(secondId)).not.toHaveTextContent('Repeated reference');
      for (const id of [firstId, secondId]) {
        expect(group(id)).toHaveTextContent('Acquisition: ' + refAcquisition);
        expect(group(id)).toHaveTextContent('Artifact: ' + refArtifact);
        expect(group(id)).toHaveTextContent('Format ID: sp.v1');
        expect(group(id)).toHaveTextContent('SHA-256: ' + digest);
      }
      const renamed = [{ ...configured[0], name: 'Renamed after preview' }, configured[1]];
      rerender(renderPreview(renamed));
      expect(screen.queryByRole('group', { name: /Verified reference for step/ })).not.toBeInTheDocument();
      expect(http.POST).toHaveBeenCalledTimes(1);

      http.POST.mockResolvedValueOnce({ data: preview });
      await calc(user);
      expect(group(firstId)).not.toHaveTextContent('Renamed after preview');
      expect(group(firstId)).toHaveTextContent('Verified reference: Difference');
      expect(group(secondId)).toHaveTextContent('Verified reference: Difference');
    });

    it('does not imply verification for failed, empty, mismatched or out-of-scope evidence', async () => {
      const { user, renderPreview, rerender } = await setupPreview();
      const returned = [
        { ...preview, output: null, issue: { stepId: firstId, code: 'PreviewReferenceChanged', message: 'Pin changed.' } },
        { ...preview, output: [] },
        { ...preview, references: [] },
        { ...preview, acquisitionId: refAcquisition },
        { ...preview, references: [{ ...evidence[1], artifactId: secondId }, { ...evidence[0], stepId: refArtifact }] },
        { ...preview, references: [evidence[1], evidence[1]] },
        { ...preview, references: [{ ...evidence[1], differenceFactor: null }] },
        { ...preview, references: [{ ...evidence[1], differenceFactor: undefined }] },
      ];
      for (const data of returned) {
        http.POST.mockResolvedValueOnce({ data });
        await calc(user);
        expect(screen.queryByText(/Verified reference:/)).not.toBeInTheDocument();
      }
      await user.click(screen.getByRole('combobox', { name: 'Preview scope' }));
      await user.click(screen.getByRole('option', { name: 'Up to selected step' }));
      http.POST.mockResolvedValueOnce({ data: { ...preview, references: [evidence[0]] } });
      await calc(user);
      expect(screen.queryByText(/Verified reference:/)).not.toBeInTheDocument();

      rerender(renderPreview([configured[0], { ...configured[1], id: firstId }]));
      http.POST.mockResolvedValueOnce({ data: { ...preview, references: [evidence[1]] } });
      await calc(user);
      expect(screen.queryByText(/Verified reference:/)).not.toBeInTheDocument();
    });

    it('shows valid Arithmetic evidence without a factor and rejects a factor attributed to it', async () => {
      const { user, rerender, renderPreview } = await setupPreview();
      const arithmetic = { ...configured[0], type: 'Arithmetic', parameters: { ...pin, operator: '-', operand: 'Reference' } };
      rerender(renderPreview([arithmetic]));
      http.POST.mockResolvedValueOnce({ data: { ...preview, references: [evidence[1]] } });
      await calc(user);
      expect(screen.queryByText(/Verified reference:/)).not.toBeInTheDocument();

      http.POST.mockResolvedValueOnce({ data: { ...preview, references: [{ ...evidence[1], differenceFactor: null }] } });
      await calc(user);
      expect(group(firstId)).toHaveTextContent('Verified reference: Arithmetic');
      expect(group(firstId)).not.toHaveTextContent('Factor:');
    });
  });

  it('ignores a stale recorded preview response after switching steps', async () => {
    const secondStep: ProcessingStep = {
      ...steps[0],
      id: '00000000-0000-4000-8000-000000000041',
      name: 'Second step',
    };
    const bothSteps = [steps[0], secondStep];
    let resolveFirst: (value: object) => void = () => {};
    http.POST
      .mockReturnValueOnce(new Promise((settle) => { resolveFirst = settle; }))
      .mockResolvedValueOnce({
        data: {
          raw: vector.input,
          output: [{ x: 500, y: 0.42 }],
          xUnit: vector.xUnit,
          yUnit: vector.yUnit,
          rawOverlayCompatible: true,
          issue: null,
        },
      });

    const user = userEvent.setup();
    const view = render(<RecordedSpectrumPreview ports={ports} steps={bothSteps} selectedId={steps[0].id} />);
    await user.click(screen.getByRole('button', { name: 'Choose recorded spectrum' }));
    await user.click(await screen.findByRole('combobox', { name: 'Recorded spectrum' }));
    await user.click(await screen.findByRole('option', { name: /Recorded F4 test/ }));

    await user.click(screen.getByRole('button', { name: 'Calculate preview' }));
    expect(screen.getByRole('button', { name: 'Calculating…' })).toBeDisabled();

    // Switch selected step while the first request is still pending
    view.rerender(<RecordedSpectrumPreview ports={ports} steps={bothSteps} selectedId={secondStep.id} />);
    const calcButton = screen.getByRole('button', { name: 'Calculate preview' });
    expect(calcButton).toBeEnabled();

    await user.click(calcButton);
    const curve = () => JSON.parse(within(screen.getByRole('region', { name: 'Processed preview' })).getByRole('status').textContent!);
    await screen.findByRole('region', { name: 'Processed preview' });
    expect(curve().points).toEqual([{ x: 500, y: 0.42 }]);

    // Late response from the first step arrives and must be ignored
    resolveFirst({
      data: {
        raw: vector.input,
        output: [{ x: 999, y: 9.99 }],
        xUnit: vector.xUnit,
        yUnit: vector.yUnit,
        rawOverlayCompatible: true,
        issue: null,
      },
    });
    await Promise.resolve();
    expect(curve().points).toEqual([{ x: 500, y: 0.42 }]);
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
