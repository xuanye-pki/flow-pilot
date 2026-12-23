import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { getActiveLocale } from '../../shared/i18n';
import { Box, Stack, TextField, Typography } from '@mui/material';
import ArrowRightAltIcon from '@mui/icons-material/ArrowRightAlt';
import { FormField, FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { NumberInput } from '../../shared/ui/inputs/NumberInput';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import { ScanCollectionCard, ScanEstimateFrame } from './ScanCycleAndPreview';
import { activeQuantWavelengths, quantPaths, quantUnits, type estimateScanningQuantAcquisition,
  type ScanningQuantAcquisitionInputs, type ScanningQuantFields } from './scanningQuantDraft';

type Feedback = {
  inputRef: (path: string) => (node: HTMLElement | null) => void;
  feedback: (path: string) => { error: boolean; helperText?: string };
};

type QuantAcquisitionPlan = ReturnType<typeof estimateScanningQuantAcquisition>;

export function ScanningQuantAcquisition({ fields, value, plan, onChange, onSpeedChange, inputRef, feedback }: Feedback & {
  fields: ScanningQuantAcquisitionInputs;
  value: ScanningQuantFields;
  plan: QuantAcquisitionPlan;
  onChange: (key: 'startWavelengthInput' | 'endWavelengthInput' | 'intervalInput', raw: string) => void;
  onSpeedChange: (raw: string) => void;
}) {
  const { t } = useTranslation('methods');
  const titleId = useId();
  const seconds = plan?.seconds;
  return <Stack component="section" aria-labelledby={titleId} spacing={1.5}>
    <Box sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 1 }}>
      <Typography id={titleId} component="h2" variant="h2">{t('scanningQuant.acquisitionTitle')}</Typography>
      <ScanEstimateFrame label={t('scanningQuant.estimateLabel')}>
        <Typography variant="body2">{t('scanningQuant.points')} <strong>{plan ? t('scanningQuant.pointsValue', { count: plan.points.toLocaleString(getActiveLocale()) }) : '—'}</strong></Typography>
        <Typography variant="body2">{t('scanningQuant.scanTime')} <strong>{seconds === undefined ? '—'
          : `${seconds < 0.1 || seconds >= 1e6 ? seconds.toExponential(2) : seconds.toFixed(1)} s`}</strong></Typography>
      </ScanEstimateFrame>
    </Box>
    <ScanCollectionCard title={t('scanningQuant.rangeCardTitle')} meta="190–1100 nm">
      <FormGrid>
        <NumberInput label={t('scanningQuant.startWavelength')} required value={fields.startWavelengthInput} min={190} max={1100}
          inputRef={inputRef(quantPaths.start)} {...feedback(quantPaths.start)} onChange={raw => onChange('startWavelengthInput', raw)} />
        <NumberInput label={t('scanningQuant.endWavelength')} required value={fields.endWavelengthInput} min={190} max={1100}
          inputRef={inputRef(quantPaths.end)} {...feedback(quantPaths.end)} onChange={raw => onChange('endWavelengthInput', raw)} />
      </FormGrid>
    </ScanCollectionCard>
    <ScanCollectionCard title={t('scanningQuant.acquisitionCardTitle')}>
      <FormGrid>
        <NumberInput label={t('scanningQuant.scanSpeed')} required value={value.speedInput}
          inputRef={inputRef(quantPaths.speed)} {...feedback(quantPaths.speed)} onChange={onSpeedChange} />
        <NumberInput label={t('scanningQuant.interval')} required value={fields.intervalInput}
          inputRef={inputRef(quantPaths.interval)} {...feedback(quantPaths.interval)} onChange={raw => onChange('intervalInput', raw)} />
      </FormGrid>
    </ScanCollectionCard>
  </Stack>;
}

export function ScanningQuantAcquisitionPreview({ plan, analyte, concentrationUnit }: {
  plan: QuantAcquisitionPlan;
  analyte: string;
  concentrationUnit?: string;
}) {
  const { t } = useTranslation('methods');
  return <Box component="section" aria-label={t('scanningQuant.previewLabel')} sx={{ mb: 1.5, pb: 1.25, borderBottom: '1px solid var(--wb-rule)' }}>
    <Stack spacing={0.75}>
      <Typography variant="body2" component="h2" sx={{ fontWeight: 600 }}>{t('scanningQuant.scanRangeHeading')}</Typography>
      {plan ? <>
        <Box role="group" aria-label={t('scanningQuant.directionAria')}
          sx={{ display: 'grid', gridTemplateColumns: 'minmax(0, 1fr) auto minmax(0, 1fr)',
            alignItems: 'center', gap: 1, p: 0.75, border: '1px solid var(--wb-rule)',
            borderRadius: 'var(--wb-radius)', bgcolor: 'background.paper', overflowWrap: 'anywhere',
            fontVariantNumeric: 'tabular-nums' }}>
          <Box>
            <Typography variant="caption" component="div" color="text.secondary">{t('scanningQuant.startLabel')}</Typography>
            <Typography variant="body2">{plan.start} nm</Typography>
          </Box>
          <ArrowRightAltIcon aria-hidden="true" fontSize="small" color="primary" />
          <Box sx={{ textAlign: 'end' }}>
            <Typography variant="caption" component="div" color="text.secondary">{t('scanningQuant.endLabel')}</Typography>
            <Typography variant="body2">{plan.end} nm</Typography>
          </Box>
        </Box>
        {analyte && <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
          {t('scanningQuant.analyteLine', { analyte, unit: concentrationUnit ? ` (${concentrationUnit})` : '' })}
        </Typography>}
        <Typography variant="caption" color="text.secondary">{t('scanningQuant.previewDisclaimer')}</Typography>
      </> : <Typography variant="caption" color="text.secondary">{t('scanningQuant.noPreview')}</Typography>}
    </Stack>
  </Box>;
}

export function ScanningQuantSection({ value, range, onChange, inputRef, feedback }: Feedback & {
  value: ScanningQuantFields; range?: string;
  onChange: (key: keyof ScanningQuantFields, raw: string) => void;
}) {
  const { t } = useTranslation('methods');
  const active = activeQuantWavelengths(value);
  const select = (key: 'concentrationUnit' | 'ordinateMode' | 'baselineMode', label: string, options: { value: string; label: string }[]) =>
    <SearchSelect label={label} required clearable={false} value={value[key]} options={options}
      inputRef={inputRef(quantPaths[key])} {...feedback(quantPaths[key])}
      onChange={item => { if (item !== null) onChange(key, item); }} />;
  const wave = (key: keyof typeof active, label: string) =>
    <NumberInput label={label + ' (nm)'} disabled={!active[key]} required={active[key]} value={value[key]} min={190} max={1100}
      inputRef={inputRef(quantPaths[key])} {...feedback(quantPaths[key])} onChange={raw => onChange(key, raw)} />;
  return <Stack spacing={1.5}>
    <Typography variant="h2" ref={inputRef('quant')} tabIndex={-1}>{t('scanningQuant.sectionTitle')}</Typography>
    {range && <Typography variant="body2" color="text.secondary">{t('scanningQuant.rangeHint', { range })}</Typography>}
    <FormSection title={t('scanningQuant.analyteSection')}>
      <FormGrid>
        <FormField label={t('scanningQuant.componentName')} {...feedback(quantPaths.componentName)}>
          {({ id, ...attributes }) => <TextField id={id} size="small" fullWidth value={value.componentName}
            inputRef={inputRef(quantPaths.componentName)} onChange={event => onChange('componentName', event.target.value)}
            error={feedback(quantPaths.componentName).error} slotProps={{ htmlInput: { ...attributes, maxLength: 200 } }} />}
        </FormField>
        {select('concentrationUnit', t('scanningQuant.concentrationUnit'), quantUnits.map(unit => ({ value: unit, label: unit })))}
      </FormGrid>
    </FormSection>
    <FormSection title={t('scanningQuant.signalSection')}>
      <FormGrid>
        {select('ordinateMode', t('scanningQuant.ordinateMode'), [{ value: 'Wavelength', label: t('scanningQuant.ordinateWavelength') },
          { value: 'PeakHeight', label: t('scanningQuant.ordinatePeakHeight') }, { value: 'PeakArea', label: t('scanningQuant.ordinatePeakArea') }])}
        {wave('signalStartNm', active.signalEndNm ? t('scanningQuant.signalStart') : t('scanningQuant.quantWavelength'))}
        {wave('signalEndNm', t('scanningQuant.signalEnd'))}
      </FormGrid>
    </FormSection>
    <FormSection title={t('scanningQuant.baselineSection')}>
      <FormGrid>
        {select('baselineMode', t('scanningQuant.baselineMode'), [{ value: 'None', label: t('scanningQuant.baselineNone') },
          { value: 'OnePoint', label: t('scanningQuant.baselineOnePoint') }, { value: 'TwoPoint', label: t('scanningQuant.baselineTwoPoint') }])}
        {wave('basePoint1Nm', t('scanningQuant.basePoint1'))}
        {wave('basePoint2Nm', t('scanningQuant.basePoint2'))}
      </FormGrid>
    </FormSection>
  </Stack>;
}
