import { useState } from 'react';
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

const units = [{ value: 's', label: '秒 (s)' }, { value: 'min', label: '分 (min)' }, { value: 'h', label: '小时 (h)' }] as const;
const analysisModes = [{ value: 'None', label: '无' }, { value: 'Slope', label: '斜率 (Slope)' },
  { value: 'Endpoint', label: '终点 (Endpoint)' }] as const;
const endpointModes = [{ value: 'Automatic', label: '自动' }, { value: 'Manual', label: '手动' },
  { value: 'BaselineCorrected', label: '基线校正' }] as const;

interface Props {
  fields: TimeDriveFields;
  native: boolean;
  errors: Readonly<Record<string, string>>;
  setFieldRef: (path: string) => (element: HTMLElement | null) => void;
  onChange: (fields: TimeDriveFields) => void;
}

export function TimeDriveSection({ fields, native, errors, setFieldRef, onChange, group }: Props & { group: 'acquisition' | 'rate' }) {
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
    return <FormSection title="Time Drive · 采集参数">
      <FormGrid>
        {numeric('wavelengthNm', '波长 (nm)')}
        <SearchSelect label="时长单位" value={unit} options={units} clearable={false} {...feedback('durationDisplayUnit')}
          onChange={value => { if (value) onChange(changeTimeUnit(fields, value)); }} />
        <NumberInput label={`采集时长 (${unit})`} required allowScientificNotation value={fields.durationInput}
          {...feedback('durationSeconds')} onChange={value => onChange(editDuration(fields, value))} />
        <NumberInput label="采样间隔 (s)" required allowScientificNotation value={fields.values.intervalSeconds}
          {...feedback('intervalSeconds')} helperText={errors[timePath('intervalSeconds')] ?? (native ? '0.05–60 s' : '1–100 s')}
          onChange={value => onChange({ ...fields, values: { ...fields.values, intervalSeconds: value } })} />
        {numeric('responseSeconds', '响应时间 (s)')}
      </FormGrid>
    </FormSection>;
  }

  const mode = fields.rateMode ?? 'None';
  const modeFeedback = feedback('rate.mode');
  const unknownMode = !analysisModes.some(option => option.value === mode);
  const active = activeRateFields(fields);
  const enzyme = [resultText('enzymeName', '酶活性名称', active.enzyme), resultText('enzymeUnit', '酶活性单位', active.enzyme)];
  const substrate = [resultText('substrateName', '底物名称', active.substrate), resultText('substrateUnit', '底物单位', active.substrate)];
  return <FormSection title="速率分析 (Rate)">
    <Box sx={{ display: 'grid', gap: 2, alignItems: 'start',
      gridTemplateColumns: 'repeat(auto-fit, minmax(min(100%, 300px), 1fr))' }}>
      <FormSection title="分析">
        <Stack spacing={1.5}>
          <FormGrid>
            <FormField label="分析模式" error={modeFeedback.error || unknownMode}
              helperText={unknownMode ? `${modeFeedback.helperText ?? '请选择有效的分析模式。'} 当前值：${JSON.stringify(mode)}` : modeFeedback.helperText}>
              {({ id, ...attrs }) => <ToggleButtonGroup size="small" color="primary" exclusive fullWidth
                aria-label="分析模式" value={mode} onChange={(_, next: unknown) => {
                  if (next === 'None' || next === 'Slope' || next === 'Endpoint') onChange({ ...fields, rateMode: next });
                }}>
                {analysisModes.map(({ value, label }, index) => <ToggleButton key={value} value={value} aria-label={label} {...attrs}
                  id={index === 0 ? id : undefined} ref={index === 0 ? modeFeedback.inputRef : undefined}>{label}</ToggleButton>)}
              </ToggleButtonGroup>}
            </FormField>
            {(active.endpoint || fields.endpointMode !== undefined && !supportedEndpoint(fields.endpointMode)) &&
              <SearchSelect<string> label="终点模式" value={fields.endpointMode ?? 'Automatic'} options={endpointModes}
                clearable={false} {...feedback('rate.endpointMode')}
                onChange={value => { if (value) onChange({ ...fields, endpointMode: value }); }} />}
            {active.slope && <>{numeric('rate.startSeconds', '斜率起点 (s)')}{numeric('rate.endSeconds', '斜率终点 (s)')}</>}
            {active.manual && numeric('rate.endpointSeconds', '手动终点 (s)')}
          </FormGrid>
          {active.slope && toggle('useBaseline', '使用基线校正')}
          {active.baseline && <FormGrid>{numeric('rate.baselineStartSeconds', '基线起点 (s)')}
            {numeric('rate.baselineEndSeconds', '基线终点 (s)')}</FormGrid>}
        </Stack>
      </FormSection>
      {(active.slope || active.endpoint || enzyme.some(Boolean) || substrate.some(Boolean)) &&
        <FormSection title="计算">
          <Stack spacing={1.5}>
            {active.slope && toggle('calculateEnzyme', '设置酶活性参数')}
            {enzyme.some(Boolean) && <FormGrid>{active.enzyme && numeric('rate.enzymeFactor', '酶活性系数')}{enzyme}</FormGrid>}
            {active.endpoint && toggle('calculateSubstrate', '设置底物浓度参数')}
            {substrate.some(Boolean) && <FormGrid>{substrate}{active.substrate && <>
              {numeric('rate.substrateMolarMass', '摩尔质量 (g/mol)')}{numeric('rate.substratePathLengthCm', '光程 (cm)')}
              {numeric('rate.substrateExtinction', '消光系数 (L/(mmol·cm))')}</>}</FormGrid>}
          </Stack>
        </FormSection>}
    </Box>
  </FormSection>;
}

export function TimeDriveSchedulePreview({ fields, native, onChange }: Pick<Props, 'fields' | 'native'> & { onChange?: Props['onChange'] }) {
  const [notice, setNotice] = useState<{ field: TimeField; value: string; text: string }>();
  const schedule = readTimeSchedule(fields, native);
  if (!schedule) return <Typography variant="body2" color="text.secondary">时序参数无效，无法预览计划采样。</Typography>;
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
      getAriaLabel={thumb => `${label}${start === end ? '' : thumb === 0 ? '起点' : '终点'}`}
      getAriaValueText={sampleText} valueLabelFormat={sampleText} valueLabelDisplay="auto"
      onChange={(_, value, thumb) => {
        const field = thumb === 0 ? start : end;
        const sample = typeof value === 'number' ? value : value[thumb];
        const text = scheduledBoundary(plan.step, sample, start === end ? 'exact' : thumb === 0 ? 'floor' : 'ceil');
        if (text === null) {
          setNotice({ field, value: fields.values[field], text: '该采样时刻超出可保存精度，已保留原终点。' });
          return;
        }
        const next = { ...fields, values: { ...fields.values, [field]: text } };
        if (start !== end && readRateWindow(next.values[start], next.values[end], plan, minimum).status !== 'valid') {
          setNotice({ field, value: fields.values[field], text: `区间必须包含至少 ${minimum} 个计划点，已保留原边界。` });
          return;
        }
        setNotice(text === scheduledTime(plan.step, sample) ? undefined
          : { field, value: text, text: '采样时刻超出可保存精度，区间已向外对齐，仍包含该点。' });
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
          {valid ? `${selected.count.toLocaleString('zh-CN')} 个计划点`
            : selected.status === 'too-few' ? `仅 ${selected.count} 个计划点，至少需要 ${minimum} 个` : '区间无效'}
        </Typography>
      </Stack>
      {!onChange && (selected.status === 'valid' || selected.status === 'too-few') &&
        <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
          设置范围 {fields.values[start]} s – {fields.values[end]} s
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

  return <Stack component="section" spacing={1.25} aria-label="计划采样预览" sx={{ mb: 2 }}>
    <Typography variant="subtitle2">{schedule.count.toLocaleString('zh-CN')} 个计划采样点</Typography>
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
    <Typography variant="caption" color="text.secondary">采样间隔 {fields.values.intervalSeconds} s · 末点 {sampleText(max)}</Typography>
    {active.slope && window('rate.startSeconds', 'rate.endSeconds', 2, '斜率区间', '斜率轴', 'primary.main')}
    {active.manual && <Stack spacing={0.5}>
      <Typography variant="caption">手动终点</Typography>
      {validManual ? <>
        <Box aria-hidden sx={{ height: 8, borderBottom: 1, borderColor: 'divider', position: 'relative' }}>
          <Box sx={{ position: 'absolute', insetBlock: 0, borderLeft: 2, borderColor: 'primary.main',
            left: `${position(manual)}%` }} />
        </Box>
        <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
          {durationInUnit(fields.values['rate.endpointSeconds'], unit)} {unit}
          {manual % plan.step !== 0n && ' · 不在计划采样点上'}
        </Typography>
        {onChange && range('rate.endpointSeconds', 'rate.endpointSeconds', '终点轴', nearestSample(manual))}
      </> : <Typography variant="caption" color="error.main">终点无效</Typography>}
    </Stack>}
    {active.baseline && window('rate.baselineStartSeconds', 'rate.baselineEndSeconds', 1, '基线区间', '基线轴', 'info.main')}
    <Typography variant="caption" color="text.secondary">仅显示时间安排，未采集数据，不计算分析结果。</Typography>
  </Stack>;
}
