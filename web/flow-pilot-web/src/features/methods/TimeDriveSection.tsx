import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { getActiveLocale } from '../../shared/i18n';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import OutlinedInput from '@mui/material/OutlinedInput';
import Slider from '@mui/material/Slider';
import Stack from '@mui/material/Stack';
import ToggleButton from '@mui/material/ToggleButton';
import ToggleButtonGroup from '@mui/material/ToggleButtonGroup';
import Typography from '@mui/material/Typography';
import { NumberInput } from '../../shared/ui/inputs/NumberInput';
import { FormField, FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import { formControlSx } from '../../shared/ui/forms/formStyles';
import { activeRateFields, changeTimeUnit, durationInUnit, editDuration, rateTime, readRateWindow, readTimeSchedule, scheduledBoundary, scheduledTime,
  supportedEndpoint, textProblem, timePath, type RateTextField, type TimeDriveFields, type TimeField } from './timeDriveDraft';

interface Props {
  fields: TimeDriveFields;
  native: boolean;
  errors: Readonly<Record<string, string>>;
  setFieldRef: (path: string) => (element: HTMLElement | null) => void;
  onChange: (fields: TimeDriveFields) => void;
}

export function TimeDriveSection({ fields, native, errors, setFieldRef, onChange, group }: Props & { group: 'acquisition' | 'rate' }) {
  const { t } = useTranslation('methods');
  const units = [
    { value: 's', label: t('timeDrive.units.s') },
    { value: 'min', label: t('timeDrive.units.min') },
    { value: 'h', label: t('timeDrive.units.h') },
  ] as const;
  const analysisModes = [
    { value: 'None', label: t('timeDrive.analysisModes.None') },
    { value: 'Slope', label: t('timeDrive.analysisModes.Slope') },
    { value: 'Endpoint', label: t('timeDrive.analysisModes.Endpoint') },
  ] as const;
  const endpointModes = [
    { value: 'Automatic', label: t('timeDrive.endpointModes.Automatic') },
    { value: 'Manual', label: t('timeDrive.endpointModes.Manual') },
    { value: 'BaselineCorrected', label: t('timeDrive.endpointModes.BaselineCorrected') },
  ] as const;
  function feedback(field: string) {
    const id = timePath(field);
    return { inputRef: setFieldRef(id), error: Boolean(errors[id]), helperText: errors[id] };
  }
  function numeric(field: TimeField, label: string) {
    return <NumberInput label={label} required allowScientificNotation value={fields.values[field]}
      {...feedback(field)} onChange={value => onChange({ ...fields, values: { ...fields.values, [field]: value } })} />;
  }
  function resultText(field: RateTextField, label: string, active: boolean) {
    const { inputRef, error, helperText } = feedback(`rate.${field}`);
    const problem = textProblem(field, fields[field]);
    if (!active && !problem) return null;
    return <FormField key={field} label={label} error={error || Boolean(problem)} helperText={helperText ?? problem} required={active}>
      {attrs => <OutlinedInput id={attrs.id} inputProps={attrs} inputRef={inputRef} size="small" fullWidth
        sx={formControlSx} error={error || Boolean(problem)} required={active} value={fields[field]}
        onChange={event => onChange({ ...fields, [field]: event.target.value })} />}
    </FormField>;
  }
  function toggle(field: 'useBaseline' | 'calculateEnzyme' | 'calculateSubstrate', label: string) {
    return <FormControlLabel control={<Checkbox checked={fields[field]}
      onChange={(_, checked) => onChange({ ...fields, [field]: checked })} />} label={label} />;
  }

  const unit = fields.durationDisplayUnit ?? 's';
  if (group === 'acquisition') {
    return <FormSection title={t('timeDrive.acquisitionTitle')}>
      <FormGrid>
        {numeric('wavelengthNm', t('timeDrive.wavelength'))}
        <SearchSelect label={t('timeDrive.durationUnit')} value={unit} options={units} clearable={false} {...feedback('durationDisplayUnit')}
          onChange={value => { if (value) onChange(changeTimeUnit(fields, value)); }} />
        <NumberInput label={t('timeDrive.duration', { unit })} required allowScientificNotation value={fields.durationInput}
          {...feedback('durationSeconds')} onChange={value => onChange(editDuration(fields, value))} />
        <NumberInput label={t('timeDrive.interval')} required allowScientificNotation value={fields.values.intervalSeconds}
          {...feedback('intervalSeconds')} helperText={errors[timePath('intervalSeconds')] ?? (native ? '0.05–60 s' : '1–100 s')}
          onChange={value => onChange({ ...fields, values: { ...fields.values, intervalSeconds: value } })} />
        {numeric('responseSeconds', t('timeDrive.responseTime'))}
      </FormGrid>
    </FormSection>;
  }

  const mode = fields.rateMode ?? 'None';
  const modeFeedback = feedback('rate.mode');
  const unknownMode = !analysisModes.some(option => option.value === mode);
  const active = activeRateFields(fields);
  const enzyme = [resultText('enzymeName', t('timeDrive.enzymeName'), active.enzyme), resultText('enzymeUnit', t('timeDrive.enzymeUnit'), active.enzyme)];
  const substrate = [resultText('substrateName', t('timeDrive.substrateName'), active.substrate), resultText('substrateUnit', t('timeDrive.substrateUnit'), active.substrate)];
  return <FormSection title={t('timeDrive.rateTitle')}>
    <Box sx={{ display: 'grid', gap: 2, alignItems: 'start',
      gridTemplateColumns: 'repeat(auto-fit, minmax(min(100%, 300px), 1fr))' }}>
      <FormSection title={t('timeDrive.analysisSection')}>
        <Stack spacing={1.5}>
          <FormGrid>
            <FormField label={t('timeDrive.analysisMode')} error={modeFeedback.error || unknownMode}
              helperText={unknownMode ? t('timeDrive.unknownMode', { message: modeFeedback.helperText ?? t('timeDrive.selectValidMode'), value: JSON.stringify(mode) }) : modeFeedback.helperText}>
              {({ id, ...attrs }) => <ToggleButtonGroup size="small" color="primary" exclusive fullWidth
                aria-label={t('timeDrive.analysisMode')} value={mode} onChange={(_, next: unknown) => {
                  if (next === 'None' || next === 'Slope' || next === 'Endpoint') onChange({ ...fields, rateMode: next });
                }}>
                {analysisModes.map(({ value, label }, index) => <ToggleButton key={value} value={value} aria-label={label} {...attrs}
                  id={index === 0 ? id : undefined} ref={index === 0 ? modeFeedback.inputRef : undefined}>{label}</ToggleButton>)}
              </ToggleButtonGroup>}
            </FormField>
            {(active.endpoint || fields.endpointMode !== undefined && !supportedEndpoint(fields.endpointMode)) &&
              <SearchSelect<string> label={t('timeDrive.endpointMode')} value={fields.endpointMode ?? 'Automatic'} options={endpointModes}
                clearable={false} {...feedback('rate.endpointMode')}
                onChange={value => { if (value) onChange({ ...fields, endpointMode: value }); }} />}
            {active.slope && <>{numeric('rate.startSeconds', t('timeDrive.slopeStart'))}{numeric('rate.endSeconds', t('timeDrive.slopeEnd'))}</>}
            {active.manual && numeric('rate.endpointSeconds', t('timeDrive.manualEndpoint'))}
          </FormGrid>
          {active.slope && toggle('useBaseline', t('timeDrive.useBaseline'))}
          {active.baseline && <FormGrid>{numeric('rate.baselineStartSeconds', t('timeDrive.baselineStart'))}
            {numeric('rate.baselineEndSeconds', t('timeDrive.baselineEnd'))}</FormGrid>}
        </Stack>
      </FormSection>
      {(active.slope || active.endpoint || enzyme.some(Boolean) || substrate.some(Boolean)) &&
        <FormSection title={t('timeDrive.calculationSection')}>
          <Stack spacing={1.5}>
            {active.slope && toggle('calculateEnzyme', t('timeDrive.calculateEnzyme'))}
            {enzyme.some(Boolean) && <FormGrid>{active.enzyme && numeric('rate.enzymeFactor', t('timeDrive.enzymeFactor'))}{enzyme}</FormGrid>}
            {active.endpoint && toggle('calculateSubstrate', t('timeDrive.calculateSubstrate'))}
            {substrate.some(Boolean) && <FormGrid>{substrate}{active.substrate && <>
              {numeric('rate.substrateMolarMass', t('timeDrive.substrateMolarMass'))}{numeric('rate.substratePathLengthCm', t('timeDrive.substratePathLength'))}
              {numeric('rate.substrateExtinction', t('timeDrive.substrateExtinction'))}</>}</FormGrid>}
          </Stack>
        </FormSection>}
    </Box>
  </FormSection>;
}

export function TimeDriveSchedulePreview({ fields, native, onChange }: Pick<Props, 'fields' | 'native'> & { onChange?: Props['onChange'] }) {
  const { t } = useTranslation('methods');
  const [notice, setNotice] = useState<{ field: TimeField; value: string; text: string }>();
  const schedule = readTimeSchedule(fields, native);
  if (!schedule) return <Typography variant="body2" color="text.secondary">{t('timeDrive.preview.invalidSchedule')}</Typography>;
  const plan = schedule;
  const unit = fields.durationDisplayUnit ?? 's';
  const max = schedule.count - 1;
  const active = activeRateFields(fields);
  const position = (time: bigint) => Number(time) / Number(plan.end) * 100;
  const samplePosition = (index: number) => `${position(BigInt(index) * plan.step)}%`;
  const sampleText = (index: number) => `${durationInUnit(scheduledTime(schedule.step, index), unit)} ${unit}`;
  const nearestSample = (time: bigint) => Math.min(max, Number((2n * time + plan.step) / (2n * plan.step)));
  function visibleSamples(first: number, last: number) {
    const count = Math.min(last - first + 1, 25);
    return Array.from({ length: count }, (_, index) => first + (count === 1 ? 0 : Math.round(index * (last - first) / (count - 1))));
  }

  function range(start: TimeField, end: TimeField, label: string, value: number | number[], minimum = 1) {
    return <><Slider size="small" min={0} max={max} step={1} disableSwap sx={{ width: samplePosition(max) }}
      value={value}
      getAriaLabel={thumb => start === end ? label : t(thumb === 0 ? 'timeDrive.preview.thumbStart' : 'timeDrive.preview.thumbEnd', { label })}
      getAriaValueText={sampleText} valueLabelFormat={sampleText} valueLabelDisplay="auto"
      onChange={(_, value, thumb) => {
        const field = thumb === 0 ? start : end;
        const sample = typeof value === 'number' ? value : value[thumb];
        const text = scheduledBoundary(plan.step, sample, start === end ? 'exact' : thumb === 0 ? 'floor' : 'ceil');
        if (text === null) {
          setNotice({ field, value: fields.values[field], text: t('timeDrive.preview.precisionKept') });
          return;
        }
        const next = { ...fields, values: { ...fields.values, [field]: text } };
        if (start !== end && readRateWindow(next.values[start], next.values[end], plan, minimum).status !== 'valid') {
          setNotice({ field, value: fields.values[field], text: t('timeDrive.preview.windowTooFew', { min: minimum }) });
          return;
        }
        setNotice(text === scheduledTime(plan.step, sample) ? undefined
          : { field, value: text, text: t('timeDrive.preview.windowAligned') });
        onChange?.(next);
      }} />
      {notice && (notice.field === start || notice.field === end) && fields.values[notice.field] === notice.value &&
        <Typography role="status" variant="caption" color="text.secondary">{notice.text}</Typography>}
    </>;
  }

  function window(start: TimeField, end: TimeField, minimum: number, label: string, axisLabel: string, color: 'primary.main' | 'info.main') {
    const selected = readRateWindow(fields.values[start], fields.values[end], plan, minimum);
    const valid = selected.status === 'valid';
    // Do not collapse previously separate touch handles onto a single included tick.
    const distinctTicks = valid && selected.first !== selected.last;
    return <Stack spacing={0.5}>
      <Stack direction="row" spacing={0.5} sx={{ justifyContent: 'space-between', flexWrap: 'wrap' }}>
        <Typography variant="caption">{label}</Typography>
        <Typography variant="caption" color={valid ? 'text.secondary' : 'error.main'}>
          {valid ? t('timeDrive.preview.windowPoints', { count: selected.count.toLocaleString(getActiveLocale()) })
            : selected.status === 'too-few' ? t('timeDrive.preview.windowTooFewLabel', { count: selected.count, min: minimum }) : t('timeDrive.preview.windowInvalid')}
        </Typography>
      </Stack>
      {!onChange && (selected.status === 'valid' || selected.status === 'too-few') &&
        <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
          {t('timeDrive.preview.configuredRange', { start: fields.values[start], end: fields.values[end] })}
        </Typography>}
      {valid && <>
        <Box aria-hidden sx={{ height: 8, borderBottom: 1, borderColor: 'divider', position: 'relative' }}>
          <Box sx={{ position: 'absolute', insetBlockEnd: 0, left: `${position(selected.start)}%`,
            width: `${position(selected.end - selected.start)}%`, height: 4, bgcolor: color, opacity: 0.4 }} />
          {visibleSamples(selected.first, selected.last).map(index =>
            <Box key={index} sx={{ position: 'absolute', insetBlockEnd: 0, left: samplePosition(index),
              height: 6, borderLeft: 1, borderColor: color }} />)}
        </Box>
        <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
          {selected.first === selected.last ? sampleText(selected.first)
            : `${sampleText(selected.first)} – ${sampleText(selected.last)}`}
        </Typography>
      </>}
      {onChange && (selected.status === 'valid' || selected.status === 'too-few') &&
        range(start, end, axisLabel, distinctTicks ? [selected.first, selected.last]
          : [nearestSample(selected.start), nearestSample(selected.end)], minimum)}
    </Stack>;
  }

  const manual = active.manual ? rateTime(fields.values['rate.endpointSeconds']) : null;
  const validManual = manual !== null && manual >= 0n && manual <= plan.end;

  return <Stack component="section" spacing={1.25} aria-label={t('timeDrive.preview.ariaLabel')} sx={{ mb: 2 }}>
    <Typography variant="subtitle2">{t('timeDrive.preview.pointsCount', { count: schedule.count.toLocaleString(getActiveLocale()) })}</Typography>
    <Box aria-hidden sx={{ height: 8, borderBottom: 1, borderColor: 'divider', position: 'relative' }}>
      {visibleSamples(0, max).map(index =>
        <Box key={index} sx={{ position: 'absolute', insetBlock: 0, left: samplePosition(index),
          borderLeft: 1, borderColor: 'text.secondary' }} />)}
    </Box>
    <Stack direction="row" sx={{ justifyContent: 'space-between' }} spacing={1}>
      <Typography variant="caption">0 {unit}</Typography>
      <Typography variant="caption" sx={{ textAlign: 'end', overflowWrap: 'anywhere' }}>
        {durationInUnit(fields.values.durationSeconds, unit)} {unit}
      </Typography>
    </Stack>
    <Typography variant="caption" color="text.secondary">{t('timeDrive.preview.intervalMeta', { interval: fields.values.intervalSeconds, last: sampleText(max) })}</Typography>
    {active.slope && window('rate.startSeconds', 'rate.endSeconds', 2, t('timeDrive.preview.slopeWindow'), t('timeDrive.preview.slopeAxis'), 'primary.main')}
    {active.manual && <Stack spacing={0.5}>
      <Typography variant="caption">{t('timeDrive.preview.manualEndpoint')}</Typography>
      {validManual ? <>
        <Box aria-hidden sx={{ height: 8, borderBottom: 1, borderColor: 'divider', position: 'relative' }}>
          <Box sx={{ position: 'absolute', insetBlock: 0, borderLeft: 2, borderColor: 'primary.main',
            left: `${position(manual)}%` }} />
        </Box>
        <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
          {durationInUnit(fields.values['rate.endpointSeconds'], unit)} {unit}
          {manual % plan.step !== 0n && t('timeDrive.preview.offGrid')}
        </Typography>
        {onChange && range('rate.endpointSeconds', 'rate.endpointSeconds', t('timeDrive.preview.endpointAxis'), nearestSample(manual))}
      </> : <Typography variant="caption" color="error.main">{t('timeDrive.preview.invalidEndpoint')}</Typography>}
    </Stack>}
    {active.baseline && window('rate.baselineStartSeconds', 'rate.baselineEndSeconds', 1, t('timeDrive.preview.baselineWindow'), t('timeDrive.preview.baselineAxis'), 'info.main')}
    <Typography variant="caption" color="text.secondary">{t('timeDrive.preview.disclaimer')}</Typography>
  </Stack>;
}
