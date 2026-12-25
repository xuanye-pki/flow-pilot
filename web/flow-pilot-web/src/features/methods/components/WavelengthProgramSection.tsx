import { useId, useMemo, useState } from 'react';
import type { EChartsOption } from 'echarts';
import { useTranslation } from 'react-i18next';
import { Plus } from 'lucide-react';
import { Alert, Box, Button, Chip, Paper, Stack, Typography, useTheme } from '@mui/material';
import { SpectrumChart } from '../../../shared/adapters/charts/SpectrumChart';
import { colors, spacing, typography } from '../../../shared/tokens/designTokens';
import { FormCardGrid, FormField, FormInput, FormSectionCard } from '../../../shared/ui/form';
import { compareNumberDrafts } from '../../../shared/ui/inputs/numberDraft';
import type { Lambda35PeakCapabilities, ReferenceScanProfile } from '../api/methodApi';
import type { MethodFormFields } from '../store/methodEditorStore';
import {
  AcquisitionHeaderBar,
  CyclesCard,
  EnergyModeAlert,
  LightSourceCard,
  opticsPaths,
  OrdinateModeField,
  SlitWidthField,
} from './MethodAcquisitionCards';
import { parseCycleDraft } from '../domain/scanCycleDraft';
import {
  readWavelengthBatch,
  readWavelengthDraft,
  wavelengthPath,
  type WavelengthDraftRow,
  type WavelengthRow,
} from '../domain/wavelengthProgram';

export type WavelengthBatchDraft = { input: string; error: string; notice: string };

type OpticsProps = Pick<
  MethodFormFields,
  | 'measurementMode'
  | 'slitBandwidthNm'
  | 'uvLampEnabled'
  | 'visibleLampEnabled'
  | 'lampSwitchWavelengthInput'
  | 'cycleCountInput'
  | 'cycleMode'
  | 'cycleIntervalInput'
  | 'cycleUnit'
>;

interface Props {
  rows: readonly WavelengthDraftRow[];
  referencedIds?: readonly string[];
  onChange: (rows: readonly WavelengthDraftRow[]) => void;
  fieldErrors: Record<string, string>;
  batch: WavelengthBatchDraft;
  onBatchChange: (value: WavelengthBatchDraft) => void;
  batchInputRef: (el: HTMLInputElement | null) => void;
  rowInputRef: (id: string) => (el: HTMLInputElement | null) => void;
  title?: string;
  showCycles?: boolean;
  readOnly?: boolean;
  opticsFields?: OpticsProps;
  capabilities?: Lambda35PeakCapabilities | null;
  referenceProfile?: ReferenceScanProfile | null;
  onFieldChange?: <K extends keyof OpticsProps>(key: K, value: MethodFormFields[K]) => void;
  inputRef?: (field: string) => (el: HTMLElement | null) => void;
}

function ordinateSummaryLabel(mode: string): string {
  switch (mode) {
    case 'PercentTransmittance': return 'Transmittance';
    case 'PercentReflectance': return 'Reflectance';
    default: return mode;
  }
}

function buildDiscreteWavelengthOption(
  rows: readonly WavelengthRow[],
  themeMode: 'light' | 'dark',
): EChartsOption {
  if (!rows.length) return { animation: false, series: [] };
  const palette = colors[themeMode];
  const primaryCurve = themeMode === 'dark' ? colors.series.tealDark : colors.series.teal;
  const axisText = {
    color: palette.textSecondary,
    fontFamily: typography.chartLabel.fontFamily,
    fontSize: typography.chartLabel.fontSize,
  };
  const axisLine = { lineStyle: { color: palette.borderStrong } };
  const splitLine = { lineStyle: { color: palette.border, width: spacing.chart.gridLine } };
  const values = rows.map((row) => row.wavelengthNm);
  const min = Math.min(...values);
  const max = Math.max(...values);
  const padding = Math.max(1, (max - min) * 0.08);
  return {
    animation: false,
    grid: { top: 24, bottom: 54, left: 26, right: 26 },
    tooltip: {
      trigger: 'item',
      confine: true,
      renderMode: 'richText',
      formatter: '{b}',
      backgroundColor: palette.surface,
      borderColor: palette.borderStrong,
      textStyle: { ...axisText, color: palette.onSurface },
    },
    xAxis: {
      type: 'value',
      name: 'Wavelength (nm)',
      nameLocation: 'middle',
      nameGap: 32,
      min: min - padding,
      max: max + padding,
      axisLine,
      splitLine,
      axisLabel: { ...axisText, hideOverlap: true, showMinLabel: false, showMaxLabel: false },
      nameTextStyle: axisText,
    },
    yAxis: { type: 'value', min: 0, max: 1, show: false },
    series: [
      {
        type: 'scatter',
        color: primaryCurve,
        symbolSize: 9,
        label: { ...axisText, show: true, position: 'top', formatter: '{b}' },
        labelLayout: { hideOverlap: true },
        data: rows.map((row, index) => ({
          name: `${row.wavelengthNm} nm`,
          value: [row.wavelengthNm, rows.length === 1 ? 0.5 : 0.8 - (index % 4) * 0.21],
        })),
      },
    ],
  };
}

export function WavelengthProgramPreview({
  rows,
  measurementMode,
  slitBandwidthNm,
  analyte,
  concentrationUnit,
  showChart = true,
}: {
  rows: readonly WavelengthDraftRow[];
  measurementMode?: string;
  slitBandwidthNm?: number;
  cycleCount?: number;
  analyte?: string;
  concentrationUnit?: string;
  showChart?: boolean;
}) {
  const { t } = useTranslation('methods');
  const theme = useTheme();
  const themeMode = theme.palette.mode === 'dark' ? 'dark' : 'light';
  const { values, issues, decimalText } = readWavelengthDraft(rows);
  const exact = new Map(decimalText.map((row) => [row.id, row.text]));
  const chartOption = useMemo(
    () => (showChart && issues.length === 0 && values.length > 0 ? buildDiscreteWavelengthOption(values, themeMode) : null),
    [showChart, issues.length, values, themeMode],
  );

  return (
    <Stack component="section" spacing={1.5}>
      {showChart && (
        chartOption ? (
          <>
            <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
              <Typography variant="h3" sx={{ textWrap: 'balance' }}>
                {t('rightDock.spectrum.selectedWavelengths')}
              </Typography>
            </Stack>
            <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-surface)' }}>
              <SpectrumChart
                option={chartOption}
                height={185}
                ariaLabel={t('wavelengthProgram.previewAria', { count: values.length })}
              />
            </Paper>
          </>
        ) : (
          <Alert severity="warning">{t('rightDock.spectrum.previewPausedAcq')}</Alert>
        )
      )}

      <Box component="dl" className="tabular-nums" sx={{ m: 0, pt: 1.5, borderTop: '1px solid var(--wb-rule)' }}>
        <Stack spacing={0.75}>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.wavelengths')}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600, textAlign: 'right', overflowWrap: 'anywhere' }}>
              {issues.length === 0 && values.length
                ? `${values.map((row) => exact.get(row.id) ?? row.wavelengthNm).join(', ')} nm`
                : '—'}
            </Typography>
          </Stack>
          {measurementMode && (
            <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
              <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.ordinate')}</Typography>
              <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>{ordinateSummaryLabel(measurementMode)}</Typography>
            </Stack>
          )}
          {slitBandwidthNm !== undefined && (
            <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
              <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.slitWidth')}</Typography>
              <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>{slitBandwidthNm} nm</Typography>
            </Stack>
          )}
          {analyte && (
            <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
              <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.analyte')}</Typography>
              <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600, overflowWrap: 'anywhere' }}>
                {analyte}{concentrationUnit ? ` (${concentrationUnit})` : ''}
              </Typography>
            </Stack>
          )}
        </Stack>
      </Box>
    </Stack>
  );
}

export function WavelengthQuantPreview({
  rows,
  analyticalWavelengthId,
  signalEndWavelengthId,
  basePoint1WavelengthId,
  basePoint2WavelengthId,
  ordinateMode,
  baselineMode,
  measurementMode = 'Absorbance',
  slitBandwidthNm = 1,
  analyte,
  concentrationUnit,
}: {
  rows: readonly WavelengthDraftRow[];
  analyticalWavelengthId: string | null;
  signalEndWavelengthId?: string | null;
  basePoint1WavelengthId?: string | null;
  basePoint2WavelengthId?: string | null;
  ordinateMode?: string;
  baselineMode?: string;
  measurementMode?: string;
  slitBandwidthNm?: number;
  analyte?: string;
  concentrationUnit?: string;
}) {
  const { t } = useTranslation('methods');
  const theme = useTheme();
  const themeMode = theme.palette.mode === 'dark' ? 'dark' : 'light';
  const { values, issues, decimalText } = readWavelengthDraft(rows);
  const byId = new Map(values.map((row) => [row.id, row.wavelengthNm]));
  const exact = new Map(decimalText.map((row) => [row.id, row.text]));

  const chartOption = useMemo<EChartsOption | null>(() => {
    if (issues.length > 0 || values.length === 0) return null;
    const base = buildDiscreteWavelengthOption(values, themeMode);
    const palette = colors[themeMode];
    const isDark = themeMode === 'dark';
    const signalColor = isDark ? colors.series.blueDark : colors.series.blue;
    const baselineColor = isDark ? colors.series.amberDark : colors.series.amber;
    const lines: Array<Record<string, unknown>> = [];
    const s1 = analyticalWavelengthId ? byId.get(analyticalWavelengthId) : undefined;
    const s2 = ordinateMode !== 'Wavelength' && signalEndWavelengthId ? byId.get(signalEndWavelengthId) : undefined;
    const b1 = baselineMode !== 'None' && basePoint1WavelengthId ? byId.get(basePoint1WavelengthId) : undefined;
    const b2 = baselineMode === 'TwoPoint' && basePoint2WavelengthId ? byId.get(basePoint2WavelengthId) : undefined;
    if (s1 !== undefined) {
      lines.push({
        xAxis: s1,
        lineStyle: { color: signalColor, type: 'solid', width: spacing.chart.selectedLine },
        label: { position: 'insideEndTop', distance: 4, formatter: `${s1} nm`, color: signalColor, fontSize: 11 },
      });
    }
    if (s2 !== undefined) {
      lines.push({
        xAxis: s2,
        lineStyle: { color: signalColor, type: 'solid', width: spacing.chart.selectedLine },
        label: { position: 'insideEndTop', distance: 4, formatter: `${s2} nm`, color: signalColor, fontSize: 11 },
      });
    }
    if (b1 !== undefined) {
      lines.push({
        xAxis: b1,
        lineStyle: { color: baselineColor, type: 'dashed', width: spacing.chart.line },
        label: { position: 'insideEndTop', distance: 4, formatter: `Base ${b1}`, color: baselineColor, fontSize: 11 },
      });
    }
    if (b2 !== undefined) {
      lines.push({
        xAxis: b2,
        lineStyle: { color: baselineColor, type: 'dashed', width: spacing.chart.line },
        label: { position: 'insideEndTop', distance: 4, formatter: `Base 2 ${b2}`, color: baselineColor, fontSize: 11 },
      });
    }
    const seriesList = Array.isArray(base.series) ? base.series : [];
    return {
      ...base,
      grid: { top: 28, bottom: 54, left: 26, right: 26 },
      series: seriesList.map((entry) => ({
        ...entry,
        itemStyle: { color: palette.accent },
        markLine: lines.length ? { symbol: 'none', silent: true, data: lines as never } : undefined,
      })),
    };
  }, [issues.length, values, themeMode, analyticalWavelengthId, signalEndWavelengthId, basePoint1WavelengthId, basePoint2WavelengthId, ordinateMode, baselineMode]);

  return (
    <Stack component="section" spacing={1.5}>
      {chartOption ? (
        <>
          <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
            <Typography variant="h3">{t('rightDock.spectrum.quantSignalBaseline')}</Typography>
            <Box component="span" className="wb-pill" sx={{ borderColor: 'transparent' }}>
              {t('rightDock.spectrum.syntheticPreview')}
            </Box>
          </Stack>
          <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-surface)' }}>
            <SpectrumChart option={chartOption} height="clamp(220px, 28dvh, 280px)" ariaLabel={t('rightDock.spectrum.quantSignalBaseline')} />
          </Paper>
        </>
      ) : (
        <Alert severity="warning">{t('rightDock.spectrum.previewPausedQuant')}</Alert>
      )}

      <Box component="dl" className="tabular-nums" sx={{ m: 0, pt: 1.5, borderTop: '1px solid var(--wb-rule)' }}>
        <Stack spacing={0.75}>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.wavelengths')}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600, textAlign: 'right', overflowWrap: 'anywhere' }}>
              {issues.length === 0 && values.length
                ? `${values.map((row) => exact.get(row.id) ?? row.wavelengthNm).join(', ')} nm`
                : '—'}
            </Typography>
          </Stack>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.ordinate')}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>{ordinateSummaryLabel(measurementMode)}</Typography>
          </Stack>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.slitWidth')}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>{slitBandwidthNm} nm</Typography>
          </Stack>
          {analyte && (
            <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
              <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.analyte')}</Typography>
              <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
                {analyte}{concentrationUnit ? ` (${concentrationUnit})` : ''}
              </Typography>
            </Stack>
          )}
        </Stack>
      </Box>
    </Stack>
  );
}

export function WavelengthProgramSection({
  rows,
  referencedIds,
  onChange,
  fieldErrors,
  batch,
  onBatchChange,
  batchInputRef,
  title,
  showCycles = false,
  readOnly = false,
  opticsFields,
  capabilities,
  referenceProfile,
  onFieldChange,
  inputRef = () => () => undefined,
}: Props) {
  const { t } = useTranslation('methods');
  const titleId = useId();
  const inputId = useId();
  const [deleteError, setDeleteError] = useState('');
  const { issues, values } = readWavelengthDraft(rows);
  const count = issues.length === 0 ? values.length : null;
  const errors = Object.fromEntries(issues.map(({ field, message }) => [field, message]));
  const heading = title ?? t('dataCollection.title');
  const cycleDraft = opticsFields && showCycles ? parseCycleDraft(opticsFields) : undefined;
  const parsedCycleCount = cycleDraft?.multiple ? Number(opticsFields!.cycleCountInput) : undefined;

  const fieldError = deleteError || batch.error || fieldErrors[wavelengthPath] || errors[wavelengthPath] || '';

  function append() {
    if (readOnly) return;
    setDeleteError('');
    const result = readWavelengthBatch(batch.input, rows);
    if (result.error) {
      onBatchChange({ input: batch.input, error: result.error, notice: '' });
      return;
    }
    if (result.values.length) {
      const merged = [
        ...rows,
        ...result.values.map((input) => ({ id: crypto.randomUUID(), input })),
      ].sort((left, right) =>
        compareNumberDrafts(left.input.trim(), right.input.trim(), { allowScientificNotation: true }) ?? 0);
      onChange(merged);
    }
    onBatchChange({
      input: '',
      error: '',
      notice: result.skipped
        ? t('wavelengthProgram.batchAddedSkipped', { count: result.values.length, added: result.values.length, skipped: result.skipped })
        : t('wavelengthProgram.batchAdded', { count: result.values.length, added: result.values.length }),
    });
  }

  function removeChip(row: WavelengthDraftRow) {
    if (readOnly) return;
    if (referencedIds?.includes(row.id)) {
      setDeleteError(t('wavelengthProgram.boundDeleteBlocked', { wavelength: row.input }));
      return;
    }
    setDeleteError('');
    onChange(rows.filter((candidate) => candidate.id !== row.id));
  }

  const editor = (
    <>
      <FormField
        label={t('dataCollection.discreteWavelengths')}
        htmlFor={inputId}
        disabled={readOnly}
        error={fieldError || false}
        errorId={`${inputId}-error`}
      >
        <Stack spacing={1}>
          {rows.length > 0 && (
            <Stack direction="row" sx={{ flexWrap: 'wrap', gap: 0.75 }}>
              {rows.map((row) => (
                <Chip
                  key={row.id}
                  label={`${row.input} nm`}
                  onDelete={readOnly ? undefined : () => removeChip(row)}
                  className="tabular-nums"
                />
              ))}
            </Stack>
          )}
          <Stack direction="row" spacing={1}>
            <FormInput
              id={inputId}
              ariaLabel={t('dataCollection.addWavelengthsAria')}
              disabled={readOnly}
              placeholder={t('dataCollection.addWavelengthsPlaceholder')}
              value={batch.input}
              inputRef={batchInputRef}
              error={Boolean(fieldError)}
              onChange={(event) => {
                setDeleteError('');
                onBatchChange({ input: event.target.value, error: '', notice: '' });
              }}
              onKeyDown={(event) => {
                if (event.key === 'Enter' && !event.nativeEvent.isComposing) {
                  event.preventDefault();
                  append();
                }
              }}
              htmlInputProps={{
                onPaste: (event) => {
                  const text = event.clipboardData?.getData('text/plain') ?? '';
                  if (!/[\r\n\t]/.test(text)) return;
                  event.preventDefault();
                  const normalized = text.replace(/[\r\n\t]+/g, ', ');
                  const el = event.currentTarget;
                  const start = el.selectionStart ?? batch.input.length;
                  const end = el.selectionEnd ?? batch.input.length;
                  const next = `${batch.input.slice(0, start)}${normalized}${batch.input.slice(end)}`;
                  setDeleteError('');
                  onBatchChange({ input: next, error: '', notice: '' });
                },
              }}
            />
            <Button
              variant="outlined"
              startIcon={<Plus size={14} />}
              disabled={readOnly}
              onClick={append}
              sx={{ flexShrink: 0 }}
            >
              {t('dataCollection.add')}
            </Button>
          </Stack>
        </Stack>
      </FormField>

      {opticsFields && onFieldChange && (
        <OrdinateModeField
          value={opticsFields.measurementMode}
          disabled={readOnly}
          error={fieldErrors[opticsPaths.measurementMode]}
          inputRef={inputRef(opticsPaths.measurementMode)}
          onChange={(val) => onFieldChange('measurementMode', val)}
        />
      )}
    </>
  );

  const estimateItems = [
    {
      label: t('dataCollection.wavelengths'),
      value: count === null ? '—' : count,
    },
    ...(parsedCycleCount !== undefined ? [{
      label: t('dataCollection.cardCycles'),
      value: t('wavelengthProgram.cyclesCount', { count: parsedCycleCount }),
      role: 'status',
    }] : []),
  ];

  if (opticsFields && onFieldChange) {
    return (
      <Stack component="section" aria-labelledby={titleId} spacing={2} sx={{ maxWidth: 1080 }}>
        <AcquisitionHeaderBar
          titleId={titleId}
          title={heading}
          estimateLabel={t('wavelengthProgram.estimateLabel')}
          items={estimateItems}
        />

        <EnergyModeAlert measurementMode={opticsFields.measurementMode} />

        <FormCardGrid>
          <FormSectionCard step={1} title={t('dataCollection.cardMeasurement')} meta="190 – 1100 nm">
            {editor}
          </FormSectionCard>

          <FormSectionCard step={2} title={t('dataCollection.cardAcquisition')}>
            <Box sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(148px, 1fr))', gap: 1.5 }}>
              <SlitWidthField
                value={opticsFields.slitBandwidthNm}
                capabilities={capabilities}
                referenceProfile={referenceProfile}
                disabled={readOnly}
                error={fieldErrors[opticsPaths.slitBandwidthNm]}
                inputRef={inputRef(opticsPaths.slitBandwidthNm)}
                onChange={(val) => onFieldChange('slitBandwidthNm', val)}
              />
            </Box>
          </FormSectionCard>

          <LightSourceCard
            step={3}
            fields={opticsFields}
            capabilities={capabilities}
            referenceProfile={referenceProfile}
            fieldErrors={fieldErrors}
            readOnly={readOnly}
            setField={onFieldChange}
            inputRef={inputRef}
          />

          {showCycles && (
            <CyclesCard
              step={4}
              fields={opticsFields}
              fieldErrors={fieldErrors}
              readOnly={readOnly}
              setField={onFieldChange}
              inputRef={inputRef}
            />
          )}
        </FormCardGrid>
      </Stack>
    );
  }

  return (
    <Stack component="section" aria-labelledby={titleId} spacing={2} sx={{ maxWidth: 1080 }}>
      <AcquisitionHeaderBar
        titleId={titleId}
        title={heading}
        estimateLabel={t('wavelengthProgram.estimateLabel')}
        items={estimateItems}
      />
      <FormSectionCard step={1} title={t('dataCollection.cardMeasurement')} meta="190 – 1100 nm">
        {editor}
      </FormSectionCard>
    </Stack>
  );
}
