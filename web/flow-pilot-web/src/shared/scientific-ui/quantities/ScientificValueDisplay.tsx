import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import { typography } from '../../tokens/designTokens';
import type { QuantityDraft } from './quantityDraft';

export function ScientificValueDisplay({ value, label, unitLabel, formatMagnitude }: {
  value: Readonly<QuantityDraft> | null;
  label?: string;
  unitLabel?: string;
  formatMagnitude?: (magnitude: string) => string;
}) {
  const { t } = useTranslation('common');
  const magnitude = value?.magnitude || null;
  const unit = unitLabel ?? value?.unit;
  return <Box sx={{ display: 'grid', justifyItems: 'start' }}>
    {label ? <Box component="span" sx={typography.labelSm}>{label}</Box> : null}
    <Box component="span"
      title={magnitude !== null && formatMagnitude ? `${magnitude}${unit ? ` ${unit}` : ''}` : undefined}
      sx={{ ...typography.scientificNumber, textAlign: 'end', justifySelf: 'end', minWidth: 0, overflowWrap: 'anywhere' }}>
      {magnitude === null ? t('quantity.missing') : `${formatMagnitude?.(magnitude) ?? magnitude}${unit ? ` ${unit}` : ''}`}
    </Box>
  </Box>;
}
