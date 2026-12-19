import { useState, type ReactNode } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { createApiClient } from '../../../infrastructure/http/client';
import { requireData } from '../../../infrastructure/http/apiError';
import type { components } from '../../../infrastructure/http/generated/schema';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import type { ProcessingStep } from './processingChains';

type PreviewResponse = components['schemas']['MethodProcessingPreviewResponse'];
type PreviewPoint = components['schemas']['SpectralPreviewPoint'];
const api = createApiClient();
export type RecordedSource = { acquisitionId: string; label: string; createdAtUtc: string };
export type ReferencePin = {
  referenceAcquisitionId: string;
  referenceArtifactId: string;
  referenceFormatId: string;
  referenceSha256: string;
};
type Curve = { name: string; points: PreviewPoint[]; xUnit: string; yUnit: string };

export interface RecordedSpectrumPreviewPorts {
  listSources: () => Promise<RecordedSource[]>;
  readReferencePin?: (acquisitionId: string) => Promise<ReferencePin | null>;
  renderCurve: (curve: Curve) => ReactNode;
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
  const body = { acquisitionId, steps, throughStepId: view === 'step' ? selectedId : undefined };
  const key = JSON.stringify(body);
  const displayed = preview?.key === key ? preview : undefined;

  async function load() {
    setLoading(true);
    setLoadError('');
    try {
      setSources(await ports.listSources());
    } catch (error) {
      setLoadError(error instanceof Error ? error.message : 'Could not load recorded spectra.');
    } finally { setLoading(false); }
  }

  async function calculate() {
    setRunning(true);
    setPreview(undefined);
    try {
      const { data } = await api.POST('/api/methods/processing-preview', { body });
      setPreview({ key, data: requireData(data) });
    } catch (error) {
      setPreview({ key, error: error instanceof Error ? error.message : 'Spectrum preview failed.' });
    } finally { setRunning(false); }
  }

  return <Stack spacing={1} sx={{ minWidth: 0 }}>
    <Typography variant="caption" color="text.secondary">Uses a saved measurement. This preview is not a formal result.</Typography>
    {sources === null ? <Button variant="outlined" size="small" disabled={loading} onClick={() => void load()}>
      {loading ? 'Loading…' : 'Choose recorded spectrum'}
    </Button> : sources.length === 0 ? <Typography variant="caption" color="text.secondary">
      No complete saved scans among the 50 newest acquisitions.
    </Typography> : <>
      <TextField select size="small" label="Recorded spectrum" value={acquisitionId}
        onChange={(event) => setAcquisitionId(event.target.value)} sx={formControlSx}>
        <MenuItem value="" disabled>Select…</MenuItem>
        {sources.map((source) => <MenuItem key={source.acquisitionId} value={source.acquisitionId}
          sx={{ whiteSpace: 'normal', overflowWrap: 'anywhere' }}>
          {source.label} · {new Date(source.createdAtUtc).toLocaleString()}
        </MenuItem>)}
      </TextField>
      <TextField select size="small" label="Preview scope" value={view}
        onChange={(event) => setView(event.target.value === 'final' ? 'final' : 'step')} sx={formControlSx}>
        <MenuItem value="step">Up to selected step</MenuItem>
        <MenuItem value="final">Final chain</MenuItem>
      </TextField>
      <Button size="small" variant="outlined" disabled={!acquisitionId || running} onClick={() => void calculate()}>
        {running ? 'Calculating…' : 'Calculate preview'}
      </Button>
    </>}
    {loadError && <Alert severity="error">{loadError}</Alert>}
    {displayed?.error && <Alert severity="error">{displayed.error}</Alert>}
    {displayed?.data && (() => {
      const { data } = displayed;
      const failedStep = steps.find(step => step.id === data.issue?.stepId);
      return <>
        {data.issue && <Alert severity="warning">
          {failedStep ? `${failedStep.name}: ` : ''}
          {data.issue.message}
        </Alert>}
        {data.references?.map(reference => <Stack key={reference.stepId} spacing={0.25}>
          <Typography variant="caption" sx={{ overflowWrap: 'anywhere' }}>
            Verified reference: {reference.artifactId}{reference.differenceFactor == null ? '' : ` · Factor ${reference.differenceFactor.toPrecision(8)}`}
          </Typography>
          <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>{reference.formatId} · SHA-256: {reference.contentSha256}</Typography>
        </Stack>)}
        {data.output && <>
          {!data.rawOverlayCompatible && <Typography variant="caption" color="text.secondary">
            Derivative changes the ordinate scale, so the curves use separate axes. Preview scales by the first sampling interval in recorded point order.
          </Typography>}
          {ports.renderCurve({ name: 'Processed preview', points: data.output, xUnit: data.xUnit,
            yUnit: data.rawOverlayCompatible ? data.yUnit : `Derived scale (input ${data.yUnit})` })}
        </>}
        {ports.renderCurve({ name: 'Original spectrum', points: data.raw, xUnit: data.xUnit, yUnit: data.yUnit })}
      </>;
    })()}
  </Stack>;
}
