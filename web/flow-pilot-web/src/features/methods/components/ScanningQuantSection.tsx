import { useId, useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { getActiveLocale } from '../../../shared/i18n';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { useTheme } from '@mui/material/styles';
import { SpectrumChart } from '../../../shared/adapters/charts/SpectrumChart';
import { colors, spacing } from '../../../shared/tokens/designTokens';
import {
  FormCardGrid,
  FormInput,
  FormNumberInput,
  FormSectionCard,
  FormSelect,
} from '../../../shared/ui/form';
import type { Lambda35PeakCapabilities, MethodScanPreview, ReferenceScanProfile } from '../api/methodApi';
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
import { buildScanChartOption } from './ScanSpectrumPreview';
import {
  activeQuantWavelengths,
  quantPaths,
  quantUnits,
  type estimateScanningQuantAcquisition,
  type ScanningQuantAcquisitionInputs,
  type ScanningQuantFields,
} from '../domain/scanningQuantDraft';

type Feedback = {
  inputRef: (path: string) => (node: HTMLElement | null) => void;
  feedback: (path: string) => { error: boolean; helperText?: string };
};

type QuantAcquisitionPlan = ReturnType<typeof estimateScanningQuantAcquisition>;

const pairGrid = {
  display: 'grid',
  gridTemplateColumns: 'minmax(0, 1fr)',
  gap: 1.25,
  '@container (min-width: 294px)': { gridTemplateColumns: 'repeat(2, minmax(0, 1fr))' },
};

const signalRow = {
  ...pairGrid,
  '& > :first-of-type': { gridColumn: '1 / -1' },
  '@container (min-width: 410px)': {
    gridTemplateColumns: 'minmax(150px, 1.4fr) repeat(2, minmax(0, 1fr))',
    '& > :first-of-type': { gridColumn: 'auto' },
  },
};

function ordinateSummaryLabel(mode: string): string {
  switch (mode) {
    case 'PercentTransmittance': return 'Transmittance';
    case 'PercentReflectance': return 'Reflectance';
    default: return mode;
  }
}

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

export function ScanningQuantAcquisition({
  fields,
  value,
  plan,
  onChange,
  onSpeedChange,
  inputRef,
  feedback,
  readOnly = false,
  opticsFields,
  capabilities,
  referenceProfile,
  preview,
  fieldErrors = {},
  onFieldChange,
}: Feedback & {
  fields: ScanningQuantAcquisitionInputs;
  value: ScanningQuantFields;
  plan: QuantAcquisitionPlan;
  onChange: (key: 'startWavelengthInput' | 'endWavelengthInput' | 'intervalInput', raw: string) => void;
  onSpeedChange: (raw: string) => void;
  readOnly?: boolean;
  opticsFields?: OpticsProps;
  capabilities?: Lambda35PeakCapabilities | null;
  referenceProfile?: ReferenceScanProfile | null;
  preview?: MethodScanPreview | null;
  fieldErrors?: Record<string, string>;
  onFieldChange?: <K extends keyof OpticsProps>(key: K, value: MethodFormFields[K]) => void;
}) {
  const { t } = useTranslation('methods');
  const titleId = useId();
  const idPrefix = useId();
  const seconds = preview?.scanSeconds ?? plan?.seconds;
  const points = preview?.pointsPerScan ?? (plan ? Number(plan.points) : null);
  const cycleDraft = opticsFields ? parseCycleDraft(opticsFields) : undefined;
  const multiple = cycleDraft?.multiple ?? false;
  const parsedCycleCount = multiple ? Number(opticsFields!.cycleCountInput) : undefined;

  const localTotal = (() => {
    if (!multiple || !seconds || !cycleDraft || cycleDraft.issues.length || !parsedCycleCount) return null;
    const period = cycleDraft.timed
      ? Number(opticsFields!.cycleIntervalInput) * (opticsFields!.cycleUnit === 'min' ? 60 : 1)
      : seconds;
    const total = (parsedCycleCount - 1) * Math.max(period, seconds) + seconds;
    if (!Number.isFinite(total)) return null;
    return { totalSeconds: total, totalIsLowerBound: cycleDraft.timed && period <= seconds };
  })();
  const totalSeconds = preview?.totalSeconds ?? localTotal?.totalSeconds ?? null;
  const totalIsLowerBound = preview?.totalIsLowerBound ?? localTotal?.totalIsLowerBound ?? false;

  const fmtSeconds = (val: number) =>
    val < 0.1 || val >= 1e6 ? val.toExponential(2) : val.toFixed(1);

  const speedProfiles = referenceProfile?.speeds ?? [];
  const capSpeeds = capabilities?.speeds ?? [];
  const speedNumbers = speedProfiles.length
    ? speedProfiles.map((s) => s.speedNmPerMin)
    : capSpeeds.map((s) => s.speedNmPerMin);
  const parsedSpeed = Number(value.speedInput);
  const matchedSpeed = speedProfiles.find(
    (s) => String(s.speedNmPerMin) === value.speedInput.trim() || (Number.isFinite(parsedSpeed) && s.speedNmPerMin === parsedSpeed),
  );
  const speedOptions = speedNumbers.map((sp) => ({ value: String(sp), label: `${sp} nm/min` }));
  const currentSpeedValue = matchedSpeed ? String(matchedSpeed.speedNmPerMin) : value.speedInput;
  const hasCustomSpeed = speedOptions.length > 0 && value.speedInput.trim() !== '' && !speedOptions.some((o) => o.value === currentSpeedValue);

  const discreteIntervals = matchedSpeed?.intervalsNm ?? [];
  const parsedInterval = Number(fields.intervalInput);
  const matchedInterval = discreteIntervals.find(
    (iv) => String(iv) === fields.intervalInput.trim() || (Number.isFinite(parsedInterval) && iv === parsedInterval),
  );
  const intervalOptions = discreteIntervals.map((iv) => ({ value: String(iv), label: `${iv.toFixed(2)} nm` }));
  const currentIntervalValue = matchedInterval !== undefined ? String(matchedInterval) : fields.intervalInput;
  const hasCustomInterval = intervalOptions.length > 0 && fields.intervalInput.trim() !== '' && !intervalOptions.some((o) => o.value === currentIntervalValue);

  const startFb = feedback(quantPaths.start);
  const endFb = feedback(quantPaths.end);
  const speedFb = feedback(quantPaths.speed);
  const intervalFb = feedback(quantPaths.interval);

  return (
    <Stack component="section" aria-labelledby={titleId} spacing={2} sx={{ maxWidth: 1080 }}>
      <AcquisitionHeaderBar
        titleId={titleId}
        title={t('dataCollection.title')}
        estimateLabel={t('scanningQuant.estimateLabel')}
        items={[
          {
            label: t('dataCollection.estPoints'),
            value: points !== null && Number.isFinite(points) ? points.toLocaleString(getActiveLocale()) : '—',
          },
          {
            label: multiple ? t('dataCollection.perScan') : t('dataCollection.estScanTime'),
            value: seconds === undefined ? '—' : `${fmtSeconds(seconds)} s`,
          },
          ...(multiple ? [{
            label: t('dataCollection.estTotal').replace(/:$/u, ''),
            value: totalSeconds === null ? '—' : `${totalIsLowerBound ? '≥ ' : ''}${fmtSeconds(totalSeconds)} s`,
            role: 'status',
          }] : []),
        ]}
      />

      {opticsFields && <EnergyModeAlert measurementMode={opticsFields.measurementMode} />}

      <FormCardGrid>
        <FormSectionCard step={1} title={t('dataCollection.cardMeasurement')} meta="190 – 1100 nm">
          <Box sx={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 1.5 }}>
            <FormNumberInput
              id={`${idPrefix}-start`}
              label={t('dataCollection.startWavelength')}
              unit="nm"
              disabled={readOnly}
              value={fields.startWavelengthInput}
              min={190}
              max={1100}
              inputRef={inputRef(quantPaths.start)}
              error={startFb.helperText ?? startFb.error}
              onValueChange={(raw) => onChange('startWavelengthInput', raw)}
            />
            <FormNumberInput
              id={`${idPrefix}-end`}
              label={t('dataCollection.endWavelength')}
              unit="nm"
              disabled={readOnly}
              value={fields.endWavelengthInput}
              min={190}
              max={1100}
              inputRef={inputRef(quantPaths.end)}
              error={endFb.helperText ?? endFb.error}
              onValueChange={(raw) => onChange('endWavelengthInput', raw)}
            />
          </Box>
          {opticsFields && onFieldChange && (
            <OrdinateModeField
              value={opticsFields.measurementMode}
              disabled={readOnly}
              error={fieldErrors[opticsPaths.measurementMode]}
              inputRef={inputRef(opticsPaths.measurementMode)}
              onChange={(val) => onFieldChange('measurementMode', val)}
            />
          )}
        </FormSectionCard>

        <FormSectionCard step={2} title={t('dataCollection.cardAcquisition')}>
          <Box sx={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: 1.5 }}>
            {speedOptions.length > 0 ? (
              <FormSelect<string>
                id={`${idPrefix}-speed`}
                label={t('dataCollection.scanSpeed')}
                numeric
                disabled={readOnly}
                value={currentSpeedValue}
                inputRef={inputRef(quantPaths.speed)}
                error={speedFb.helperText ?? speedFb.error}
                options={[
                  ...speedOptions,
                  ...(hasCustomSpeed ? [{ value: currentSpeedValue, label: `${currentSpeedValue} nm/min` }] : []),
                ]}
                onChange={(nextSpeed) => {
                  onSpeedChange(nextSpeed);
                  const nextProfile = speedProfiles.find((s) => String(s.speedNmPerMin) === nextSpeed);
                  if (nextProfile?.intervalsNm?.length) {
                    const curIv = Number(fields.intervalInput);
                    if (!nextProfile.intervalsNm.some((iv) => iv === curIv)) {
                      onChange('intervalInput', String(nextProfile.intervalsNm[0]));
                    }
                  }
                }}
              />
            ) : (
              <FormNumberInput
                id={`${idPrefix}-speed`}
                label={t('dataCollection.scanSpeed')}
                unit="nm/min"
                disabled={readOnly}
                value={value.speedInput}
                inputRef={inputRef(quantPaths.speed)}
                error={speedFb.helperText ?? speedFb.error}
                onValueChange={onSpeedChange}
              />
            )}

            {intervalOptions.length > 0 ? (
              <FormSelect<string>
                id={`${idPrefix}-interval`}
                label={t('dataCollection.dataInterval')}
                numeric
                disabled={readOnly}
                value={currentIntervalValue}
                inputRef={inputRef(quantPaths.interval)}
                error={intervalFb.helperText ?? intervalFb.error}
                options={[
                  ...intervalOptions,
                  ...(hasCustomInterval ? [{ value: currentIntervalValue, label: `${currentIntervalValue} nm` }] : []),
                ]}
                onChange={(raw) => onChange('intervalInput', raw)}
              />
            ) : (
              <FormNumberInput
                id={`${idPrefix}-interval`}
                label={t('dataCollection.dataInterval')}
                unit="nm"
                disabled={readOnly}
                value={fields.intervalInput}
                inputRef={inputRef(quantPaths.interval)}
                error={intervalFb.helperText ?? intervalFb.error}
                onValueChange={(raw) => onChange('intervalInput', raw)}
              />
            )}

            {opticsFields && onFieldChange && (
              <SlitWidthField
                value={opticsFields.slitBandwidthNm}
                capabilities={capabilities}
                referenceProfile={referenceProfile}
                disabled={readOnly}
                error={fieldErrors[opticsPaths.slitBandwidthNm]}
                inputRef={inputRef(opticsPaths.slitBandwidthNm)}
                onChange={(val) => onFieldChange('slitBandwidthNm', val)}
              />
            )}
          </Box>
        </FormSectionCard>

        {opticsFields && onFieldChange && (
          <>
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
            <CyclesCard
              step={4}
              fields={opticsFields}
              preview={preview ?? (localTotal ? {
                startWavelengthNm: 0,
                endWavelengthNm: 0,
                scanSeconds: seconds ?? 0,
                totalSeconds: localTotal.totalSeconds,
                totalIsLowerBound: localTotal.totalIsLowerBound,
                pointsPerScan: points ?? 0,
                lampSwitchWavelengthNm: null,
              } : null)}
              fieldErrors={fieldErrors}
              readOnly={readOnly}
              setField={onFieldChange}
              inputRef={inputRef}
            />
          </>
        )}
      </FormCardGrid>
    </Stack>
  );
}

export function ScanningQuantAcquisitionPreview({
  plan,
  analyte,
  concentrationUnit,
  measurementMode = 'Absorbance',
  slitBandwidthNm = 1,
  intervalInput = '1',
  uvLampEnabled = false,
  visibleLampEnabled = false,
  lampSwitchWavelengthNm = null,
  showChart = false,
}: {
  plan: QuantAcquisitionPlan;
  analyte: string;
  concentrationUnit?: string;
  measurementMode?: string;
  slitBandwidthNm?: number;
  intervalInput?: string;
  uvLampEnabled?: boolean;
  visibleLampEnabled?: boolean;
  lampSwitchWavelengthNm?: number | null;
  showChart?: boolean;
}) {
  const { t } = useTranslation('methods');
  const theme = useTheme();
  const themeMode = theme.palette.mode === 'dark' ? 'dark' : 'light';
  const chartOption = useMemo(() => {
    if (!showChart || !plan) return null;
    const start = Number(plan.start);
    const end = Number(plan.end);
    if (!Number.isFinite(start) || !Number.isFinite(end) || start === end) return null;
    return buildScanChartOption({
      startWavelengthNm: start,
      endWavelengthNm: end,
      measurementMode,
      uvLampEnabled,
      visibleLampEnabled,
      lampSwitchWavelengthNm,
      themeMode,
    });
  }, [showChart, plan, measurementMode, uvLampEnabled, visibleLampEnabled, lampSwitchWavelengthNm, themeMode]);

  return (
    <Stack component="section" aria-label={t('scanningQuant.previewLabel')} spacing={1.5}>
      {plan ? (
        <>
          {chartOption && (
            <>
              <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
                <Typography variant="h3" sx={{ textWrap: 'balance' }}>
                  {t('rightDock.spectrum.scanRangeLampSwitch')}
                </Typography>
                <Box component="span" className="wb-pill" sx={{ borderColor: 'transparent' }}>
                  {t('rightDock.spectrum.syntheticPreview')}
                </Box>
              </Stack>
              <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-surface)' }}>
                <SpectrumChart
                  option={chartOption}
                  height="clamp(280px, 34dvh, 320px)"
                  ariaLabel={t('scanCycle.svgAria')}
                />
              </Paper>
            </>
          )}
          <Box component="dl" className="tabular-nums" sx={{ m: 0, pt: 1.5, borderTop: '1px solid var(--wb-rule)' }}>
            <Stack spacing={0.75}>
              <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
                <Typography component="dt" variant="body2" color="text.secondary">
                  {t('rightDock.spectrum.wavelengthRange')}
                </Typography>
                <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
                  {plan.start} – {plan.end} nm
                </Typography>
              </Stack>
              <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
                <Typography component="dt" variant="body2" color="text.secondary">
                  {t('rightDock.spectrum.ordinate')}
                </Typography>
                <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
                  {ordinateSummaryLabel(measurementMode)}
                </Typography>
              </Stack>
              <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
                <Typography component="dt" variant="body2" color="text.secondary">
                  {t('rightDock.spectrum.slitInterval')}
                </Typography>
                <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
                  {slitBandwidthNm} nm / {intervalInput} nm
                </Typography>
              </Stack>
              {analyte && (
                <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
                  <Typography component="dt" variant="body2" color="text.secondary">
                    {t('rightDock.spectrum.analyte')}
                  </Typography>
                  <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600, overflowWrap: 'anywhere' }}>
                    {analyte}{concentrationUnit ? ` (${concentrationUnit})` : ''}
                  </Typography>
                </Stack>
              )}
            </Stack>
          </Box>
        </>
      ) : (
        <Alert severity="warning">{t('rightDock.spectrum.previewPausedAcq')}</Alert>
      )}
    </Stack>
  );
}

export function ScanningQuantSignalPreview({
  startWavelengthInput,
  endWavelengthInput,
  value,
  measurementMode = 'Absorbance',
  slitBandwidthNm = 1,
  intervalInput = '1',
  invalidQuant = false,
}: {
  startWavelengthInput: string;
  endWavelengthInput: string;
  value: ScanningQuantFields;
  measurementMode?: string;
  slitBandwidthNm?: number;
  intervalInput?: string;
  invalidQuant?: boolean;
}) {
  const { t } = useTranslation('methods');
  const theme = useTheme();
  const themeMode = theme.palette.mode === 'dark' ? 'dark' : 'light';
  const start = Number(startWavelengthInput);
  const end = Number(endWavelengthInput);
  const validRange = Number.isFinite(start) && Number.isFinite(end) && start !== end;
  const minWl = validRange ? Math.min(start, end) : 0;
  const maxWl = validRange ? Math.max(start, end) : 0;

  const option = useMemo(() => {
    if (!validRange || invalidQuant) return null;
    const base = buildScanChartOption({
      startWavelengthNm: minWl,
      endWavelengthNm: maxWl,
      measurementMode,
      uvLampEnabled: false,
      visibleLampEnabled: false,
      lampSwitchWavelengthNm: null,
      themeMode,
    });
    const isDark = themeMode === 'dark';
    const baselineColor = isDark ? colors.series.amberDark : colors.series.amber;
    const s1 = Number(value.signalStartNm);
    const s2 = value.ordinateMode === 'Wavelength' ? Math.min(maxWl, s1 + 2) : Number(value.signalEndNm);
    const markArea = Number.isFinite(s1) && Number.isFinite(s2) ? {
      silent: true,
      data: [[
        {
          name: value.ordinateMode === 'PeakHeight' ? 'Peak Height' : value.ordinateMode === 'PeakArea' ? 'Peak Area' : value.ordinateMode,
          xAxis: Math.max(minWl, Math.min(maxWl, Math.min(s1, s2))),
          itemStyle: { color: isDark ? 'rgba(107, 160, 232, 0.20)' : 'rgba(57, 113, 193, 0.14)' },
        },
        { xAxis: Math.max(minWl, Math.min(maxWl, Math.max(s1, s2))) },
      ]],
    } : undefined;
    const lines: Array<Record<string, unknown>> = [];
    const b1 = Number(value.basePoint1Nm);
    const b2 = Number(value.basePoint2Nm);
    if (value.baselineMode === 'OnePoint' && Number.isFinite(b1)) {
      lines.push({
        xAxis: b1,
        lineStyle: { color: baselineColor, type: 'dashed', width: spacing.chart.line },
        label: { position: 'insideEndTop', distance: 4, formatter: `B1 ${b1} nm`, color: baselineColor, fontSize: 11 },
      });
    } else if (value.baselineMode === 'TwoPoint') {
      if (Number.isFinite(b1)) {
        lines.push({
          xAxis: b1,
          lineStyle: { color: baselineColor, type: 'dashed', width: spacing.chart.line },
          label: { position: 'insideEndTop', distance: 4, formatter: `B1 ${b1} nm`, color: baselineColor, fontSize: 11 },
        });
      }
      if (Number.isFinite(b2)) {
        lines.push({
          xAxis: b2,
          lineStyle: { color: baselineColor, type: 'dashed', width: spacing.chart.line },
          label: { position: 'insideEndTop', distance: 4, formatter: `B2 ${b2} nm`, color: baselineColor, fontSize: 11 },
        });
      }
    }
    const seriesList = Array.isArray(base.series) ? base.series : [];
    const updatedSeries = seriesList.map((entry, idx) =>
      idx === seriesList.length - 1
        ? {
            ...entry,
            markArea: markArea as never,
            markLine: lines.length ? { symbol: 'none', silent: true, data: lines as never } : undefined,
          }
        : entry,
    );
    return {
      ...base,
      series: updatedSeries,
    };
  }, [validRange, invalidQuant, minWl, maxWl, measurementMode, themeMode, value]);

  return (
    <Stack component="section" spacing={1.5}>
      {option ? (
        <>
          <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
            <Typography variant="h3">{t('rightDock.spectrum.quantSignalBaseline')}</Typography>
            <Box component="span" className="wb-pill" sx={{ borderColor: 'transparent' }}>
              {t('rightDock.spectrum.syntheticPreview')}
            </Box>
          </Stack>
          <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-surface)' }}>
            <SpectrumChart option={option} height="clamp(280px, 34dvh, 320px)" ariaLabel={t('rightDock.spectrum.quantSignalBaseline')} />
          </Paper>
        </>
      ) : (
        <Alert severity="warning">{t('rightDock.spectrum.previewPausedQuant')}</Alert>
      )}
      <Box component="dl" className="tabular-nums" sx={{ m: 0, pt: 1.5, borderTop: '1px solid var(--wb-rule)' }}>
        <Stack spacing={0.75}>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.wavelengthRange')}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
              {validRange ? `${start} – ${end} nm` : '—'}
            </Typography>
          </Stack>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.ordinate')}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>{ordinateSummaryLabel(measurementMode)}</Typography>
          </Stack>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.slitInterval')}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>{slitBandwidthNm} nm / {intervalInput} nm</Typography>
          </Stack>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">{t('rightDock.spectrum.analyte')}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
              {value.componentName || '—'}{value.concentrationUnit ? ` (${value.concentrationUnit})` : ''}
            </Typography>
          </Stack>
        </Stack>
      </Box>
    </Stack>
  );
}

export function ScanningQuantSection({
  value,
  onChange,
  inputRef,
  feedback,
  readOnly = false,
  calibrationCards,
}: Feedback & {
  value: ScanningQuantFields;
  range?: string;
  onChange: (key: keyof ScanningQuantFields, raw: string) => void;
  readOnly?: boolean;
  calibrationCards?: React.ReactNode;
}) {
  const { t } = useTranslation('methods');
  const active = activeQuantWavelengths(value);
  const select = (key: 'concentrationUnit' | 'ordinateMode' | 'baselineMode', label: string, options: { value: string; label: string }[]) => {
    const fb = feedback(quantPaths[key]);
    return (
      <FormSelect<string>
        key={key}
        label={label}
        disabled={readOnly}
        value={value[key]}
        options={options}
        inputRef={inputRef(quantPaths[key])}
        error={fb.helperText ?? fb.error}
        onChange={(item) => onChange(key, item)}
      />
    );
  };
  const wave = (key: keyof typeof active, label: string) => {
    if (!active[key]) return null;
    const fb = feedback(quantPaths[key]);
    return (
      <FormNumberInput
        key={key}
        label={label}
        unit="nm"
        disabled={readOnly}
        value={value[key]}
        min={190}
        max={1100}
        inputRef={inputRef(quantPaths[key])}
        error={fb.helperText ?? fb.error}
        onValueChange={(raw) => onChange(key, raw)}
      />
    );
  };

  const signalFields = [
    select('ordinateMode', t('beerLawQuant.ordinateMode'), [
      { value: 'Wavelength', label: t('beerLawQuant.ordinateWavelength') },
      { value: 'PeakHeight', label: t('beerLawQuant.ordinatePeakHeight') },
      { value: 'PeakArea', label: t('beerLawQuant.ordinatePeakArea') },
    ]),
    wave('signalStartNm', active.signalEndNm ? t('beerLawQuant.signalStart') : t('beerLawQuant.wavelength')),
    wave('signalEndNm', t('beerLawQuant.signalEnd')),
  ].filter(Boolean);

  const baselineFields = [
    select('baselineMode', t('beerLawQuant.baselineMode'), [
      { value: 'None', label: t('beerLawQuant.baselineNone') },
      { value: 'OnePoint', label: t('beerLawQuant.baselineOnePoint') },
      { value: 'TwoPoint', label: t('beerLawQuant.baselineTwoPoint') },
    ]),
    wave('basePoint1Nm', t('beerLawQuant.basePoint1')),
    wave('basePoint2Nm', t('beerLawQuant.basePoint2')),
  ].filter(Boolean);

  const nameFb = feedback(quantPaths.componentName);

  return (
    <Stack spacing={2} sx={{ maxWidth: 1080 }}>
      <Typography variant="h2" ref={inputRef('quant')} tabIndex={-1}>{t('beerLawQuant.title')}</Typography>

      <FormCardGrid sx={{ alignItems: 'start' }}>
        <FormSectionCard title={t('beerLawQuant.cardAnalyte')} contentSx={{ containerType: 'inline-size' }}>
          <Box sx={pairGrid}>
            <FormInput
              id="q-component"
              label={t('beerLawQuant.componentName')}
              required
              disabled={readOnly}
              value={value.componentName}
              inputRef={inputRef(quantPaths.componentName)}
              error={nameFb.helperText ?? nameFb.error}
              maxLength={200}
              onChange={(event) => onChange('componentName', event.target.value)}
            />
            {select('concentrationUnit', t('beerLawQuant.concentrationUnit'), quantUnits.map((unit) => ({ value: unit, label: unit })))}
          </Box>
        </FormSectionCard>

        <FormSectionCard title={t('beerLawQuant.cardSignal')} contentSx={{ containerType: 'inline-size' }}>
          <Box sx={signalFields.length <= 2 ? pairGrid : signalRow}>
            {signalFields}
          </Box>
          <Box sx={baselineFields.length === 1 ? {} : baselineFields.length === 2 ? pairGrid : signalRow}>
            {baselineFields}
          </Box>
        </FormSectionCard>

        {calibrationCards}
      </FormCardGrid>
    </Stack>
  );
}
