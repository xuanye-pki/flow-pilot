import { FormTextField } from '../../../shared/ui/form';
import { useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import Alert from '@mui/material/Alert';
import { Table, TableBody, TableCell, TableContainer, TableHead, TableRow } from '@mui/material';
import Button from '@mui/material/Button';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { createApiClient } from '../../../infrastructure/http/client';
import { requireData } from '../../../infrastructure/http/apiError';
import type { components } from '../../../infrastructure/http/generated/schema';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import type { ProcessingStep } from './processingChains';
import { referenceRequired } from './ProcessingReferenceField';
import { formatPeakNumber } from './peakTablePrecision';
import { hasPeakThresholdPair, peakThresholdHeaders, peakThresholdVersionHeader } from './peakThresholdPair';

type PreviewResponse = components['schemas']['MethodProcessingPreviewResponse'];
type PreviewPoint = components['schemas']['SpectralPreviewPoint'];
const api = createApiClient();
export type RecordedSource = { acquisitionId: string; label: string; createdAtUtc: string };
export type RecordedSourcePage = { sources: RecordedSource[]; nextOffset: number | null };
export type ReferencePin = {
  referenceAcquisitionId: string;
  referenceArtifactId: string;
  referenceFormatId: string;
  referenceSha256: string;
};
type Curve = { name: string; points: PreviewPoint[]; xUnit: string; yUnit: string; highlight?: { x: number; y: number } };
const displayUnit = (unit: string) => unit === 'cm-1' ? 'cm⁻¹' : unit === 'um' ? 'µm' : unit;
const sameId = (left: string | undefined, right: string | undefined) =>
  !!left && !!right && left.toLowerCase() === right.toLowerCase();

function convertedGridBounds(points: PreviewResponse['output'], metadata: PreviewResponse['transformOutput']) {
  // This route sends the complete resampled grid, including its exact ascending endpoints.
  if (!metadata?.derivedGrid || metadata.derivedSignal !== true ||
    !['nm', 'cm-1', 'um', 'Å'].includes(metadata.xUnit) || !['A', '%T'].includes(metadata.yUnit) ||
    !points || points.length < 2 || !points.every((point, index) => point && point.x > 0 &&
      Number.isFinite(point.x) && Number.isFinite(point.y) && (index === 0 || point.x > points[index - 1].x))) return;
  return { start: points[0].x, end: points[points.length - 1].x, unit: displayUnit(metadata.xUnit), count: points.length };
}

export interface RecordedSpectrumPreviewPorts {
  listSources: () => Promise<RecordedSource[]>;
  listReferencePage?: (offset: number, signal?: AbortSignal) => Promise<RecordedSourcePage>;
  readReferencePin?: (acquisitionId: string, signal?: AbortSignal) => Promise<ReferencePin | null>;
  renderCurve: (curve: Curve) => ReactNode;
}

function PeakTableViewport({ children }: { children: ReactNode }) {
  const container = useRef<HTMLDivElement>(null);
  const [overflow, setOverflow] = useState(false);
  useLayoutEffect(() => {
    const viewport = container.current;
    if (!viewport) return;
    const checkOverflow = () => setOverflow(viewport.scrollWidth > viewport.clientWidth);
    checkOverflow();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(checkOverflow);
    observer.observe(viewport);
    if (viewport.firstElementChild) observer.observe(viewport.firstElementChild);
    return () => observer.disconnect();
  }, []);
  return <TableContainer ref={container} role={overflow ? 'region' : undefined}
    aria-label={overflow ? 'Scroll detected peak features' : undefined}
    tabIndex={overflow ? 0 : undefined}
    sx={{ '&:focus-visible': { outline: '2px solid var(--wb-accent)', outlineOffset: -2 } }}>
    {children}
  </TableContainer>;
}

export function RecordedSpectrumPreview({ steps, selectedId, ports }: {
  steps: ProcessingStep[]; selectedId?: string; ports: RecordedSpectrumPreviewPorts;
}) {
  const [sources, setSources] = useState<RecordedSource[] | null>(null);
  const [acquisitionId, setAcquisitionId] = useState('');
  const [view, setView] = useState<'step' | 'final'>('step');
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState('');
  const [running, setRunning] = useState(false);
  const [preview, setPreview] = useState<{ key: string; data?: PreviewResponse; error?: string }>();
  const [highlighted, setHighlighted] = useState<{ key: string; row: number }>();
  const requestTokenRef = useRef(0);
  const loadTokenRef = useRef(0);
  const body = { acquisitionId, steps, throughStepId: view === 'step' ? selectedId : undefined };
  const key = JSON.stringify(body);
  const displayed = preview?.key === key ? preview : undefined;

  useLayoutEffect(() => () => {
    loadTokenRef.current += 1;
  }, []);

  useLayoutEffect(() => {
    requestTokenRef.current += 1;
    setRunning(false);
    return () => {
      requestTokenRef.current += 1;
    };
  }, [key]);

  async function load() {
    const token = ++loadTokenRef.current;
    setLoading(true);
    setLoadError('');
    try {
      const loaded = await ports.listSources();
      if (loadTokenRef.current === token) setSources(loaded);
    } catch (error) {
      if (loadTokenRef.current === token)
        setLoadError(error instanceof Error ? error.message : 'Could not load recorded spectra.');
    } finally {
      if (loadTokenRef.current === token) setLoading(false);
    }
  }

  async function calculate() {
    const token = ++requestTokenRef.current;
    const requestKey = key;
    setRunning(true);
    setPreview(undefined);
    setHighlighted(undefined);
    try {
      const usesThresholdPair = steps.some(hasPeakThresholdPair);
      const { data, response } = await api.POST('/api/methods/processing-preview', usesThresholdPair
        ? { body, headers: peakThresholdHeaders }
        : { body });
      if (usesThresholdPair && response?.headers.get(peakThresholdVersionHeader) !== '1') {
        throw new Error('This server cannot preview separate peak thresholds.');
      }
      if (requestTokenRef.current === token) setPreview({ key: requestKey, data: requireData(data) });
    } catch (error) {
      if (requestTokenRef.current === token)
        setPreview({ key: requestKey, error: error instanceof Error ? error.message : 'Spectrum preview failed.' });
    } finally {
      if (requestTokenRef.current === token) setRunning(false);
    }
  }

  return <Stack spacing={1} sx={{ minWidth: 0 }}>
    <Typography variant="caption" color="text.secondary">Uses a saved measurement. This preview is not a formal result.</Typography>
    {sources === null ? <Button variant="outlined" size="small" disabled={loading} onClick={() => void load()}>
      {loading ? 'Loading…' : 'Choose recorded spectrum'}
    </Button> : sources.length === 0 ? <Typography variant="caption" color="text.secondary">
      No complete saved scans among the 50 newest acquisitions.
    </Typography> : <>
      <FormTextField select size="small" label="Recorded spectrum" value={acquisitionId}
        onChange={(event) => setAcquisitionId(event.target.value)} sx={formControlSx}>
        <MenuItem value="" disabled>Select…</MenuItem>
        {sources.map((source) => <MenuItem key={source.acquisitionId} value={source.acquisitionId}
          sx={{ whiteSpace: 'normal', overflowWrap: 'anywhere' }}>
          {source.label} · {new Date(source.createdAtUtc).toLocaleString()}
        </MenuItem>)}
      </FormTextField>
      <FormTextField select size="small" label="Preview scope" value={view}
        onChange={(event) => setView(event.target.value === 'final' ? 'final' : 'step')} sx={formControlSx}>
        <MenuItem value="step">Up to selected step</MenuItem>
        <MenuItem value="final">Final chain</MenuItem>
      </FormTextField>
      <Button size="small" variant="outlined" disabled={!acquisitionId || running} onClick={() => void calculate()}>
        {running ? 'Calculating…' : 'Calculate preview'}
      </Button>
    </>}
    {loadError && <Alert severity="error">{loadError}</Alert>}
    {displayed?.error && <Alert severity="error">{displayed.error}</Alert>}
    {displayed?.data && (() => {
      const { data } = displayed;
      const failedStep = steps.find(step => step.id === data.issue?.stepId);
      const output = data.transformOutput;
      const peak = data.peakTable;
      const selectedRow = highlighted?.key === key ? highlighted.row : undefined;
      const feature = peak?.canHighlight && selectedRow !== undefined ? peak.rows[selectedRow] : undefined;
      const foundStep = steps.find(step => step.id === peak?.stepId);
      const throughStepId = body.throughStepId;
      const evaluatedSteps = throughStepId == null ? steps :
        steps.filter(step => sameId(step.id, throughStepId)).length === 1
          ? steps.slice(0, steps.findIndex(step => sameId(step.id, throughStepId)) + 1) : [];
      // The displayed response already matches the full current request key. Only report evidence
      // the Server returned for a unique matching step in that successful preview.
      const fromCurrentSource = !data.issue && sameId(data.acquisitionId, acquisitionId);
      const references = fromCurrentSource && data.output?.length ? (data.references ?? []) : [];
      const convertedBounds = fromCurrentSource && evaluatedSteps.some(step => step.enabled && step.type === 'ConvertX')
        ? convertedGridBounds(data.output, output) : undefined;
      return <>
        {data.issue && <Alert severity="warning">
          {failedStep ? `${failedStep.name}: ` : ''}
          {data.issue.message}
        </Alert>}
        {references.map(reference => {
          const matching = steps.filter(step => sameId(step.id, reference.stepId));
          const [step] = matching;
          if (matching.length !== 1 || !evaluatedSteps.includes(step) || !step.enabled ||
            !referenceRequired(step.type, step.parameters) ||
            references.filter(candidate => sameId(candidate.stepId, reference.stepId)).length !== 1 ||
            !sameId(reference.acquisitionId, step.parameters.referenceAcquisitionId) ||
            !sameId(reference.artifactId, step.parameters.referenceArtifactId) ||
            !reference.formatId || reference.formatId !== step.parameters.referenceFormatId ||
            !reference.contentSha256 || reference.contentSha256 !== step.parameters.referenceSha256 ||
            (step.type === 'Difference' ? !Number.isFinite(reference.differenceFactor) : reference.differenceFactor != null)) return null;
          const name = step.name.trim();
          const label = name && steps.filter(candidate => candidate.name.trim() === name).length === 1 ? name : '';
          return <Stack key={reference.stepId} role="group" aria-label={`Verified reference for step ${reference.stepId}`}
            spacing={0.25} sx={{ overflowWrap: 'anywhere', borderLeft: '2px solid var(--wb-rule)', pl: 1 }}>
            <Typography variant="subtitle2">Verified reference:{label && ` ${label}`}</Typography>
            <Typography variant="caption">Step ID: {reference.stepId}</Typography>
            <Typography variant="caption" color="text.secondary">Acquisition: {reference.acquisitionId}</Typography>
            <Typography variant="caption" color="text.secondary">Artifact: {reference.artifactId}</Typography>
            <Typography variant="caption" color="text.secondary">Format ID: {reference.formatId}</Typography>
            <Typography variant="caption" color="text.secondary">SHA-256: {reference.contentSha256}</Typography>
            {reference.differenceFactor != null && <Typography variant="caption" color="text.secondary">
              Factor: {String(reference.differenceFactor)}
            </Typography>}
          </Stack>;
        })}
        {data.output && <>
          {convertedBounds && <Stack spacing={0.25} role="group" aria-label="Preview output X range"
            sx={{ overflowWrap: 'anywhere' }}>
            <Typography variant="caption" color="text.secondary">Preview output X range · {view === 'step' ? 'Up to selected step' : 'Final chain'}</Typography>
            <Typography variant="caption">Start: {String(convertedBounds.start)} {convertedBounds.unit}</Typography>
            <Typography variant="caption">End: {String(convertedBounds.end)} {convertedBounds.unit} · {convertedBounds.count} points</Typography>
          </Stack>}
          {!output && !data.rawOverlayCompatible && <Typography variant="caption" color="text.secondary">
            Derivative changes the ordinate scale, so the curves use separate axes. Preview scales by the first sampling interval in recorded point order.
          </Typography>}
          {output && (output.derivedGrid || output.derivedSignal) && <Typography variant="caption" color="text.secondary">
            {output.derivedGrid ? 'Resampled preview grid. Coordinates are derived, not additional measurements.' :
              'Transformed signal on the recorded coordinate grid.'}
          </Typography>}
          {ports.renderCurve({ name: 'Processed preview', points: data.output, xUnit: displayUnit(output?.xUnit ?? data.xUnit),
            yUnit: output?.yUnit ?? (data.rawOverlayCompatible ? data.yUnit : `Derived scale (input ${data.yUnit})`),
            highlight: feature ? { x: feature.x, y: feature.y } : undefined })}
        </>}
        {peak && <Stack spacing={0.5} sx={{ minWidth: 0 }}>
          <Typography variant="subtitle2">Detected features · {foundStep?.name ?? 'Peak Table'}</Typography>
          <Typography variant="caption" color="text.secondary">
            {peak.basis.derivedGrid ? 'This table uses a resampled grid; its points are not new measurements.' :
              'This table uses the coordinate grid at the detection step.'}
            {!peak.canHighlight && ' Preview through Peak Table to highlight a feature on its own curve.'}
          </Typography>
          {peak.rows.length === 0 ? <Typography variant="body2">No matching peaks or bases.</Typography> :
            <PeakTableViewport><Table aria-label="Detected peak features" size="small">
              <TableHead><TableRow><TableCell>#</TableCell><TableCell>Type</TableCell>
                <TableCell align="right">Abscissa ({displayUnit(peak.basis.xUnit)})</TableCell>
                <TableCell align="right">Ordinate ({peak.basis.yUnit})</TableCell>
                <TableCell>Position</TableCell>
              </TableRow></TableHead>
              <TableBody>{peak.rows.map((row, index) => {
                const selected = selectedRow === index;
                const toggle = () => setHighlighted(selected ? undefined : { key, row: index });
                return <TableRow key={index} aria-selected={selected} selected={selected} hover={peak.canHighlight}
                  tabIndex={peak.canHighlight ? 0 : undefined} onClick={peak.canHighlight ? toggle : undefined}
                  onKeyDown={event => {
                    if (peak.canHighlight && (event.key === 'Enter' || event.key === ' ')) {
                      event.preventDefault(); toggle();
                    }
                  }}>
                  <TableCell>{index + 1}</TableCell><TableCell>{row.kind}</TableCell>
                  <TableCell align="right" sx={{ whiteSpace: 'nowrap' }}>{formatPeakNumber(row.x, peak.xDecimals, peak.xSignificantFigures)}</TableCell>
                  <TableCell align="right" sx={{ whiteSpace: 'nowrap' }}>{formatPeakNumber(row.y, peak.yDecimals, peak.ySignificantFigures)}</TableCell>
                  <TableCell>{row.position === 'QuadraticEstimate' ? 'Quadratic estimate' : 'Current grid point'}</TableCell>
                </TableRow>;
              })}</TableBody>
            </Table></PeakTableViewport>}
          {feature && <Button size="small" onClick={() => setHighlighted(undefined)}>Clear highlight</Button>}
        </Stack>}
        {ports.renderCurve({ name: 'Original spectrum', points: data.raw, xUnit: displayUnit(data.xUnit), yUnit: data.yUnit })}
      </>;
    })()}
  </Stack>;
}
