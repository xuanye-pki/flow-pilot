import { useState } from 'react';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import OutlinedInput from '@mui/material/OutlinedInput';
import Slider from '@mui/material/Slider';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { NumberInput } from '../../shared/ui/inputs/NumberInput';
import { FormField, FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import { formControlSx } from '../../shared/ui/forms/formStyles';
import { activeRateFields, changeTimeUnit, durationInUnit, editDuration, readTimeSchedule, scheduledBoundary, scheduledTime,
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

  const active = activeRateFields(fields);
  const enzyme = [resultText('enzymeName', '酶活性名称', active.enzyme), resultText('enzymeUnit', '酶活性单位', active.enzyme)];
  const substrate = [resultText('substrateName', '底物名称', active.substrate), resultText('substrateUnit', '底物单位', active.substrate)];
  return <FormSection title="速率分析 (Rate)">
    <Stack spacing={1.5}>
      <FormGrid>
        <SearchSelect<string> label="分析模式" value={fields.rateMode ?? 'None'} options={analysisModes} clearable={false} {...feedback('rate.mode')}
          onChange={value => { if (value) onChange({ ...fields, rateMode: value }); }} />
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
      {active.slope && toggle('calculateEnzyme', '设置酶活性参数')}
      {enzyme.some(Boolean) && <FormGrid>{active.enzyme && numeric('rate.enzymeFactor', '酶活性系数')}{enzyme}</FormGrid>}
      {active.endpoint && toggle('calculateSubstrate', '设置底物浓度参数')}
      {substrate.some(Boolean) && <FormGrid>{substrate}{active.substrate && <>
        {numeric('rate.substrateMolarMass', '摩尔质量 (g/mol)')}{numeric('rate.substratePathLengthCm', '光程 (cm)')}
        {numeric('rate.substrateExtinction', '消光系数 (L/(mmol·cm))')}</>}</FormGrid>}
    </Stack>
  </FormSection>;
}

export function TimeDriveSchedulePreview({ fields, native, onChange }: Pick<Props, 'fields' | 'native'> & { onChange?: Props['onChange'] }) {
  const [notice, setNotice] = useState<{ field: TimeField; value: string; text: string }>();
  const schedule = readTimeSchedule(fields, native);
  if (!schedule) return <Typography variant="body2" color="text.secondary">时序参数无效，无法预览计划采样。</Typography>;
  const unit = fields.durationDisplayUnit ?? 's';
  const max = schedule.count - 1;
  const active = activeRateFields(fields);
  const sampleText = (index: number) => `${durationInUnit(scheduledTime(schedule.step, index), unit)} ${unit}`;

  function range(start: TimeField, end: TimeField, label: string) {
    const index = (field: TimeField, fallback: number) => {
      const raw = fields.values[field];
      return !raw.trim() || !Number.isFinite(Number(raw)) ? fallback
        : Math.max(0, Math.min(max, Math.round(Number(raw) / schedule!.interval)));
    };
    const a = index(start, 0), b = index(end, max);
    return <><Slider size="small" min={0} max={max} step={1} disableSwap
      value={start === end ? a : [Math.min(a, b), Math.max(a, b)]}
      getAriaLabel={thumb => `${label}${start === end ? '' : thumb === 0 ? '起点' : '终点'}`}
      getAriaValueText={sampleText} valueLabelFormat={sampleText} valueLabelDisplay="auto"
      onChange={(_, value, thumb) => {
        const field = thumb === 0 ? start : end;
        const sample = typeof value === 'number' ? value : value[thumb];
        const text = scheduledBoundary(schedule!.step, sample, start === end ? 'exact' : thumb === 0 ? 'floor' : 'ceil');
        if (text === null) {
          setNotice({ field, value: fields.values[field], text: '该采样时刻超出可保存精度，已保留原终点。' });
          return;
        }
        setNotice(text === scheduledTime(schedule!.step, sample) ? undefined
          : { field, value: text, text: '采样时刻超出可保存精度，区间已向外对齐，仍包含该点。' });
        onChange?.({ ...fields, values: { ...fields.values, [field]: text } });
      }} />
      {notice && (notice.field === start || notice.field === end) && fields.values[notice.field] === notice.value &&
        <Typography role="status" variant="caption" color="text.secondary">{notice.text}</Typography>}
    </>;
  }

  return <Stack component="section" spacing={1.25} aria-label="计划采样预览" sx={{ mb: 2 }}>
    <Typography variant="subtitle2">{schedule.count.toLocaleString('zh-CN')} 个计划采样点</Typography>
    <Box aria-hidden sx={{ height: 8, borderBottom: 1, borderColor: 'divider', position: 'relative' }}>
      <Box sx={{ position: 'absolute', insetBlock: 0, insetInlineStart: 0,
        width: Math.min(100, max * schedule.interval / schedule.duration * 100) + '%',
        display: 'flex', justifyContent: 'space-between' }}>
        {Array.from({ length: Math.min(schedule.count, 32) }, (_, index) =>
          <Box key={index} sx={{ borderLeft: 1, borderColor: 'text.secondary' }} />)}
      </Box>
    </Box>
    <Stack direction="row" sx={{ justifyContent: 'space-between' }} spacing={1}>
      <Typography variant="caption">0 {unit}</Typography>
      <Typography variant="caption">{durationInUnit(fields.values.durationSeconds, unit)} {unit}</Typography>
    </Stack>
    <Typography variant="caption" color="text.secondary">采样间隔 {fields.values.intervalSeconds} s · 末点 {sampleText(max)}</Typography>
    {onChange && active.slope && <Box><Typography variant="caption">斜率区间</Typography>
      {range('rate.startSeconds', 'rate.endSeconds', '斜率轴')}</Box>}
    {onChange && active.manual && <Box><Typography variant="caption">手动终点</Typography>
      {range('rate.endpointSeconds', 'rate.endpointSeconds', '终点轴')}</Box>}
    {onChange && active.baseline && <Box><Typography variant="caption">基线区间</Typography>
      {range('rate.baselineStartSeconds', 'rate.baselineEndSeconds', '基线轴')}</Box>}
    <Typography variant="caption" color="text.secondary">仅显示时间安排，未采集数据，不计算分析结果。</Typography>
  </Stack>;
}
