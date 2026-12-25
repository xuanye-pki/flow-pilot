import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Divider from '@mui/material/Divider';
import FormControlLabel from '@mui/material/FormControlLabel';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import Typography from '@mui/material/Typography';
import { AlertTriangle, Clock } from 'lucide-react';
import {
  FormField,
  FormNumberInput,
  FormSectionCard,
  FormSegmented,
  FormSelect,
  FormUnitInput,
} from '../../../shared/ui/form';
import type {
  Lambda35PeakCapabilities,
  MethodScanPreview,
  ReferenceScanProfile,
} from '../api/methodApi';
import { isEnergyMode, type MethodFormFields } from '../store/methodEditorStore';
import { cyclePaths, parseCycleDraft } from '../domain/scanCycleDraft';

export const ORDINATE_OPTIONS = [
  { value: 'Absorbance', label: 'A' },
  { value: 'PercentTransmittance', label: '%T' },
  { value: 'PercentReflectance', label: '%R' },
  { value: 'E1', label: 'E1' },
  { value: 'E2', label: 'E2' },
] as const;

export const opticsPaths = {
  measurementMode: 'configuration.optics.measurementMode',
  slitBandwidthNm: 'configuration.optics.slitBandwidthNm',
  uvLampEnabled: 'configuration.optics.uvLampEnabled',
  visibleLampEnabled: 'configuration.optics.visibleLampEnabled',
  lampSwitchWavelengthNm: 'configuration.optics.lampSwitchWavelengthNm',
} as const;

export interface AcquisitionEstimateItem {
  label: string;
  value: ReactNode;
  role?: string;
}

export function AcquisitionHeaderBar({
  title,
  titleId,
  estimateLabel,
  items,
}: {
  title: ReactNode;
  titleId?: string;
  estimateLabel: string;
  items: AcquisitionEstimateItem[];
}) {
  return (
    <Stack
      direction="row"
      sx={{ flexWrap: 'wrap', justifyContent: 'space-between', alignItems: 'center', gap: 1.5 }}
    >
      <Typography id={titleId} component="h2" variant="h2">
        {title}
      </Typography>
      <Paper
        variant="outlined"
        role="group"
        aria-label={estimateLabel}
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
        {items.map((item, index) => (
          <Box key={`${item.label}-${index}`} sx={{ display: 'inline-flex', alignItems: 'center', gap: 1.5 }}>
            {index > 0 && <Divider orientation="vertical" flexItem />}
            <Typography variant="body2" role={item.role}>
              {item.label}: <strong>{item.value}</strong>
            </Typography>
          </Box>
        ))}
      </Paper>
    </Stack>
  );
}

export function EnergyModeAlert({ measurementMode }: { measurementMode: string }) {
  const { t } = useTranslation('methods');
  if (!isEnergyMode(measurementMode)) return null;
  return (
    <Alert severity="warning" icon={<AlertTriangle size={16} />} sx={{ py: 0.5 }}>
      {t('dataCollection.energyWarning', { ordinate: measurementMode })}
    </Alert>
  );
}

export function OrdinateModeField({
  value,
  disabled,
  error,
  inputRef,
  onChange,
}: {
  value: string;
  disabled?: boolean;
  error?: string;
  inputRef?: (el: HTMLElement | null) => void;
  onChange: (value: string) => void;
}) {
  const { t } = useTranslation('methods');
  return (
    <FormSegmented
      compactSymbols
      label={t('dataCollection.ordinateMode')}
      inputRef={inputRef}
      disabled={disabled}
      value={value}
      error={error}
      options={ORDINATE_OPTIONS.map((option) => ({ ...option }))}
      onChange={onChange}
    />
  );
}

export function getSlitOptions(
  capabilities?: Lambda35PeakCapabilities | null,
  referenceProfile?: ReferenceScanProfile | null,
) {
  if (referenceProfile) {
    return referenceProfile.slits.map((bandwidthNm) => ({
      bandwidthNm,
      label: `${bandwidthNm.toFixed(1)} nm`,
    }));
  }
  return capabilities?.slits ?? [
    { bandwidthNm: 0.5, label: '0.5 nm' },
    { bandwidthNm: 1, label: '1.0 nm' },
    { bandwidthNm: 2, label: '2.0 nm' },
    { bandwidthNm: 4, label: '4.0 nm' },
  ];
}

export function SlitWidthField({
  value,
  capabilities,
  referenceProfile,
  disabled,
  error,
  inputRef,
  onChange,
}: {
  value: number;
  capabilities?: Lambda35PeakCapabilities | null;
  referenceProfile?: ReferenceScanProfile | null;
  disabled?: boolean;
  error?: string;
  inputRef?: (el: HTMLElement | null) => void;
  onChange: (value: number) => void;
}) {
  const { t } = useTranslation('methods');
  const id = useId();
  const slits = getSlitOptions(capabilities, referenceProfile);
  if (slits.length <= 1) {
    return (
      <FormField label={t('dataCollection.slitWidth')} meta={t('dataCollection.fixed')}>
        <Typography className="tabular-nums" sx={{ textAlign: 'right', py: 0.5 }}>
          {slits[0]?.label ?? `${value.toFixed(1)} nm`}
        </Typography>
      </FormField>
    );
  }
  return (
    <FormSelect<number>
      id={id}
      label={t('dataCollection.slitWidth')}
      inputRef={inputRef}
      numeric
      disabled={disabled}
      value={value}
      error={error}
      options={slits.map(({ bandwidthNm, label }) => ({ value: bandwidthNm, label }))}
      onChange={onChange}
    />
  );
}

export function LightSourceCard({
  fields,
  capabilities,
  referenceProfile,
  fieldErrors,
  readOnly,
  setField,
  inputRef,
  step = 3,
  pathPrefix = opticsPaths,
}: {
  fields: Pick<
    MethodFormFields,
    'uvLampEnabled' | 'visibleLampEnabled' | 'lampSwitchWavelengthInput'
  >;
  capabilities?: Lambda35PeakCapabilities | null;
  referenceProfile?: ReferenceScanProfile | null;
  fieldErrors: Readonly<Record<string, string>>;
  readOnly?: boolean;
  setField: <K extends 'uvLampEnabled' | 'visibleLampEnabled' | 'lampSwitchWavelengthInput'>(
    key: K,
    value: MethodFormFields[K],
  ) => void;
  inputRef: (field: string) => (el: HTMLElement | null) => void;
  step?: number;
  pathPrefix?: {
    uvLampEnabled: string;
    visibleLampEnabled: string;
    lampSwitchWavelengthNm: string;
  };
}) {
  const { t } = useTranslation('methods');
  const idPrefix = useId();
  const offline = Boolean(referenceProfile);
  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  const lampMin = referenceProfile?.minLampSwitchWavelengthNm ?? capabilities?.minLampSwitchWavelengthNm ?? 280;
  const lampMax = referenceProfile?.maxLampSwitchWavelengthNm ?? capabilities?.maxLampSwitchWavelengthNm ?? 450;
  const lampStatusMeta = dualLamp
    ? t('dataCollection.lampAutoUvVis')
    : fields.uvLampEnabled
      ? t('dataCollection.lampUvOnly')
      : fields.visibleLampEnabled
        ? t('dataCollection.lampVisOnly')
        : t('dataCollection.lampOff');

  return (
    <FormSectionCard step={step} title={t('dataCollection.cardLightSource')} meta={lampStatusMeta}>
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
          sx={{ m: 0 }}
          control={
            <Switch
              disabled={readOnly}
              checked={fields.uvLampEnabled}
              slotProps={{ input: { ref: inputRef(pathPrefix.uvLampEnabled) } }}
              onChange={(e) => setField('uvLampEnabled', e.target.checked)}
            />
          }
          label={t('dataCollection.uvLampLabel')}
        />
        <FormControlLabel
          sx={{ m: 0 }}
          control={
            <Switch
              disabled={readOnly}
              checked={fields.visibleLampEnabled}
              slotProps={{ input: { ref: inputRef(pathPrefix.visibleLampEnabled) } }}
              onChange={(e) => setField('visibleLampEnabled', e.target.checked)}
            />
          }
          label={t('dataCollection.visLampLabel')}
        />
      </Box>

      <FormNumberInput
        id={`${idPrefix}-switch-wl`}
        label={t('dataCollection.lampChangeover')}
        inputRef={inputRef(pathPrefix.lampSwitchWavelengthNm)}
        meta={`${lampMin} – ${lampMax} nm`}
        unit="nm"
        integer={!offline}
        min={dualLamp ? lampMin : undefined}
        max={dualLamp ? lampMax : undefined}
        disabled={readOnly || !dualLamp}
        value={fields.lampSwitchWavelengthInput}
        error={dualLamp ? fieldErrors[pathPrefix.lampSwitchWavelengthNm] : false}
        onValueChange={(raw) => setField('lampSwitchWavelengthInput', raw)}
        sx={{ maxWidth: 260 }}
      />
    </FormSectionCard>
  );
}

export function CyclesCard({
  fields,
  preview,
  fieldErrors,
  readOnly,
  setField,
  inputRef,
  step = 4,
}: {
  fields: Pick<MethodFormFields, 'cycleCountInput' | 'cycleMode' | 'cycleIntervalInput' | 'cycleUnit'>;
  preview?: MethodScanPreview | null;
  fieldErrors: Readonly<Record<string, string>>;
  readOnly?: boolean;
  setField: <K extends 'cycleCountInput' | 'cycleMode' | 'cycleIntervalInput' | 'cycleUnit'>(
    key: K,
    value: MethodFormFields[K],
  ) => void;
  inputRef: (field: string) => (el: HTMLElement | null) => void;
  step?: number;
}) {
  const { t } = useTranslation('methods');
  const idPrefix = useId();
  const { multiple, timed } = parseCycleDraft(fields);

  return (
    <FormSectionCard
      step={step}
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
  );
}
