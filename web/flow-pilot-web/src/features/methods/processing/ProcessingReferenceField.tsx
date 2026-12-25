import { useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { FolderSearch } from 'lucide-react';
import { FormField, FormInput } from '../../../shared/ui/form';
import type { RecordedSpectrumPreviewPorts, ReferencePin } from './RecordedSpectrumPreview';
import { ReferenceSpectrumDialog } from './ReferenceSpectrumDialog';

import { isUnaryArithmeticOperator } from './processingChains';

export const referenceFields = ['referenceAcquisitionId', 'referenceArtifactId', 'referenceFormatId', 'referenceSha256'] as const;
export const referenceRequired = (type: string, parameters: Record<string, string>) =>
  type === 'Difference' || (type === 'Arithmetic' && !isUnaryArithmeticOperator(parameters.operator) && parameters.operand === 'Reference');

export function ProcessingReferenceField({ params, ports, onPin, error }: {
  params: Record<string, string>;
  ports: RecordedSpectrumPreviewPorts;
  onPin: (pin: ReferencePin | null) => void;
  error?: string;
}) {
  const [dialogOpen, setDialogOpen] = useState(false);
  const pinned = referenceFields.every((key) => Boolean(params[key]));
  const summary = pinned ? `${params.referenceAcquisitionId} · ${params.referenceFormatId}` : '';

  return (
    <Stack spacing={0.75} sx={{ minWidth: 0 }} aria-label="Sealed reference">
      <FormField label="Sealed reference" error={error}>
        <Stack direction="row" spacing={0.75}>
          <Box sx={{ flex: 1, minWidth: 0 }}>
            <FormInput
              ariaLabel="Pinned reference summary"
              value={summary}
              placeholder="No reference selected"
              disabled
              error={Boolean(error)}
              onChange={() => undefined}
            />
          </Box>
          {ports.readReferencePin && (
            <Button
              size="small"
              variant="outlined"
              color="inherit"
              startIcon={<FolderSearch size={14} />}
              data-processing-field="parameters.referenceAcquisitionId"
              onClick={() => setDialogOpen(true)}
            >
              Browse
            </Button>
          )}
        </Stack>
      </FormField>

      {pinned ? (
        <Stack spacing={0.25} sx={{ overflowWrap: 'anywhere' }}>
          <Typography variant="caption" color="text.secondary">Pinned acquisition: {params.referenceAcquisitionId}</Typography>
          <Typography variant="caption" color="text.secondary">Pinned artifact: {params.referenceArtifactId}</Typography>
          <Typography variant="caption" color="text.secondary">Format ID: {params.referenceFormatId}</Typography>
          <Typography variant="caption" color="text.secondary" sx={{ fontFamily: 'var(--wb-mono-font)', fontSize: 11 }}>
            SHA-256: {params.referenceSha256}
          </Typography>
        </Stack>
      ) : (
        <Typography variant="caption" color="text.secondary">
          No sealed reference selected.
        </Typography>
      )}

      {pinned && (
        <Button size="small" color="inherit" sx={{ alignSelf: 'flex-start' }} onClick={() => onPin(null)}>
          Clear pinned reference
        </Button>
      )}
      {error && <Alert severity="warning">{error}</Alert>}

      <ReferenceSpectrumDialog
        open={dialogOpen}
        mode="replace"
        ports={ports}
        selectedAcquisitionId={pinned ? params.referenceAcquisitionId : undefined}
        onClose={() => setDialogOpen(false)}
        onConfirm={(pins) => {
          if (pins[0]) onPin(pins[0]);
        }}
      />
    </Stack>
  );
}
