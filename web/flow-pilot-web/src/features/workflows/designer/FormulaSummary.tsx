import { useState, type ReactNode } from 'react';
import { Box, Button, Stack, Typography } from '@mui/material';
import { ChevronDown, ChevronRight } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { readPositions, type Formula, type FormulaSpectrum } from './formulaEditing';

type Field = { name: string; type?: string; unit?: string | null };

function FieldPreview({ label, items, showDetails, empty }: {
  label: string; items: Field[]; showDetails: boolean; empty?: ReactNode;
}) {
  const { t } = useTranslation('workflows');
  const [expanded, setExpanded] = useState(false);
  const showAll = expanded || showDetails;
  return (
    <Box role="group" aria-label={label} sx={{ display: 'grid', gridTemplateColumns: 'max-content minmax(0, 1fr)', gap: 1 }}>
      <Typography variant="body2" color="text.secondary" sx={{ minWidth: '6em' }}>{label} ({items.length})</Typography>
      <Box>
        {!items.length && (empty ?? <Typography variant="body2" color="text.secondary">{t('summary.noResults')}</Typography>)}
        {(showAll ? items : items.slice(0, 2)).map(({ name, type, unit }, index) => {
          const kind = type === 'spectrum' ? t('summary.kindSpectrum') : t('summary.kindNumber');
          const description = unit ? t('summary.kindWithUnit', { kind, unit }) : kind;
          return (
            <Stack key={index} direction="row" spacing={1} sx={{ justifyContent: 'space-between', alignItems: 'baseline', overflowWrap: 'anywhere' }}>
              <Typography variant="body2" noWrap={!showAll} title={showAll ? undefined : name}>{name || t('summary.unnamed')}</Typography>
              <Typography variant="body2" noWrap={!showAll} title={showAll ? undefined : description} color="text.secondary"
                sx={{ flexShrink: 0, maxWidth: '48%' }}>{description}</Typography>
            </Stack>
          );
        })}
        {!showDetails && items.length > 2 && <Button size="small" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
          {expanded ? t('summary.collapse') : t('summary.moreItems', { count: items.length - 2 })}
        </Button>}
      </Box>
    </Box>
  );
}

function Revision({ value }: { value: string }) {
  const { t } = useTranslation('workflows');
  const [copied, setCopied] = useState<boolean>();
  async function copy() {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  }
  return (
    <Box>
      <Typography component="code" variant="body2" title={value} sx={{ userSelect: copied === false ? 'all' : 'auto' }}>
        {value.length > 20 && copied !== false ? `${value.slice(0, 10)}…${value.slice(-6)}` : value}
      </Typography>
      <Button size="small" aria-label={t('summary.copyRevisionAria')} onClick={copy}>{t('summary.copy')}</Button>
      <Typography component="span" variant="caption" role="status">
        {copied !== undefined && (copied ? t('summary.copied') : t('summary.copyFailed'))}
      </Typography>
    </Box>
  );
}

export function FormulaSummary({ formula, spectrum, diagnosticCount, revision, compact = false, onLocateRegistration }: {
  formula: Formula;
  spectrum?: FormulaSpectrum;
  diagnosticCount?: number;
  revision?: string;
  compact?: boolean;
  onLocateRegistration?: () => void;
}) {
  const { t } = useTranslation('workflows');
  const [details, setDetails] = useState(false);
  const { steps, numericVariables } = formula;
  const registered = steps.filter(step => step.registerResult);
  const inputs = [{ name: formula.spectrumName ?? 'Spectrum', type: 'spectrum', unit: spectrum?.unit }, ...numericVariables];
  const source = spectrum?.source ?? t('summary.unbound');
  const rows = details ? [
    [t('summary.source'), source],
    [t('summary.samplingRange'), spectrum?.start == null || spectrum.end == null ? '—' :
      `${spectrum.start} → ${spectrum.end} nm${spectrum.interval == null ? '' : t('summary.samplingRangeInterval', { interval: spectrum.interval })}`],
    [t('summary.sampleFields'), numericVariables.map(({ name, unit }) => unit ? `${name} (${unit})` : name).join(', ') || '—'],
    [t('summary.readPositions'), readPositions(steps).join(', ') || '—'],
    [t('summary.intermediates'), steps.filter(step => !step.registerResult).map(({ name }) => name).join(', ') || '—'],
  ] : [];

  return (
    <Stack component="section" aria-label={t('summary.ariaLabel')} spacing={1} sx={{ minWidth: 0 }}>
      {!compact && <>
        <Typography variant="subtitle2">
          {t('summary.counts', {
            steps: steps.length,
            registered: registered.length,
            status: diagnosticCount == null ? t('summary.unvalidated') : t('summary.diagnostics', { count: diagnosticCount }),
          })}
        </Typography>
        <Typography variant="body2" noWrap title={source}>{t('summary.spectrumSource', { source })}</Typography>
      </>}
      <FieldPreview label={t('summary.inputs')} items={inputs} showDetails={details} />
      <FieldPreview label={t('summary.registeredResults')} items={registered} showDetails={details} empty={onLocateRegistration && (
        <Box>
          <Typography variant="body2" color="warning.main">{t('summary.draftHint')}</Typography>
          <Button size="small" onClick={onLocateRegistration}>{t('summary.goRegister')}</Button>
        </Box>
      )} />
      <Button size="small" sx={{ alignSelf: 'start' }} aria-expanded={details} onClick={() => setDetails(!details)}
        startIcon={details ? <ChevronDown size={16} /> : <ChevronRight size={16} />}>{t('summary.details')}</Button>
      {details && <Box component="dl" sx={{ m: 0, display: 'grid', gridTemplateColumns: 'max-content minmax(0, 1fr)',
        gap: 0.5, '& dd': { m: 0, overflowWrap: 'anywhere' } }}>
        {rows.map(([label, value]) => (
          <Box key={label} sx={{ display: 'contents' }}>
            <Typography component="dt" variant="body2" color="text.secondary">{label}</Typography>
            <Typography component="dd" variant="body2">{value}</Typography>
          </Box>
        ))}
        <Typography component="dt" variant="body2" color="text.secondary">FormulaRevision</Typography>
        <Box component="dd">{revision ? <Revision key={revision} value={revision} /> : t('summary.notFrozen')}</Box>
      </Box>}
    </Stack>
  );
}
