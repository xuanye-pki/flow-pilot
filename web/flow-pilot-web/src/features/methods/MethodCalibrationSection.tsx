import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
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

export function CalibrationModel({ value, onChange, inputRef, feedback }: FieldsProps) {
  const { t } = useTranslation('methods');
  const [focusedLimit, setFocusedLimit] = useState<CalibrationLimitInput>();
  const multi = value.type === 'MultiStandard';
  const choiceOptions = [
    { value: 'MultiStandard', label: t('calibration.choices.MultiStandard') },
    { value: 'SingleStandard', label: t('calibration.choices.SingleStandard') },
    { value: 'Factor', label: t('calibration.choices.Factor') },
    { value: 'SlopeIntercept', label: t('calibration.choices.SlopeIntercept') },
  ];
  const fitOptions = [
    { value: 'Linear', label: t('calibration.fitTypes.Linear') },
    { value: 'Quadratic', label: t('calibration.fitTypes.Quadratic') },
    { value: 'Cubic', label: t('calibration.fitTypes.Cubic') },
  ];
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
        warning={!enabled && !valid ? t('calibration.inactiveInvalidWarning') : undefined}
        unitLabel={unitLabel} integer={key === 'recalDaysInput'} allowScientificNotation={key !== 'recalDaysInput'}
        inputRef={inputRef(field)} {...feedback(field)} />
    </Box>;
  };

  return <>
    <FormSection title={t('calibration.modelSection')}>
      <FormGrid>
        <SearchSelect label={t('calibration.type')} required clearable={false} options={choiceOptions} value={value.type}
          inputRef={inputRef(calibrationField('type'))} {...feedback(calibrationField('type'))}
          onChange={next => { if (next !== null) update('type', next); }} />
        <SearchSelect label={t('calibration.curveType')} required clearable={false} options={fitOptions} value={value.curveType} disabled={!multi}
          inputRef={inputRef(calibrationField('curveType'))} {...feedback(calibrationField('curveType'))}
          onChange={next => { if (next !== null) update('curveType', next); }} />
        <FormControlLabel label={t('calibration.forceZero')} control={<Checkbox disabled={!multi}
          checked={multi ? value.forceZero : value.type !== 'SlopeIntercept'}
          onChange={(_, checked) => update('forceZero', checked)} />} />
        <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
          {toggle('forceRecalibration', t('calibration.forceRecalibration'))}
          {input('recalDaysInput', value.forceRecalibration, t('calibration.recalDays'), t('calibration.recalDaysUnit'))}
        </Stack>
      </FormGrid>
    </FormSection>
    <FormSection title={t('calibration.acceptanceSection')}>
      <FormGrid>
        {toggle('checkR2', t('calibration.checkR2'))}{input('r2Limit', value.checkR2, t('calibration.r2Limit'))}
        {toggle('checkStandardTolerance', t('calibration.checkStandardTolerance'))}{input('standardTolerance', value.checkStandardTolerance, t('calibration.standardTolerance'), '%')}
        {toggle('checkControlTolerance', t('calibration.checkControlTolerance'))}{input('controlTolerance', value.checkControlTolerance, t('calibration.controlTolerance'), '%')}
        {toggle('allowExtrapolation', t('calibration.allowExtrapolation'))}
      </FormGrid>
    </FormSection>
  </>;
}

const messageKeys: Record<string, 'calibration.messages.NoPositiveLevel' | 'calibration.messages.IncompleteStandards' | 'calibration.messages.InsufficientIndependentLevels' | 'calibration.messages.UnrepresentablePreview'> = {
  NoPositiveLevel: 'calibration.messages.NoPositiveLevel',
  IncompleteStandards: 'calibration.messages.IncompleteStandards',
  InsufficientIndependentLevels: 'calibration.messages.InsufficientIndependentLevels',
  UnrepresentablePreview: 'calibration.messages.UnrepresentablePreview',
};
const readable = (n: number) => String(Number(n.toPrecision(6)));

function CalibrationPlot({ preview, units }: { preview: CalibrationPreview; units: string }) {
  const { t } = useTranslation('methods');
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
      xAxis: { ...axisStyle, type: 'value', name: t('calibration.axisConcentration', { unit: units }), nameLocation: 'middle', nameGap: 26 },
      yAxis: { ...axisStyle, type: 'value', name: t('calibration.axisResponse') },
      series: [
        { name: t('calibration.seriesFit'), type: 'line', showSymbol: false, data: preview.curve.map(point => [point.concentration, point.response]) },
        { name: t('calibration.seriesStandards'), type: 'scatter', data: preview.points.map(point => [point.concentration, point.response]) },
      ],
    });
  }, [preview, theme.palette.mode, units, t]);

  return <Box ref={element} role="img" aria-label={t('calibration.plotAria', { count: preview.points.length })}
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
  const { t } = useTranslation('methods');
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
    <Typography variant="h2" ref={inputRef('calibration')} tabIndex={-1}>{t('calibration.title')}</Typography>
    {(factor || manual) && <FormSection title={factor ? t('calibration.formulaFactor') : t('calibration.formulaSlopeIntercept')}>
      <FormGrid>{factor ? numeric('factor', t('calibration.factor')) : <>{numeric('slope', t('calibration.slope'))}{numeric('intercept', t('calibration.intercept'))}</>}</FormGrid>
    </FormSection>}
    <FormSection title={t('calibration.standardsSection')}>
      {single && levels.length > 0 && <SearchSelect label={t('calibration.standardLevel', { unit: units })} clearable={false} value={selectedLevel}
        warning={explicitPreparedLevel && !selectedLevel ? t('calibration.explicitPreparedLevelWarning') : undefined}
        options={levels.map(value => ({ value, label: value }))} inputRef={inputRef(calibrationField('standardLevel'))}
        {...feedback(calibrationField('standardLevel'))} onChange={standardLevel => {
          if (standardLevel !== null) onChange({ ...value, standardLevel });
        }} />}
      {shown.length === 0 ? <Typography variant="body2" color="text.secondary">{t('calibration.emptyStandards')}</Typography> :
        <Box sx={{ overflowX: 'auto' }}>
          <Table size="small" aria-label={t('calibration.standardResponsesLabel')}>
            <TableHead><TableRow>
              <TableCell>{t('calibration.colSampleId')}</TableCell><TableCell align="right">{t('calibration.colConcentration', { unit: units })}</TableCell>
              <TableCell>{t('calibration.colResponse')}</TableCell><TableCell align="right">{t('calibration.colResidual')}</TableCell><TableCell align="center">{t('calibration.colExclude')}</TableCell>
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
                  <NumberInput label={t('calibration.responseInputLabel', { sample })} value={response} disabled={excluded} allowScientificNotation
                    inputRef={inputRef(field)} {...feedback(field)}
                    onChange={response => onChange(setStandard(value, row.id, { response }, preserveEmpty))} />
                </TableCell>
                <TableCell align="right" sx={typography.scientificNumber}>{residual == null ? '—' : readable(residual)}</TableCell>
                <TableCell align="center"><Checkbox checked={excluded}
                  slotProps={{ input: { 'aria-label': t('calibration.excludeAria', { sample }) } }}
                  onChange={(_, excluded) => onChange(setStandard(value, row.id, { excluded }, preserveEmpty))} /></TableCell>
              </TableRow>;
            })}</TableBody>
          </Table>
        </Box>}
    </FormSection>
    <FormSection title={t('calibration.previewSection')}>
      {preview?.coefficients ? <Stack direction="row" spacing={2} useFlexGap sx={{ flexWrap: 'wrap' }}>
        {preview.coefficients.map((v, i) => <Typography key={i} variant="body2" sx={typography.scientificNumber}>a{i} = {readable(v)}</Typography>)}
        <Typography variant="body2" color={preview.rSquaredMeetsLimit === false ? 'error' : undefined}>
          R² = {preview.rSquared?.toFixed(6) ?? '—'}
          {preview.rSquaredMeetsLimit === false ? t('calibration.belowLimit') : ''}
        </Typography>
      </Stack> : <Typography variant="body2" color="text.secondary" role="status">
        {preview ? (messageKeys[preview.status] ? t(messageKeys[preview.status]) : t('calibration.noPreview'))
          : previewReady ? t('calibration.checkConfig') : t('calibration.checkingConfig')}
      </Typography>}
      {preview && (preview.curve.length > 0 || preview.points.length > 0) && <CalibrationPlot preview={preview} units={units} />}
    </FormSection>
  </Stack>;
}
