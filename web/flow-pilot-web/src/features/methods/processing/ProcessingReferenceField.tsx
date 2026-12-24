import { FormTextField } from '../../../shared/ui/form';
import { useLayoutEffect, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import type { RecordedSourcePage, RecordedSpectrumPreviewPorts, ReferencePin } from './RecordedSpectrumPreview';

export const referenceFields = ['referenceAcquisitionId', 'referenceArtifactId', 'referenceFormatId', 'referenceSha256'] as const;
export const referenceRequired = (type: string, parameters: Record<string, string>) =>
  type === 'Difference' || type === 'Arithmetic' && parameters.operand === 'Reference';

export function ProcessingReferenceField({ params, ports, onPin, error }: {
  params: Record<string, string>;
  ports: RecordedSpectrumPreviewPorts;
  onPin: (pin: ReferencePin | null) => void;
  error?: string;
}) {
  const [browsing, setBrowsing] = useState(false);
  const [page, setPage] = useState<RecordedSourcePage>();
  const [chosen, choose] = useState('');
  const [candidate, setCandidate] = useState<ReferencePin>();
  const [loading, setLoading] = useState(false);
  const [failure, setFailure] = useState('');
  const pending = useRef<AbortController | undefined>(undefined);
  const pinned = referenceFields.every(key => Boolean(params[key]));
  const nextOffset = page?.nextOffset;
  const choices = (page?.sources ?? []).map(item => ({
    id: item.acquisitionId,
    caption: `${item.label} · ${new Date(item.createdAtUtc).toLocaleString()}`,
  }));
  const captionCounts = new Map<string, number>();
  for (const { caption } of choices) captionCounts.set(caption, (captionCounts.get(caption) ?? 0) + 1);

  // Workbench Activity preserves state but disconnects effects for hidden documents.
  useLayoutEffect(() => {
    setLoading(false);
    return () => {
      const previous = pending.current;
      pending.current = undefined;
      previous?.abort();
    };
  }, []);

  async function read<T>(request: (signal: AbortSignal) => Promise<T>, accept: (value: T) => void, errorMessage: string) {
    if (pending.current) return;
    const token = new AbortController();
    pending.current = token;
    setLoading(true);
    setFailure('');
    try {
      const value = await request(token.signal);
      if (pending.current === token) accept(value);
    } catch {
      if (pending.current === token) setFailure(errorMessage);
    } finally {
      if (pending.current === token) {
        pending.current = undefined;
        setLoading(false);
      }
    }
  }

  function loadPage(offset: number) {
    void read(async signal => ports.listReferencePage
      ? ports.listReferencePage(offset, signal) : { sources: await ports.listSources(), nextOffset: null }, received => {
      setPage(previous => {
        const sources = new Map(previous?.sources.map(source => [source.acquisitionId, source] as const));
        for (const source of received.sources) {
          if (!sources.has(source.acquisitionId)) sources.set(source.acquisitionId, source);
        }
        return { sources: [...sources.values()], nextOffset: received.nextOffset };
      });
    }, 'Saved reference spectra could not be listed.');
  }

  function closeBrowser() {
    const previous = pending.current;
    pending.current = undefined;
    previous?.abort();
    setLoading(false);
    setFailure('');
    setBrowsing(false);
    setPage(undefined);
    setCandidate(undefined);
    choose('');
  }

  function inspect(acquisitionId: string) {
    if (pending.current) return;
    choose(acquisitionId);
    setCandidate(undefined);
    void read(async signal => ports.readReferencePin?.(acquisitionId, signal), pin => {
      if (pin?.referenceAcquisitionId === acquisitionId) setCandidate(pin);
      else setFailure('This saved acquisition has no eligible sealed reference artifact.');
    }, 'The selected reference artifact could not be read.');
  }

  return <Stack spacing={0.75} sx={{ minWidth: 0 }} aria-label="Sealed reference">
    {pinned ? <Stack spacing={0.25} sx={{ overflowWrap: 'anywhere' }}>
      <Typography variant="caption" color="text.secondary">Pinned acquisition: {params.referenceAcquisitionId}</Typography>
      <Typography variant="caption" color="text.secondary">Pinned artifact: {params.referenceArtifactId}</Typography>
      <Typography variant="caption" color="text.secondary">Format ID: {params.referenceFormatId}</Typography>
      <Typography variant="caption" color="text.secondary">SHA-256: {params.referenceSha256}</Typography>
    </Stack> : <Typography variant="caption" color="text.secondary">
      No sealed reference selected. Choose a saved measurement before previewing.
    </Typography>}
    {ports.readReferencePin && !browsing && <Button size="small" variant="outlined"
      data-processing-field="parameters.referenceAcquisitionId" onClick={() => { setBrowsing(true); loadPage(0); }}>Browse saved references</Button>}
    {browsing && <>
      {page?.sources.length ? <>
        <FormTextField select size="small" label="Saved reference spectrum" value={chosen} disabled={loading} sx={formControlSx}
          slotProps={{ select: { SelectDisplayProps: { tabIndex: 0, 'data-processing-field': 'parameters.referenceAcquisitionId' } as React.HTMLAttributes<HTMLDivElement> } }}
          onChange={event => inspect(event.target.value)}>
          <MenuItem value="" disabled>Select…</MenuItem>
          {choices.map(({ caption, id }) => <MenuItem key={id} value={id} sx={{ whiteSpace: 'normal', overflowWrap: 'anywhere' }}>
            {(captionCounts.get(caption) ?? 0) > 1 ? <span>
              {caption}
              <Typography component="span" variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                Acquisition ID: {id}
              </Typography>
            </span> : caption}
          </MenuItem>)}
        </FormTextField>
        <Button size="small" variant="outlined" disabled={loading || !candidate || candidate.referenceAcquisitionId !== chosen}
          onClick={() => {
            if (pending.current || !candidate || candidate.referenceAcquisitionId !== chosen) return;
            onPin(candidate);
            closeBrowser();
          }}>Pin selected reference</Button>
      </> : page && <Typography variant="caption">
        {page.nextOffset === null ? 'No complete saved scans.' : 'No complete saved scans on the pages checked so far.'}
      </Typography>}
      {chosen && !candidate && !loading && <Button size="small" onClick={() => inspect(chosen)}>
        Retry selected reference
      </Button>}
      {nextOffset != null && <Button size="small" disabled={loading}
        onClick={() => loadPage(nextOffset)}>Load older references</Button>}
      {page?.nextOffset === null && page.sources.length > 0 && <Typography variant="caption">No more saved acquisitions.</Typography>}
      {!page && loading && <Typography role="status" variant="caption">Loading saved references…</Typography>}
      {!page && !loading && <Button size="small" onClick={() => loadPage(0)}>Retry listing references</Button>}
      <Button size="small" onClick={closeBrowser}>Close reference browser</Button>
    </>}
    {pinned && <Button size="small" color="inherit" onClick={() => onPin(null)}>Clear pinned reference</Button>}
    {error && <Alert severity="warning">{error}</Alert>}
    {failure && <Alert severity="warning">{failure}</Alert>}
  </Stack>;
}
