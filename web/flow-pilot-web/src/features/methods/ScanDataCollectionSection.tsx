import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import {
  Alert,
  Box,
  Divider,
  FormControlLabel,
  Paper,
  Stack,
  Switch,
  Typography,
} from '@mui/material';
import { AlertTriangle, Clock } from 'lucide-react';
import {
  FormCardGrid,
  FormField,
  FormNumberInput,
  FormSectionCard,
  FormSegmented,
  FormSelect,
  FormUnitInput,
} from '../../shared/ui/form';
import { parseNumberDraft } from '../../shared/ui/inputs/numberDraft';
import type {
  Lambda35PeakCapabilities,
  MethodScanPreview,
  ReferenceScanProfile,
} from './methodApi';
import { isEnergyMode, type MethodEditorController, type MethodFormFields } from './methodEditorStore';
import { cyclePaths, parseCycleDraft } from './scanCycleDraft';

const ORDINATE_SHORT_LABELS: Record<string, string> = {
  Absorbance: 'A',
  PercentTransmittance: '%T',
  PercentReflectance: '%R',
  E1: 'E1',
  E2: 'E2',
};

export interface ScanDataCollectionSectionProps {
  fields: MethodFormFields;
  capabilities: Lambda35PeakCapabilities;
  referenceProfile?: ReferenceScanProfile | null;
  preview: MethodScanPreview | null;
  fieldErrors: Record<string, string>;
  readOnly: boolean;
  setField: MethodEditorController['setField'];
  inputRef: (field: string) => (el: HTMLElement | null) => void;
  adjustedInterval?: { from: string; to: string } | null;
}

export function ScanDataCollectionSection({
  fields,
  capabilities,
  referenceProfile,
  preview,
  fieldErrors,
  readOnly,
  setField,
  inputRef,
  adjustedInterval,
}: ScanDataCollectionSectionProps) {
  const { t } = useTranslation('methods');
  // Unique per-tab prefix prevents duplicate DOM ids while inactive method tabs stay mounted.
  const idPrefix = useId();
  const offline = Boolean(referenceProfile);
  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  const lampIsActive = fields.uvLampEnabled || fields.visibleLampEnabled;
  const useEnergy = isEnergyMode(fields.measurementMode);

  const speedField = offline ? 'speedNmPerMin' : 'scanSpeedCode';
  const speeds = referenceProfile
    ? referenceProfile.speeds.map((speed) => ({
        ...speed,
        code: speed.speedNmPerMin,
        label: `${speed.speedNmPerMin} nm/min`,
      }))
    : capabilities.speeds;
  const selectedSpeed = speeds.find((speed) => speed.code === fields.scanSpeedCode);
  const discreteIntervals = referenceProfile?.speeds.find(
    (speed) => speed.speedNmPerMin === fields.scanSpeedCode,
  )?.intervalsNm;
  const slits = referenceProfile
    ? referenceProfile.slits.map((bandwidthNm) => ({ bandwidthNm, label: `${bandwidthNm.toFixed(1)} nm` }))
    : capabilities.slits;

  const waveRange = `${capabilities.minWavelengthNm} – ${capabilities.maxWavelengthNm} nm`;
  const lampMin = referenceProfile?.minLampSwitchWavelengthNm ?? capabilities.minLampSwitchWavelengthNm;
  const lampMax = referenceProfile?.maxLampSwitchWavelengthNm ?? capabilities.maxLampSwitchWavelengthNm;

  const ordinateOptions = [
    ...capabilities.measurementModes.map(({ value, label, enabled }) => ({
      value,
      label: ORDINATE_SHORT_LABELS[value] ?? label,
      disabled: !enabled,
    })),
    ...(['PercentReflectance', 'E1', 'E2'] as const)
      .filter((value) => !capabilities.measurementModes.some((mode) => mode.value === value))
      .map((value) => ({
        value,
        label: ORDINATE_SHORT_LABELS[value],
        disabled: false,
      })),
  ];

  const { multiple, timed } = parseCycleDraft(fields);
  const parsedCycleCount = Number(fields.cycleCountInput);
  const validCycleCount = Number.isInteger(parsedCycleCount) && parsedCycleCount > 1;
  const lampStatusMeta = dualLamp
    ? t('dataCollection.lampAutoUvVis')
    : fields.uvLampEnabled
      ? t('dataCollection.lampUvOnly')
      : fields.visibleLampEnabled
        ? t('dataCollection.lampVisOnly')
        : t('dataCollection.lampOff');

  const intervalIsPlainDecimal =
    parseNumberDraft(fields.intervalInput, { allowScientificNotation: false }).status === 'valid';
  const selectedIntervalOption = discreteIntervals
    ? discreteIntervals.find(
        (iv) => String(iv) === fields.intervalInput || (intervalIsPlainDecimal && iv === Number(fields.intervalInput)),
      ) ?? ''
    : undefined;

  return (
    <Stack spacing={2} sx={{ maxWidth: 1080 }}>
      <Stack
        direction="row"
        sx={{ flexWrap: 'wrap', justifyContent: 'space-between', alignItems: 'center', gap: 1.5 }}
      >
        <Typography component="h2" variant="h2">
          {t('dataCollection.title')}
        </Typography>
        <Paper
          variant="outlined"
          role="group"
          aria-label={t('scanCycle.estimateLabel')}
          className="tabular-nums"
          sx={{
            px: 1.5,
            py: 0.75,
            display: 'flex',
            flexWrap: 'wrap',
            alignItems: 'center',
            gap: 1.5,
            borderColor: 'var(--wb-rule)',
            bgcolor: 'var(--wb-surface)',
          }}
        >
          <Clock size={14} style={{ color: 'var(--wb-accent)' }} aria-hidden="true" />
          <Typography variant="body2">
            {t('dataCollection.estPoints')}:{' '}
            <strong>{preview && preview.pointsPerScan > 0 ? preview.pointsPerScan : '—'}</strong>
          </Typography>
          <Divider orientation="vertical" flexItem />
          <Typography variant="body2">
            {multiple ? t('dataCollection.perScan') : t('dataCollection.estScanTime')}:{' '}
            <strong>{preview ? `${preview.scanSeconds.toFixed(1)} s` : '—'}</strong>
          </Typography>
          {multiple && (
            <Typography variant="body2" role="status">
              {!fieldErrors[cyclePaths.count] && validCycleCount
                ? t('dataCollection.cyclesCount', { count: parsedCycleCount })
                : null}
              {t('dataCollection.estTotal')}{' '}
              <strong>
                {preview?.totalSeconds == null
                  ? '—'
                  : `${preview.totalIsLowerBound ? '≥ ' : ''}${preview.totalSeconds.toFixed(1)} s`}
              </strong>
            </Typography>
          )}
        </Paper>
      </Stack>

      {useEnergy && (
        <Alert severity="warning" icon={<AlertTriangle size={16} />} sx={{ py: 0.5 }}>
          {t('dataCollection.energyWarning', { ordinate: fields.measurementMode })}
        </Alert>
      )}

      <FormCardGrid>
        {/* 01 Measurement */}
        <FormSectionCard step={1} title={t('dataCollection.cardMeasurement')} meta={waveRange}>
          <Box sx={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 1.5 }}>
            <FormNumberInput
              id={`${idPrefix}-start`}
              label={t('dataCollection.startWavelength')}
              inputRef={inputRef('startWavelengthNm')}
              required
              unit="nm"
              min={capabilities.minWavelengthNm}
              max={capabilities.maxWavelengthNm}
              disabled={readOnly}
              value={fields.startWavelengthInput}
              error={fieldErrors.startWavelengthNm}
              onValueChange={(raw) => setField('startWavelengthInput', raw)}
            />
            <FormNumberInput
              id={`${idPrefix}-end`}
              label={t('dataCollection.endWavelength')}
              inputRef={inputRef('endWavelengthNm')}
              required
              unit="nm"
              min={capabilities.minWavelengthNm}
              max={capabilities.maxWavelengthNm}
              disabled={readOnly}
              value={fields.endWavelengthInput}
              error={fieldErrors.endWavelengthNm}
              onValueChange={(raw) => setField('endWavelengthInput', raw)}
            />
          </Box>

          <FormSegmented
            compactSymbols
            label={t('dataCollection.ordinateMode')}
            inputRef={inputRef('measurementMode')}
            disabled={readOnly}
            value={fields.measurementMode}
            options={ordinateOptions}
            onChange={(val) => setField('measurementMode', val)}
          />
          {!offline && (fields.use100Baseline || fields.use0Baseline
            || !capabilities.measurementModes.some(({ value }) => value === fields.measurementMode)) && (
            <Typography variant="caption" color="text.secondary">
              {t('editor.draftOnlyOpticsNote')}
            </Typography>
          )}
        </FormSectionCard>

        {/* 02 Acquisition */}
        <FormSectionCard step={2} title={t('dataCollection.cardAcquisition')}>
          <Box sx={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: 1.5 }}>
            <FormSelect<number>
              id={`${idPrefix}-speed`}
              label={t('dataCollection.scanSpeed')}
              inputRef={inputRef(speedField)}
              numeric
              required
              disabled={readOnly}
              value={fields.scanSpeedCode}
              error={fieldErrors[speedField]}
              options={speeds.map(({ code, label }) => ({ value: code, label }))}
              onChange={(speed) => setField('scanSpeedCode', speed)}
            />

            {discreteIntervals ? (
              <FormSelect<number | ''>
                id={`${idPrefix}-interval`}
                label={t('dataCollection.dataInterval')}
                inputRef={inputRef('intervalNm')}
                numeric
                required
                disabled={readOnly}
                value={selectedIntervalOption ?? ''}
                error={fieldErrors.intervalNm}
                options={discreteIntervals.map((iv) => ({
                  value: iv,
                  label: `${iv.toFixed(2)} nm`,
                }))}
                onChange={(iv) => {
                  if (iv !== '') setField('intervalInput', String(iv));
                }}
              />
            ) : (
              <FormNumberInput
                id={`${idPrefix}-interval`}
                label={t('dataCollection.dataInterval')}
                inputRef={inputRef('intervalNm')}
                required
                unit="nm"
                meta={selectedSpeed ? `${selectedSpeed.minIntervalNm} – ${selectedSpeed.maxIntervalNm} nm` : undefined}
                min={selectedSpeed?.minIntervalNm}
                max={selectedSpeed?.maxIntervalNm}
                disabled={readOnly}
                value={fields.intervalInput}
                error={fieldErrors.intervalNm}
                onValueChange={(raw) => setField('intervalInput', raw)}
              />
            )}

            {slits.length <= 1 ? (
              <FormField label={t('dataCollection.slitWidth')} meta={t('dataCollection.fixed')}>
                <Typography className="tabular-nums" sx={{ textAlign: 'right', py: 0.5 }}>
                  {slits[0]?.label ?? `${fields.slitBandwidthNm.toFixed(1)} nm`}
                </Typography>
              </FormField>
            ) : (
              <FormSelect<number>
                id={`${idPrefix}-slit`}
                label={t('dataCollection.slitWidth')}
                inputRef={inputRef('slitBandwidthNm')}
                numeric
                required
                disabled={readOnly}
                value={fields.slitBandwidthNm}
                error={fieldErrors.slitBandwidthNm}
                options={slits.map(({ bandwidthNm, label }) => ({
                  value: bandwidthNm,
                  label,
                }))}
                onChange={(val) => setField('slitBandwidthNm', val)}
              />
            )}
          </Box>
          {adjustedInterval && (
            <Typography role="status" variant="body2" color="text.secondary">
              {t('dataCollection.intervalAdjusted', {
                from: adjustedInterval.from,
                to: adjustedInterval.to,
              })}
            </Typography>
          )}
        </FormSectionCard>

        {/* 03 Light Source */}
        <FormSectionCard step={3} title={t('dataCollection.cardLightSource')} meta={lampStatusMeta}>
          <Box
            sx={{
              display: 'grid',
              gridTemplateColumns: 'repeat(auto-fit, minmax(170px, 1fr))',
              gap: 1,
              p: 1,
              borderRadius: 'var(--wb-radius)',
              bgcolor: 'var(--wb-subtle)',
              border: '1px solid var(--wb-rule)',
            }}
          >
            <FormControlLabel
              control={
                <Switch
                  disabled={readOnly}
                  checked={fields.uvLampEnabled}
                  slotProps={{ input: { ref: inputRef('uvLampEnabled') } }}
                  onChange={(e) => setField('uvLampEnabled', e.target.checked)}
                />
              }
              label={t('dataCollection.uvLampLabel')}
            />
            <FormControlLabel
              control={
                <Switch
                  disabled={readOnly}
                  checked={fields.visibleLampEnabled}
                  slotProps={{ input: { ref: inputRef('visibleLampEnabled') } }}
                  onChange={(e) => setField('visibleLampEnabled', e.target.checked)}
                />
              }
              label={t('dataCollection.visLampLabel')}
            />
          </Box>

          <FormNumberInput
            id={`${idPrefix}-switch-wl`}
            label={t('dataCollection.lampChangeover')}
            inputRef={inputRef('lampSwitchWavelengthNm')}
            meta={`${lampMin} – ${lampMax} nm`}
            unit="nm"
            integer={!offline}
            min={dualLamp ? lampMin : undefined}
            max={dualLamp ? lampMax : undefined}
            disabled={readOnly || !dualLamp}
            value={fields.lampSwitchWavelengthInput}
            error={dualLamp ? fieldErrors.lampSwitchWavelengthNm : false}
            hint={dualLamp ? undefined : t(lampIsActive ? 'editor.lampSwitchSingle' : 'editor.lampSwitchOff')}
            onValueChange={(raw) => setField('lampSwitchWavelengthInput', raw)}
            sx={{ maxWidth: 260 }}
          />
        </FormSectionCard>

        {/* 04 Cycles */}
        <FormSectionCard
          step={4}
          title={t('dataCollection.cardCycles')}
          sx={{ alignSelf: 'start' }}
          contentSx={{ containerType: 'inline-size' }}
        >
          <Box
            sx={{
              display: 'grid',
              gridTemplateColumns: '132px minmax(0, 1fr)',
              gap: 1.5,
              alignItems: 'start',
              '@container (max-width: 440px)': { gridTemplateColumns: '1fr' },
            }}
          >
            <FormNumberInput
              id={`${idPrefix}-cycle-count`}
              inputRef={inputRef(cyclePaths.count)}
              sx={{ maxWidth: 144 }}
              error={fieldErrors[cyclePaths.count]}
              label={t('dataCollection.cycleCount')}
              meta="1–999"
              integer
              min={1}
              max={999}
              required
              disabled={readOnly}
              value={fields.cycleCountInput}
              onValueChange={(raw) => setField('cycleCountInput', raw)}
            />
            {multiple && (
              <FormSegmented<'Immediate' | 'Timed'>
                label={t('dataCollection.cycleMode')}
                inputRef={inputRef(cyclePaths.mode)}
                disabled={readOnly}
                value={fields.cycleMode}
                options={[
                  { value: 'Immediate', label: t('dataCollection.cycleAsap') },
                  { value: 'Timed', label: t('dataCollection.cycleTimed') },
                ]}
                onChange={(val) => setField('cycleMode', val)}
              />
            )}
          </Box>

          {timed && (
            <FormUnitInput<'s' | 'min'>
              id={`${idPrefix}-cycle-interval`}
              inputRef={inputRef(cyclePaths.interval)}
              unitInputRef={inputRef(cyclePaths.unit)}
              label={t('dataCollection.cycleInterval')}
              tooltip={t('dataCollection.cycleIntervalTooltip')}
              error={fieldErrors[cyclePaths.interval]}
              required
              disabled={readOnly}
              min={1}
              value={fields.cycleIntervalInput}
              onValueChange={(raw) => setField('cycleIntervalInput', raw)}
              unitValue={fields.cycleUnit}
              onUnitChange={(unit) => setField('cycleUnit', unit)}
              unitOptions={[
                { value: 's', label: t('dataCollection.unitSec') },
                { value: 'min', label: t('dataCollection.unitMin') },
              ]}
              unitWidth={96}
              sx={{ maxWidth: 240 }}
            />
          )}
          {preview?.totalIsLowerBound && (
            <Alert severity="warning" icon={<AlertTriangle size={16} />}>
              {t('dataCollection.cycleIntervalWarning')}
            </Alert>
          )}
        </FormSectionCard>
      </FormCardGrid>
    </Stack>
  );
}
