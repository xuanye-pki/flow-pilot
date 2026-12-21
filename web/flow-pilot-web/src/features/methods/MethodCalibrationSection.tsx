import { useEffect, useRef, useState } from 'react';
import { useTheme } from '@mui/material/styles';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import Typography from '@mui/material/Typography';
import { LineChart, ScatterChart } from 'echarts/charts';
import { GridComponent, TooltipComponent } from 'echarts/components';
import { init, use, type EChartsType } from 'echarts/core';
import { CanvasRenderer } from 'echarts/renderers';
import { colors, typography } from '../../shared/tokens/designTokens';
import { FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { NumberInput } from '../../shared/ui/inputs/NumberInput';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import {
  calibrationField, exactCalibrationNumber, responseField, setStandard, standardLevels, standardRows, validCalibrationLimit,
  type CalibrationFields, type CalibrationLimitInput, type CalibrationPreview,
} from './calibrationDraft';
import { usesPreparedConcentration, type EffectiveSampleConcentrations, type SampleTemplate } from './methodSampleTemplate';

use([LineChart, ScatterChart, GridComponent, TooltipComponent, CanvasRenderer]);

type FieldsProps = {
  value: CalibrationFields;
  onChange: (fields: CalibrationFields) => void;
  inputRef: (key: string) => (node: HTMLElement | null) => void;
  feedback: (key: string) => { error: boolean; helperText?: string };
};

const choices = [
  { value: 'MultiStandard', label: '多标准' }, { value: 'SingleStandard', label: '单标准' },
  { value: 'Factor', label: '因子' }, { value: 'SlopeIntercept', label: '斜率与截距' },
];
const fitTypes = [
  { value: 'Linear', label: '线性' }, { value: 'Quadratic', label: '二次' }, { value: 'Cubic', label: '三次' },
];

export function CalibrationModel({ value, onChange, inputRef, feedback }: FieldsProps) {
  const [focusedLimit, setFocusedLimit] = useState<CalibrationLimitInput>();
  const multi = value.type === 'MultiStandard';
  const update = <K extends keyof CalibrationFields>(key: K, next: CalibrationFields[K]) => onChange({ ...value, [key]: next });
  const toggle = (key: 'forceRecalibration' | 'checkR2' | 'checkStandardTolerance' | 'checkControlTolerance' | 'allowExtrapolation', label: string) =>
    <FormControlLabel label={label} control={<Checkbox checked={value[key]} onChange={(_, checked) => update(key, checked)} />} />;
  const input = (key: CalibrationLimitInput, enabled: boolean, label: string, unitLabel?: string) => {
    const field = calibrationField(key === 'recalDaysInput' ? 'recalDays' : key);
    const valid = validCalibrationLimit(key, value[key]);
    // An inactive invalid field must stay repairable. Finish typing before disabling a repaired value.
    return <Box onFocus={() => setFocusedLimit(key)}>
      <NumberInput label={label} value={value[key]} onChange={text => update(key, text)}
        onBlur={() => setFocusedLimit(current => current === key ? undefined : current)}
        disabled={!enabled && valid && focusedLimit !== key}
        warning={!enabled && !valid ? '关闭后仍需修正此值。' : undefined}
        unitLabel={unitLabel} integer={key === 'recalDaysInput'} allowScientificNotation={key !== 'recalDaysInput'}
        inputRef={inputRef(field)} {...feedback(field)} />
    </Box>;
  };

  return <>
    <FormSection title="校准模型与重校准">
      <FormGrid>
        <SearchSelect label="校准类型" required clearable={false} options={choices} value={value.type}
          inputRef={inputRef(calibrationField('type'))} {...feedback(calibrationField('type'))}
          onChange={next => { if (next !== null) update('type', next); }} />
        <SearchSelect label="曲线拟合" required clearable={false} options={fitTypes} value={value.curveType} disabled={!multi}
          inputRef={inputRef(calibrationField('curveType'))} {...feedback(calibrationField('curveType'))}
          onChange={next => { if (next !== null) update('curveType', next); }} />
        <FormControlLabel label="强制过原点" control={<Checkbox disabled={!multi}
          checked={multi ? value.forceZero : value.type !== 'SlopeIntercept'}
          onChange={(_, checked) => update('forceZero', checked)} />} />
        <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
          {toggle('forceRecalibration', '强制定期重校准')}
          {input('recalDaysInput', value.forceRecalibration, '重校准周期', '天')}
        </Stack>
      </FormGrid>
    </FormSection>
    <FormSection title="接受条件">
      <FormGrid>
        {toggle('checkR2', '检查决定系数（R²）')}{input('r2Limit', value.checkR2, 'R² 阈值')}
        {toggle('checkStandardTolerance', '检查标准容差')}{input('standardTolerance', value.checkStandardTolerance, '标准容差', '%')}
        {toggle('checkControlTolerance', '检查质控容差')}{input('controlTolerance', value.checkControlTolerance, '质控容差', '%')}
        {toggle('allowExtrapolation', '允许超出校准范围外推')}
      </FormGrid>
    </FormSection>
  </>;
}

const messages: Record<string, string> = {
  NoPositiveLevel: '请选择一个非零正浓度标准水平。',
  IncompleteStandards: '请补齐参与拟合的标准浓度和响应。',
  InsufficientIndependentLevels: '独立标准水平不足，无法拟合。',
  UnrepresentablePreview: '当前输入无法生成有限、可显示的曲线。',
};
const readable = (n: number) => String(Number(n.toPrecision(6)));

function CalibrationPlot({ preview, units }: { preview: CalibrationPreview; units: string }) {
  const theme = useTheme();
  const element = useRef<HTMLDivElement>(null);
  const chart = useRef<EChartsType | null>(null);
  useEffect(() => {
    const host = element.current;
    if (!host?.clientWidth || !host.clientHeight || typeof ResizeObserver === 'undefined') return;
    const instance = init(host);
    chart.current = instance;
    const resize = new ResizeObserver(() => instance.resize());
    resize.observe(host);
    return () => { chart.current = null; resize.disconnect(); instance.dispose(); };
  }, []);
  useEffect(() => {
    const tokens = colors[theme.palette.mode];
    const axisStyle = { axisLabel: { color: tokens.textSecondary, fontSize: typography.chartLabel.fontSize },
      axisLine: { lineStyle: { color: tokens.borderStrong } }, splitLine: { lineStyle: { color: tokens.border } }, nameTextStyle: { color: tokens.textSecondary } };
    chart.current?.setOption({
      animation: false, color: [tokens.accent, colors.series.teal], tooltip: { trigger: 'item', renderMode: 'richText' },
      grid: { left: 64, right: 24, top: 23, bottom: 42 },
      xAxis: { ...axisStyle, type: 'value', name: `浓度 (${units})`, nameLocation: 'middle', nameGap: 26 },
      yAxis: { ...axisStyle, type: 'value', name: '响应' },
      series: [
        { name: '拟合曲线', type: 'line', showSymbol: false, data: preview.curve.map(point => [point.concentration, point.response]) },
        { name: '标准响应', type: 'scatter', data: preview.points.map(point => [point.concentration, point.response]) },
      ],
    });
  }, [preview, theme.palette.mode, units]);

  return <Box ref={element} role="img" aria-label={`校准预览图，${preview.points.length} 个标准响应`}
    sx={{ height: 248, minWidth: 0 }} />;
}

export function MethodCalibrationSection({ value, onChange, inputRef, feedback, template, units, preview, previewReady, effective,
  preserveEmptyResponseIds, explicitPreparedLevel }: FieldsProps & {
  template: SampleTemplate | null | undefined;
  units: string;
  preview?: CalibrationPreview | null;
  previewReady: boolean;
  effective?: EffectiveSampleConcentrations;
  preserveEmptyResponseIds?: ReadonlySet<string>;
  explicitPreparedLevel?: boolean;
}) {
  const dissolved = usesPreparedConcentration(template);
  const rows = standardRows(template, value, effective);
  const { levels, selected } = standardLevels(rows, value);
  const single = value.type === 'SingleStandard';
  const authored = exactCalibrationNumber(value.standardLevel);
  const selectedLevel = explicitPreparedLevel && single ? (authored && levels.includes(authored) ? authored : null) : selected || null;
  const shown = single && selectedLevel ? rows.filter(row => row.excluded || row.concentration === selectedLevel ||
    (dissolved && feedback(responseField(row.row.id)).error)) : rows;
  const factor = value.type === 'Factor';
  const manual = value.type === 'SlopeIntercept';
  const measurementById = new Map(preview?.points.map(point => [point.rowId, point]) ?? []);
  const totals = new Map<string, number>();
  const labels = new Map<string, string>();
  for (const { row } of rows) totals.set(row.sampleId, (totals.get(row.sampleId) ?? 0) + 1);
  const nextOrder = new Map<string, number>();
  for (const { row } of rows) {
    const total = totals.get(row.sampleId)!;
    const order = (nextOrder.get(row.sampleId) ?? 0) + 1;
    nextOrder.set(row.sampleId, order);
    labels.set(row.id, total === 1 ? row.sampleId : `${row.sampleId} (${order}/${total})`);
  }
  const numeric = (key: 'factor' | 'slope' | 'intercept', label: string) => <NumberInput label={label} required
    value={value[key]} allowScientificNotation inputRef={inputRef(calibrationField(key))}
    {...feedback(calibrationField(key))} onChange={text => onChange({ ...value, [key]: text })} />;
  return <Stack spacing={1.5}>
    <Typography variant="h2" ref={inputRef('calibration')} tabIndex={-1}>校准</Typography>
    {(factor || manual) && <FormSection title={factor ? '浓度 = 响应 × 因子' : '响应 = 截距 + 斜率 × 浓度'}>
      <FormGrid>{factor ? numeric('factor', '校准因子') : <>{numeric('slope', '斜率')}{numeric('intercept', '截距')}</>}</FormGrid>
    </FormSection>}
    <FormSection title="标准">
      {single && levels.length > 0 && <SearchSelect label={`标准水平 (${units})`} clearable={false} value={selectedLevel}
        warning={explicitPreparedLevel && !selectedLevel ? '切换为单标准后，请明确选择用于另存的标准水平。' : undefined}
        options={levels.map(value => ({ value, label: value }))} inputRef={inputRef(calibrationField('standardLevel'))}
        {...feedback(calibrationField('standardLevel'))} onChange={standardLevel => {
          if (standardLevel !== null) onChange({ ...value, standardLevel });
        }} />}
      {shown.length === 0 ? <Typography variant="body2" color="text.secondary">请在样品信息中添加标准样品。</Typography> :
        <Box sx={{ overflowX: 'auto' }}>
          <Table size="small" aria-label="标准响应">
            <TableHead><TableRow>
              <TableCell>样品名称</TableCell><TableCell align="right">浓度 ({units})</TableCell>
              <TableCell>响应</TableCell><TableCell align="right">残差</TableCell><TableCell align="center">排除</TableCell>
            </TableRow></TableHead>
            <TableBody>{shown.map(({ row, response, excluded, concentration }) => {
              const field = responseField(row.id);
              const sample = labels.get(row.id)!;
              const residual = measurementById.get(row.id)?.residual;
              const preserveEmpty = preserveEmptyResponseIds?.has(row.id);
              return <TableRow key={row.id}>
                <TableCell component="th" scope="row">{sample}</TableCell>
                <TableCell align="right" sx={typography.scientificNumber}>{(dissolved ? concentration : row.concentration) || '—'}</TableCell>
                <TableCell sx={{ minWidth: 136, '& .MuiFormLabel-root': {
                  position: 'absolute', width: '1px', height: '1px', overflow: 'hidden', clipPath: 'inset(50%)', whiteSpace: 'nowrap',
                } }}>
                  <NumberInput label={`响应 · ${sample}`} value={response} disabled={excluded} allowScientificNotation
                    inputRef={inputRef(field)} {...feedback(field)}
                    onChange={response => onChange(setStandard(value, row.id, { response }, preserveEmpty))} />
                </TableCell>
                <TableCell align="right" sx={typography.scientificNumber}>{residual == null ? '—' : readable(residual)}</TableCell>
                <TableCell align="center"><Checkbox checked={excluded}
                  slotProps={{ input: { 'aria-label': `排除 ${sample}` } }}
                  onChange={(_, excluded) => onChange(setStandard(value, row.id, { excluded }, preserveEmpty))} /></TableCell>
              </TableRow>;
            })}</TableBody>
          </Table>
        </Box>}
    </FormSection>
    <FormSection title="校准曲线预览（非正式结果）">
      {preview?.coefficients ? <Stack direction="row" spacing={2} useFlexGap sx={{ flexWrap: 'wrap' }}>
        {preview.coefficients.map((v, i) => <Typography key={i} variant="body2" sx={typography.scientificNumber}>a{i} = {readable(v)}</Typography>)}
        <Typography variant="body2" color={preview.rSquaredMeetsLimit === false ? 'error' : undefined}>
          R² = {preview.rSquared?.toFixed(6) ?? '—'}
          {preview.rSquaredMeetsLimit === false ? '（低于阈值）' : ''}
        </Typography>
      </Stack> : <Typography variant="body2" color="text.secondary" role="status">
        {preview ? messages[preview.status] ?? '当前无可用预览。'
          : previewReady ? '暂无预览，请检查配置。' : '正在核对校准配置…'}
      </Typography>}
      {preview && (preview.curve.length > 0 || preview.points.length > 0) && <CalibrationPlot preview={preview} units={units} />}
    </FormSection>
  </Stack>;
}
