import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import ScheduleOutlinedIcon from '@mui/icons-material/ScheduleOutlined';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import ToggleButton from '@mui/material/ToggleButton';
import ToggleButtonGroup from '@mui/material/ToggleButtonGroup';
import Typography from '@mui/material/Typography';
import { FormGrid } from '../../shared/ui/forms/FormLayout';
import { IntegerInput, NumberInput } from '../../shared/ui/inputs/NumberInput';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import type { MethodScanPreview } from './methodApi';
import type { MethodEditorController } from './methodEditorStore';
import { cyclePaths, parseCycleDraft, type ScanCycleDraftFields } from './scanCycleDraft';

export function ScanCollectionCard({ title, meta, children }: { title: string; meta?: string; children: ReactNode }) {
  const titleId = useId();
  return (
    <Paper component="section" aria-labelledby={titleId} variant="outlined" sx={{ minWidth: 0, borderColor: 'var(--wb-rule)' }}>
      <Box sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 0.5,
        px: 'var(--wb-inset)', py: 0.75, borderBottom: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
        <Typography id={titleId} component="h3" variant="h3">{title}</Typography>
        {meta && <Typography variant="caption" color="text.secondary">{meta}</Typography>}
      </Box>
      <Stack spacing={1} sx={{ p: 'var(--wb-inset)' }}>{children}</Stack>
    </Paper>
  );
}

export function ScanEstimateFrame({ label, children }: { label: string; children: ReactNode }) {
  return (
    <Paper variant="outlined" role="group" aria-label={label}
      sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 1, py: 0.5, px: 1,
        borderColor: 'var(--wb-rule)', fontVariantNumeric: 'tabular-nums', overflowWrap: 'anywhere' }}>
      <ScheduleOutlinedIcon aria-hidden="true" sx={{ fontSize: 16, color: 'primary.main' }} />
      {children}
    </Paper>
  );
}

export function ScanEstimateStrip({ preview, multiple }: { preview: MethodScanPreview | null; multiple: boolean }) {
  const { t } = useTranslation('methods');
  return (
    <ScanEstimateFrame label={t('scanCycle.estimateLabel')}>
      <Typography variant="body2">{t('scanCycle.points')} <strong>{preview ? t('scanCycle.pointsValue', { count: preview.pointsPerScan }) : '—'}</strong></Typography>
      <Typography variant="body2">{multiple ? t('scanCycle.singleDuration') : t('scanCycle.scanDuration')}{' '}
        <strong>{preview ? `${preview.scanSeconds.toFixed(1)} s` : '—'}</strong>
      </Typography>
      {multiple && <Typography variant="body2">{t('scanCycle.totalDuration')} <strong>{preview?.totalSeconds == null
        ? '—' : `${preview.totalIsLowerBound ? '≥ ' : ''}${preview.totalSeconds.toFixed(1)} s`}</strong></Typography>}
    </ScanEstimateFrame>
  );
}

export function ScanCycleSection({ fields, preview, setField, inputRef, feedback }: {
  fields: ScanCycleDraftFields;
  preview: MethodScanPreview | null;
  setField: MethodEditorController['setField'];
  inputRef: (path: string) => (node: HTMLElement | null) => void;
  feedback: (path: string) => { error: boolean; helperText?: string };
}) {
  const { t } = useTranslation('methods');
  const { multiple, timed } = parseCycleDraft(fields);
  return (
    <Stack spacing={1.5}>
      <FormGrid>
        <Box sx={{ maxWidth: 144 }}>
          <IntegerInput label={t('scanCycle.cycleCount')} required min={1} max={999} value={fields.cycleCountInput}
            inputRef={inputRef(cyclePaths.count)} onChange={(value) => setField('cycleCountInput', value)}
            {...feedback(cyclePaths.count)} />
        </Box>
        {multiple && <Stack spacing={0.5} sx={{ alignItems: 'flex-start' }}>
          <Typography variant="body2">{t('scanCycle.cycleMode')}</Typography>
          <ToggleButtonGroup size="small" color="primary" exclusive aria-label={t('scanCycle.cycleMode')} value={fields.cycleMode}
            onChange={(_, mode) => { if (mode === 'Immediate' || mode === 'Timed') setField('cycleMode', mode); }}>
            <ToggleButton ref={inputRef(cyclePaths.mode)} value="Immediate">{t('scanCycle.immediate')}</ToggleButton>
            <ToggleButton value="Timed">{t('scanCycle.timed')}</ToggleButton>
          </ToggleButtonGroup>
        </Stack>}
        {timed && <>
          <NumberInput label={t('scanCycle.cycleInterval')} required min={1} value={fields.cycleIntervalInput}
            inputRef={inputRef(cyclePaths.interval)} onChange={(value) => setField('cycleIntervalInput', value)}
            {...feedback(cyclePaths.interval)} />
          <SearchSelect label={t('scanCycle.cycleUnit')} required clearable={false} value={fields.cycleUnit}
            inputRef={inputRef(cyclePaths.unit)} {...feedback(cyclePaths.unit)}
            options={[{ value: 's', label: t('scanCycle.unitSeconds') }, { value: 'min', label: t('scanCycle.unitMinutes') }]}
            onChange={(value) => { if (value === 's' || value === 'min') setField('cycleUnit', value); }} />
        </>}
      </FormGrid>
      {multiple && <Typography variant="caption" color="text.secondary">
        {t('scanCycle.multiCycleHint')}
      </Typography>}
      {preview?.totalIsLowerBound && <Alert severity="warning">
        {t('scanCycle.lowerBoundWarning')}
      </Alert>}
    </Stack>
  );
}

const left = 15;
const right = 225;
// A normalized illustration, deliberately unrelated to software processing or measured samples.
const exampleCurve = 'M15 62 C33 62 39 61 48 55 S62 25 73 21 S92 53 104 52 S124 36 136 38 S153 57 170 59 S206 62 225 62';

export function MethodScanPreviewCard({ preview, multiple }: { preview: MethodScanPreview | null; multiple: boolean }) {
  const { t } = useTranslation('methods');
  const fraction = preview?.lampSwitchWavelengthNm == null ? null
    : (preview.lampSwitchWavelengthNm - preview.startWavelengthNm) / (preview.endWavelengthNm - preview.startWavelengthNm);
  const lampX = fraction !== null && fraction >= 0 && fraction <= 1 ? left + fraction * (right - left) : null;
  return (
    <Box component="section" aria-label={t('scanCycle.previewTitle')} sx={{ mb: 1.5, pb: 1.25, borderBottom: '1px solid var(--wb-rule)' }}>
      <Stack spacing={0.75}>
        <Typography component="h2" variant="body2" sx={{ fontWeight: 600 }}>{t('scanCycle.previewTitle')}</Typography>
        {preview ? <>
          <Typography variant="caption" color="text.secondary">{t('scanCycle.illustrativeCaption')}</Typography>
          <Box sx={{ border: '1px solid var(--wb-rule)', borderRadius: 1, px: 0.5, bgcolor: 'background.paper' }}>
            <svg role="img" aria-label={t('scanCycle.svgAria')} viewBox="0 0 240 91" width="100%" style={{ display: 'block' }}>
              <path d="M15 10 V68 H225" fill="none" stroke="var(--wb-rule-strong)" />
              <path d={exampleCurve + ' L225 68 L15 68 Z'} fill="var(--wb-accent)" opacity=".08" />
              <path d={exampleCurve} stroke="var(--wb-accent)" fill="none" strokeWidth="2" />
              {lampX !== null && <path d={`M${lampX} 12 V68`} stroke="var(--wb-warning)" strokeDasharray="4 3" />}
              <text x={left} y={83} fontSize={10} fill="var(--wb-muted)">{preview.startWavelengthNm} nm</text>
              <text x={right} y={83} textAnchor="end" fontSize={10} fill="var(--wb-muted)">{preview.endWavelengthNm} nm</text>
            </svg>
          </Box>
          {lampX !== null && <Typography variant="caption" color="text.secondary">{t('scanCycle.lampSwitch', { wavelength: preview.lampSwitchWavelengthNm })}</Typography>}
          <Typography variant="body2">{t('scanCycle.pointsPerScan', { count: preview.pointsPerScan })}</Typography>
          <Typography variant="body2">{t('scanCycle.singleDurationLine', { seconds: preview.scanSeconds.toFixed(1) })}</Typography>
          {multiple && <Typography variant="body2">{t('scanCycle.totalDurationLine', {
            value: preview.totalSeconds == null ? '—' : `${preview.totalIsLowerBound ? '≥ ' : ''}${preview.totalSeconds.toFixed(1)} s`,
          })}</Typography>}
          <Typography variant="caption" color="text.secondary">{t('scanCycle.estimateDisclaimer')}</Typography>
        </> : <Typography variant="caption" color="text.secondary">{t('scanCycle.noPreview')}</Typography>}
      </Stack>
    </Box>
  );
}
