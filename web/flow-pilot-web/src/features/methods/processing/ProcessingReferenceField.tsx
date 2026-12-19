import { useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import type { RecordedSource, RecordedSpectrumPreviewPorts, ReferencePin } from './RecordedSpectrumPreview';

export const referenceFields = ['referenceAcquisitionId', 'referenceArtifactId', 'referenceFormatId', 'referenceSha256'] as const;
export const referenceRequired = (type: string, parameters: Record<string, string>) =>
  type === 'Difference' || type === 'Arithmetic' && parameters.operand === 'Reference';

export function ProcessingReferenceField({ params, ports, onPin, error }: {
  params: Record<string, string>;
  ports: RecordedSpectrumPreviewPorts;
  onPin: (pin: ReferencePin | null) => void;
  error?: string;
}) {
  const [sources, setSources] = useState<RecordedSource[] | null>(null);
  const [chosen, choose] = useState('');
  const [candidate, setCandidate] = useState<ReferencePin>();
  const [loading, setLoading] = useState(false);
  const [failure, setFailure] = useState('');
  const pinned = referenceFields.every(key => Boolean(params[key]));

  async function browse() {
    setLoading(true);
    setFailure('');
    try { setSources(await ports.listSources()); }
    catch { setFailure('Saved reference spectra could not be listed.'); }
    finally { setLoading(false); }
  }

  async function inspect(acquisitionId: string) {
    choose(acquisitionId);
    setCandidate(undefined);
    setLoading(true);
    setFailure('');
    try {
      const pin = await ports.readReferencePin?.(acquisitionId);
      if (pin) setCandidate(pin);
      else setFailure('This saved acquisition has no eligible sealed reference artifact.');
    } catch { setFailure('The selected reference artifact could not be read.'); }
    finally { setLoading(false); }
  }

  return <Stack spacing={0.75} sx={{ minWidth: 0 }} aria-label="Sealed reference">
    {pinned ? <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
      Pinned artifact: {params.referenceArtifactId}
    </Typography> : <Typography variant="caption" color="text.secondary">
      No sealed reference selected. Choose a saved measurement before previewing.
    </Typography>}
    {pinned && <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
      SHA-256: {params.referenceSha256}
    </Typography>}
    {ports.readReferencePin && sources === null && <Button size="small" variant="outlined" disabled={loading}
      data-processing-field="parameters.referenceAcquisitionId" onClick={() => void browse()}>Browse saved references</Button>}
    {sources !== null && (sources.length === 0 ? <Typography variant="caption">No complete saved scans.</Typography> : <>
      <TextField select size="small" label="Saved reference spectrum" value={chosen} disabled={loading} sx={formControlSx}
        slotProps={{ select: { SelectDisplayProps: { tabIndex: 0, 'data-processing-field': 'parameters.referenceAcquisitionId' } as React.HTMLAttributes<HTMLDivElement> } }}
        onChange={event => void inspect(event.target.value)}>
        <MenuItem value="" disabled>Select…</MenuItem>
        {sources.map(item => <MenuItem key={item.acquisitionId} value={item.acquisitionId} sx={{ whiteSpace: 'normal' }}>
          {item.label} · {new Date(item.createdAtUtc).toLocaleString()}
        </MenuItem>)}
      </TextField>
      <Button size="small" variant="outlined" disabled={loading || !candidate || candidate.referenceAcquisitionId !== chosen}
        onClick={() => {
          if (!candidate || candidate.referenceAcquisitionId !== chosen) return;
          onPin(candidate);
          setSources(null);
          setCandidate(undefined);
          choose('');
        }}>Pin selected reference</Button>
    </>)}
    {pinned && <Button size="small" color="inherit" onClick={() => onPin(null)}>Clear pinned reference</Button>}
    {(error || failure) && <Alert severity="warning">{error ?? failure}</Alert>}
  </Stack>;
}
