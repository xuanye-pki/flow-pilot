import { useMemo, useState } from 'react';
import type { EChartsOption } from 'echarts';
import { useTranslation } from 'react-i18next';
import { useTheme } from '@mui/material/styles';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Divider from '@mui/material/Divider';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import Typography from '@mui/material/Typography';
import { SpectrumChart } from '../../../shared/adapters/charts/SpectrumChart';
import { colors, spacing, typography } from '../../../shared/tokens/designTokens';
import { FormGrid, FormNumberInput, FormSectionCard, FormSelect } from '../../../shared/ui/form';
import {
  calibrationField,
  exactCalibrationNumber,
  responseField,
  setStandard,
  standardLevels,
  standardRows,
  validCalibrationLimit,
  type CalibrationFields,
  type CalibrationLimitInput,
  type CalibrationPreview,
} from '../domain/calibrationDraft';
import { usesPreparedConcentration, type EffectiveSampleConcentrations, type SampleTemplate } from '../domain/methodSampleTemplate';

const pairGrid = {
  display: 'grid',
  gridTemplateColumns: 'minmax(0, 1fr)',
  gap: 1.25,
  '@container (min-width: 294px)': { gridTemplateColumns: 'repeat(2, minmax(0, 1fr))' },
};

type FieldsProps = {
  value: CalibrationFields;
  onChange: (fields: CalibrationFields) => void;
  inputRef: (key: string) => (node: HTMLElement | null) => void;
  feedback: (key: string) => { error: boolean; helperText?: string };
  onOpenCalibration?: () => void;
  readOnly?: boolean;
};

export function CalibrationModel({ value, onChange, inputRef, feedback, onOpenCalibration, readOnly = false }: FieldsProps) {
  const { t } = useTranslation('methods');
  const [focusedLimit, setFocusedLimit] = useState<CalibrationLimitInput>();
  const multi = value.type === 'MultiStandard';
  const choiceOptions = [
    { value: 'MultiStandard', label: t('beerLawQuant.calMultiStandard') },
    { value: 'SingleStandard', label: t('beerLawQuant.calSingleStandard') },
    { value: 'Factor', label: t('beerLawQuant.calFactor') },
    { value: 'SlopeIntercept', label: t('beerLawQuant.calSlopeIntercept') },
  ];
  const fitOptions = [
    { value: 'Linear', label: t('beerLawQuant.curveLinear') },
    { value: 'Quadratic', label: t('beerLawQuant.curveQuadratic') },
    { value: 'Cubic', label: t('beerLawQuant.curveCubic') },
  ];
  const update = <K extends keyof CalibrationFields>(key: K, next: CalibrationFields[K]) => onChange({ ...value, [key]: next });

  const limitRow = (
    key: CalibrationLimitInput,
    checkedKey: 'forceRecalibration' | 'checkR2' | 'checkStandardTolerance' | 'checkControlTolerance',
    label: string,
    inputLabel: string,
    opts?: { prefix?: string; unit?: string; inputWidth?: number },
  ) => {
    const enabled = value[checkedKey];
    const field = calibrationField(key === 'recalDaysInput' ? 'recalDays' : key);
    const valid = validCalibrationLimit(key, value[key]);
    const fb = feedback(field);
    // An inactive invalid field must stay repairable until the user corrects it.
    const keepEditable = enabled || !valid || focusedLimit === key;
    return (
      <Box
        sx={{
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          gap: 1.5,
          minHeight: 'var(--wb-control)',
          py: 0.25,
        }}
      >
        <FormControlLabel
          control={
            <Checkbox
              disabled={readOnly}
              checked={enabled}
              onChange={(_, checked) => update(checkedKey, checked)}
            />
          }
          label={label}
          sx={{ flex: 1, minWidth: 0 }}
        />
        <Box
          onFocus={() => setFocusedLimit(key)}
          onBlur={() => setFocusedLimit((current) => (current === key ? undefined : current))}
          sx={{ width: opts?.inputWidth ?? 118, flexShrink: 0 }}
        >
          <FormNumberInput
            ariaLabel={inputLabel}
            value={value[key]}
            onValueChange={(text) => update(key, text)}
            disabled={readOnly || !keepEditable}
            prefix={opts?.prefix}
            unit={opts?.unit}
            integer={key === 'recalDaysInput'}
            inputRef={inputRef(field)}
            error={fb.helperText ?? fb.error}
            hint={!enabled && !valid ? t('calibration.inactiveInvalidWarning') : undefined}
          />
        </Box>
      </Box>
    );
  };

  return (
    <>
      <FormSectionCard
        title={t('beerLawQuant.cardCalibration')}
        contentSx={{ containerType: 'inline-size' }}
        meta={onOpenCalibration ? (
          <Button size="small" onClick={onOpenCalibration}>{t('beerLawQuant.openCalibration')}</Button>
        ) : undefined}
      >
        <Box sx={multi ? pairGrid : {}}>
          <FormSelect<string>
            label={t('beerLawQuant.calibrationType')}
            disabled={readOnly}
            options={choiceOptions}
            value={value.type}
            inputRef={inputRef(calibrationField('type'))}
            error={feedback(calibrationField('type')).helperText ?? feedback(calibrationField('type')).error}
            onChange={(next) => update('type', next)}
          />
          {multi && (
            <FormSelect<string>
              label={t('beerLawQuant.curveFit')}
              disabled={readOnly}
              options={fitOptions}
              value={value.curveType}
              inputRef={inputRef(calibrationField('curveType'))}
              error={feedback(calibrationField('curveType')).helperText ?? feedback(calibrationField('curveType')).error}
              onChange={(next) => update('curveType', next)}
            />
          )}
        </Box>

        <Divider />

        <Stack spacing={0.75}>
          <FormControlLabel
            label={t('beerLawQuant.forceZero')}
            control={
              <Checkbox
                disabled={readOnly || !multi}
                checked={multi ? value.forceZero : value.type !== 'SlopeIntercept'}
                onChange={(_, checked) => update('forceZero', checked)}
              />
            }
          />
          {limitRow('recalDaysInput', 'forceRecalibration', t('beerLawQuant.forceRecalibration'), t('calibration.recalDays'), {
            unit: t('beerLawQuant.daysUnit'),
            inputWidth: 112,
          })}
        </Stack>
      </FormSectionCard>

      <FormSectionCard title={t('beerLawQuant.cardAcceptance')}>
        <Stack spacing={0.75} divider={<Divider flexItem />}>
          {limitRow('r2Limit', 'checkR2', t('beerLawQuant.r2Label'), t('calibration.r2Limit'), { prefix: '≥' })}
          {limitRow('standardTolerance', 'checkStandardTolerance', t('beerLawQuant.stdTolLabel'), t('calibration.standardTolerance'), { prefix: '±', unit: '%' })}
          {limitRow('controlTolerance', 'checkControlTolerance', t('beerLawQuant.ctlTolLabel'), t('calibration.controlTolerance'), { prefix: '±', unit: '%' })}
          <Box sx={{ pt: 0.25 }}>
            <FormControlLabel
              label={t('beerLawQuant.allowExtrapolation')}
              control={
                <Checkbox
                  disabled={readOnly}
                  checked={value.allowExtrapolation}
                  onChange={(_, checked) => update('allowExtrapolation', checked)}
                />
              }
            />
          </Box>
        </Stack>
      </FormSectionCard>
    </>
  );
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
  const mode = theme.palette.mode === 'dark' ? 'dark' : 'light';
  const option = useMemo<EChartsOption>(() => {
    const palette = colors[mode];
    const primaryCurve = mode === 'dark' ? colors.series.tealDark : colors.series.teal;
    const baselineColor = mode === 'dark' ? colors.series.amberDark : colors.series.amber;
    const axisText = {
      color: palette.textSecondary,
      fontFamily: typography.chartLabel.fontFamily,
      fontSize: typography.chartLabel.fontSize,
    };
    const axis = {
      axisLabel: axisText,
      nameTextStyle: axisText,
      axisLine: { lineStyle: { color: palette.borderStrong } },
      splitLine: { lineStyle: { color: palette.border, width: spacing.chart.gridLine } },
      nameLocation: 'middle' as const,
    };
    return {
      animation: false,
      grid: { top: 16, left: 76, right: 26, bottom: 54 },
      tooltip: { trigger: 'item', renderMode: 'richText', backgroundColor: palette.surface, textStyle: axisText },
      xAxis: { ...axis, type: 'value', name: t('calibration.axisConcentration', { unit: units }), nameGap: 32 },
      yAxis: { ...axis, type: 'value', scale: true, name: t('calibration.axisResponse'), nameGap: 52 },
      series: [
        { name: t('calibration.seriesFit'), type: 'line', data: preview.curve.map((p) => [p.concentration, p.response]), showSymbol: false, color: primaryCurve },
        { name: t('calibration.seriesStandards'), type: 'scatter', data: preview.points.map((p) => [p.concentration, p.response]), color: baselineColor },
      ],
    };
  }, [preview, mode, units, t]);

  return (
    <SpectrumChart
      option={option}
      height={248}
      ariaLabel={t('calibration.plotAria', { count: preview.points.length })}
    />
  );
}

function advanceResponseRow(event: React.KeyboardEvent, nextId: string) {
  if (event.key !== 'Enter' || event.nativeEvent.isComposing) return;
  event.preventDefault();
  const next = document.getElementById(nextId);
  if (next instanceof HTMLInputElement) {
    next.focus();
    next.select();
  }
}

export function MethodCalibrationSection({
  value,
  onChange,
  inputRef,
  feedback,
  template,
  units,
  preview,
  previewReady,
  effective,
  preserveEmptyResponseIds,
  explicitPreparedLevel,
  onOpenSamples,
  readOnly = false,
}: FieldsProps & {
  template: SampleTemplate | null | undefined;
  units: string;
  preview?: CalibrationPreview | null;
  previewReady: boolean;
  effective?: EffectiveSampleConcentrations;
  preserveEmptyResponseIds?: ReadonlySet<string>;
  explicitPreparedLevel?: boolean;
  onOpenSamples?: () => void;
}) {
  const { t } = useTranslation('methods');
  const [pasteFeedback, setPasteFeedback] = useState<{ severity: 'warning' | 'info'; message: string } | null>(null);
  const dissolved = usesPreparedConcentration(template);
  const rows = standardRows(template, value, effective);
  const { levels, selected } = standardLevels(rows, value);
  const single = value.type === 'SingleStandard';
  const authored = exactCalibrationNumber(value.standardLevel);
  const selectedLevel = explicitPreparedLevel && single ? (authored && levels.includes(authored) ? authored : null) : selected || null;
  const shown = single && selectedLevel ? rows.filter((row) => row.excluded || row.concentration === selectedLevel ||
    (dissolved && feedback(responseField(row.row.id)).error)) : rows;
  const factor = value.type === 'Factor';
  const manual = value.type === 'SlopeIntercept';
  const measurementById = new Map(preview?.points.map((point) => [point.rowId, point]) ?? []);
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
  const enteredCount = shown.filter(({ response }) => response.trim() !== '').length;

  function handlePasteResponses(event: React.ClipboardEvent, startIndex: number) {
    if (readOnly) return;
    const text = event.clipboardData.getData('text/plain');
    if (!/[\r\n\t]/.test(text)) return;
    event.preventDefault();
    const cells = text.replace(/\r\n?/g, '\n').replace(/\n$/, '').split('\n');
    if (
      text.includes('\t') ||
      cells.length > shown.length - startIndex ||
      cells.some((cell) => exactCalibrationNumber(cell.trim()) === null)
    ) {
      setPasteFeedback({ severity: 'warning', message: t('calibration.pasteError') });
      return;
    }
    let next = value;
    cells.forEach((raw, offset) => {
      const target = shown[startIndex + offset]!;
      next = setStandard(next, target.row.id, { response: raw.trim() }, preserveEmptyResponseIds?.has(target.row.id));
    });
    onChange(next);
    setPasteFeedback({ severity: 'info', message: t('calibration.pastedCount', { count: cells.length }) });
  }

  const numeric = (key: 'factor' | 'slope' | 'intercept', label: string) => {
    const fb = feedback(calibrationField(key));
    return (
      <FormNumberInput
        id={'cal-' + key}
        label={label}
        disabled={readOnly}
        value={value[key]}
        inputRef={inputRef(calibrationField(key))}
        error={fb.helperText ?? fb.error}
        onValueChange={(text) => onChange({ ...value, [key]: text })}
      />
    );
  };

  return (
    <Stack spacing={2}>
      <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 1.5 }}>
        <Typography variant="h2" ref={inputRef('calibration')} tabIndex={-1}>{t('curves.calibration.title')}</Typography>
        {onOpenSamples && (
          <Button variant="outlined" onClick={onOpenSamples}>{t('curves.calibration.openSampleInfo')}</Button>
        )}
      </Stack>

      {(factor || manual) && (
        <FormSectionCard title={factor ? t('curves.calibration.factorFormula') : t('curves.calibration.slopeFormula')}>
          <FormGrid>
            {factor ? numeric('factor', t('curves.calibration.factor')) : (
              <>
                {numeric('slope', t('curves.calibration.slope'))}
                {numeric('intercept', t('curves.calibration.intercept'))}
              </>
            )}
          </FormGrid>
        </FormSectionCard>
      )}

      <FormSectionCard
        title={t('curves.calibration.standardsTitle')}
        tooltip={t('curves.calibration.standardsTooltip')}
        meta={t('curves.calibration.responsesCount', { entered: enteredCount, total: shown.length })}
        contentSx={{ overflowX: 'auto' }}
      >
        {pasteFeedback && (
          <Alert severity={pasteFeedback.severity} onClose={() => setPasteFeedback(null)}>
            {pasteFeedback.message}
          </Alert>
        )}
        {single && levels.length > 0 && (
          <FormSelect<string>
            label={t('curves.calibration.standardLevel', { unit: units })}
            numeric
            disabled={readOnly}
            value={selectedLevel ?? ''}
            options={levels.map((level) => ({ value: level, label: level }))}
            inputRef={inputRef(calibrationField('standardLevel'))}
            error={feedback(calibrationField('standardLevel')).helperText ?? feedback(calibrationField('standardLevel')).error}
            onChange={(standardLevel) => {
              if (standardLevel) onChange({ ...value, standardLevel });
            }}
          />
        )}
        <Table
          size="small"
          aria-label={t('curves.calibration.standardsTitle')}
          sx={{
            tableLayout: 'fixed',
            minWidth: 315,
            '& td, & th': { px: 0.5 },
            '& td': { overflowWrap: 'anywhere' },
            '& th:nth-of-type(2)': { width: '26%' },
            '& th:nth-of-type(3)': { width: '29%' },
            '& td:not(:first-of-type)': { textAlign: 'right', fontVariantNumeric: 'tabular-nums lining-nums' },
            '& th:not(:first-of-type)': { textAlign: 'right' },
          }}
        >
          <TableHead>
            <TableRow>
              <TableCell>{t('curves.calibration.sampleIdCol')}</TableCell>
              <TableCell aria-label={t('curves.calibration.concColAria', { unit: units })}>{t('curves.calibration.concCol', { unit: units })}</TableCell>
              <TableCell>{t('curves.calibration.responseCol')}</TableCell>
              <TableCell>{t('curves.calibration.residualCol')}</TableCell>
              <TableCell align="center" sx={{ width: 64 }}>{t('calibration.colExclude')}</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {shown.map(({ row, response, excluded, concentration }, index) => {
              const field = responseField(row.id);
              const sample = labels.get(row.id)!;
              const residual = measurementById.get(row.id)?.residual;
              const preserveEmpty = preserveEmptyResponseIds?.has(row.id);
              const fb = feedback(field);
              return (
                <TableRow key={row.id}>
                  <TableCell>{sample}</TableCell>
                  <TableCell>{(dissolved ? concentration : row.concentration) || '—'}</TableCell>
                  <TableCell onPaste={(event) => handlePasteResponses(event, index)}>
                    <FormNumberInput
                      id={`cal-response-input-${index}`}
                      ariaLabel={t('curves.calibration.responseInputAria', { sampleId: sample })}
                      value={response}
                      disabled={readOnly || excluded}
                      inputRef={inputRef(field)}
                      error={fb.helperText ?? fb.error}
                      onKeyDown={(event) => advanceResponseRow(event, `cal-response-input-${index + (event.shiftKey ? -1 : 1)}`)}
                      onValueChange={(nextResponse) => {
                        setPasteFeedback(null);
                        onChange(setStandard(value, row.id, { response: nextResponse }, preserveEmpty));
                      }}
                    />
                  </TableCell>
                  <TableCell>{residual == null ? '—' : readable(residual)}</TableCell>
                  <TableCell align="center">
                    <Checkbox
                      checked={excluded}
                      disabled={readOnly}
                      slotProps={{ input: { 'aria-label': t('calibration.excludeAria', { sample }) } }}
                      onChange={(_, nextExcluded) => onChange(setStandard(value, row.id, { excluded: nextExcluded }, preserveEmpty))}
                    />
                  </TableCell>
                </TableRow>
              );
            })}
          </TableBody>
        </Table>
        {!shown.length && <Typography variant="body2">{t('curves.calibration.emptyStandards')}</Typography>}
      </FormSectionCard>

      <FormSectionCard
        title={t('curves.calibration.curveTitle')}
        meta={single ? t('curves.calibration.singleStandard') : !manual && !factor ? t(`beerLawQuant.curve${value.curveType}` as const, { defaultValue: value.curveType }) : undefined}
      >
        {preview?.coefficients ? (
          <Box className="tabular-nums" sx={{ display: 'flex', flexWrap: 'wrap', gap: 2 }}>
            {preview.coefficients.map((v, i) => <span key={i}>a{i} = {readable(v)}</span>)}
            <Typography color={preview.rSquaredMeetsLimit === false ? 'error' : 'inherit'}>
              R² = {preview.rSquared?.toFixed(6) ?? '—'}
              {preview.rSquaredMeetsLimit === false ? t('calibration.belowLimit') : ''}
            </Typography>
          </Box>
        ) : (
          <Typography color="text.secondary" role="status">
            {preview ? (messageKeys[preview.status] ? t(messageKeys[preview.status]) : t('calibration.noPreview'))
              : previewReady ? t('calibration.checkConfig') : t('calibration.checkingConfig')}
          </Typography>
        )}
        {preview && (preview.curve.length > 0 || preview.points.length > 0) && <CalibrationPlot preview={preview} units={units} />}
      </FormSectionCard>
    </Stack>
  );
}
