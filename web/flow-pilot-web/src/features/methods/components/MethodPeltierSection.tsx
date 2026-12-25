import type { ReactNode } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import { useTranslation } from 'react-i18next';
import {
  FormCardGrid,
  FormInput,
  FormNumberInput,
  FormSectionCard,
  FormSelect,
} from '../../../shared/ui/form';
import { accessoryDefaultText } from '../domain/methodAccessoryDecimals';
import {
  defaultPeltier,
  defaultTemperatureCorrection,
  TEMPERATURE_PATH,
  withTemperatureNumber,
  type Peltier,
  type TemperatureCapability,
  type TemperatureDraftInputs,
  type TemperatureField,
} from '../domain/methodTemperature';

interface Props {
  capability: TemperatureCapability;
  value?: Peltier | null;
  raw?: TemperatureDraftInputs;
  exact?: TemperatureDraftInputs;
  readOnly?: boolean;
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onChange: (next: Peltier, raw?: TemperatureDraftInputs, accepted?: TemperatureDraftInputs) => void;
  conflictsWithHolder: boolean;
}

const probeOptions = ['Probe 1', 'Probe 2'].map((value) => ({ label: value, value }));
const monitorOptions = [{ value: 'Block', label: 'Block' }, ...probeOptions];

function Fields({ children, count = 2 }: { children: ReactNode; count?: number }) {
  return (
    <Box sx={{ containerType: 'inline-size' }}>
      <Box
        sx={{
          display: 'grid',
          gap: 'var(--wb-field-gap)',
          gridTemplateColumns: 'minmax(0, 1fr)',
          [`@container (min-width: ${count * 127}px)`]: {
            gridTemplateColumns: `repeat(${count}, minmax(0, 1fr))`,
          },
        }}
      >
        {children}
      </Box>
    </Box>
  );
}

export function MethodPeltierSection({
  capability,
  value,
  raw,
  exact,
  readOnly = false,
  fieldErrors,
  focusRef,
  onChange,
  conflictsWithHolder,
}: Props) {
  const { t } = useTranslation('methods');
  const settings = value ?? defaultPeltier(capability.controllerKind);
  const defaults = defaultPeltier(capability.controllerKind);
  const routine = settings.routine ?? defaults.routine;
  const ptck = settings.ptck ?? defaults.ptck;
  const correction = ptck?.correction ?? defaultTemperatureCorrection;
  const ptckMode = capability.controllerKind === 'PTCK';
  const disabled = readOnly || !settings.enabled;
  const err = (field: string) => fieldErrors[`${TEMPERATURE_PATH}.${field}`];
  const ref = (field: string) => focusRef(`${TEMPERATURE_PATH}.${field}`);
  const patch = (update: Partial<Peltier>) => onChange({ ...settings, ...update });
  const patchPtck = (update: Partial<NonNullable<Peltier['ptck']>>) => patch({ ptck: { ...ptck, ...update } });
  const patchCorrection = (update: Partial<NonNullable<NonNullable<Peltier['ptck']>['correction']>>) =>
    patchPtck({ correction: { ...correction, ...update } });

  const number = (
    field: TemperatureField,
    label: string,
    saved: number | null | undefined,
    unit = '°C',
    limits: { min?: number; max?: number; positive?: boolean; disabled?: boolean } = {},
  ) => (
    <FormNumberInput
      id={`acc-peltier-${field}`}
      label={label}
      value={raw?.[field] ?? exact?.[field] ?? (saved == null ? '' : String(saved))}
      required
      unit={unit}
      min={limits.min}
      max={limits.max}
      positive={limits.positive}
      allowNegative={limits.min !== undefined ? limits.min < 0 : undefined}
      disabled={disabled || limits.disabled}
      error={err(field)}
      inputRef={ref(field)}
      onValueChange={(text) => {
        const draft = { ...raw, [field]: text };
        const next = ptckMode ? { ...settings, ptck } : settings;
        const accepted = /[eE]/.test(text) ? undefined : accessoryDefaultText(text);
        onChange(
          withTemperatureNumber(next, field, accepted === undefined ? undefined : Number(accepted)),
          draft,
          accepted === undefined ? undefined : { [field]: accepted },
        );
      }}
    />
  );

  const check = (name: string, checked: boolean, handleChange: (checked: boolean) => void, field?: string) => (
    <FormControlLabel
      sx={{ mr: 0 }}
      label={name}
      control={
        <Checkbox
          disabled={disabled}
          checked={checked}
          slotProps={{ input: field ? { ref: ref(field) } : undefined }}
          onChange={(_, enabled) => handleChange(enabled)}
        />
      }
    />
  );

  return (
    <Stack spacing={1.5}>
      {err('enabled') && <Alert severity="error">{err('enabled')}</Alert>}
      {!settings.enabled && ptckMode && conflictsWithHolder && (
        <Alert severity="info">{t('peltier.conflictWithSampler')}</Alert>
      )}
      {settings.enabled && <Alert severity="info">{t('peltier.offlineNotice')}</Alert>}

      <FormInput
        label={t('accessories.description')}
        value={settings.description ?? ''}
        disabled={readOnly || (!settings.enabled && !err('description'))}
        error={err('description')}
        inputRef={ref('description')}
        maxLength={1000}
        onChange={(event) => patch({ description: event.target.value || null })}
      />

      <FormCardGrid minTwoColWidth={700} sx={{ alignItems: 'start' }}>
        <FormSectionCard title={t('accessories.peltier.cardTempControl')}>
          {!ptckMode && routine && (
            <>
              {check(
                t('accessories.peltier.tempControl'),
                routine.temperatureControl,
                (temperatureControl) => patch({ routine: { ...routine, temperatureControl } }),
                'routine',
              )}
              {check(
                t('accessories.peltier.externalProbe'),
                routine.externalProbe,
                (externalProbe) => patch({ routine: { ...routine, externalProbe } }),
              )}
            </>
          )}
          <Fields>
            {number('targetTemperatureC', t('accessories.peltier.targetTemp'), settings.targetTemperatureC, '°C', {
              min: -5,
              max: 100,
              disabled: !ptckMode && routine ? !routine.temperatureControl : false,
            })}
            {ptckMode && ptck && number('ptck.errorRangeC', t('accessories.peltier.errorRange'), ptck.errorRangeC, '°C', {
              min: 0,
              max: 2,
              positive: true,
            })}
          </Fields>
          {ptckMode && ptck && (
            <FormSelect<string>
              label={t('accessories.peltier.monitor')}
              value={ptck.monitor ?? ''}
              options={monitorOptions}
              disabled={disabled || (ptck.predicted ?? false)}
              inputRef={ref('ptck.monitor')}
              error={err('ptck.monitor')}
              onChange={(monitor) => patchPtck({ monitor })}
            />
          )}
        </FormSectionCard>

        {ptckMode && ptck && (
          <FormSectionCard title={t('accessories.peltier.cardChannels')}>
            <Fields>
              {check(t('accessories.peltier.block'), ptck.displayBlock === true, (displayBlock) => patchPtck({ displayBlock }))}
              {check(t('accessories.peltier.probe1'), ptck.displayProbe1 === true, (displayProbe1) => patchPtck({ displayProbe1 }))}
              {check(t('accessories.peltier.probe2'), ptck.displayProbe2 === true, (displayProbe2) => patchPtck({ displayProbe2 }))}
              {check(
                t('accessories.peltier.predicted'),
                ptck.predicted === true,
                (predicted) => patchPtck({ predicted, correction }),
                'ptck',
              )}
            </Fields>
          </FormSectionCard>
        )}

        {ptckMode && ptck && ptck.predicted && (
          <FormSectionCard title={t('accessories.peltier.cardCorrection')} sx={{ gridColumn: '1 / -1' }}>
            <FormSelect<string>
              label={t('accessories.peltier.correctionProbe')}
              value={correction.probe ?? ''}
              options={probeOptions}
              disabled={disabled}
              inputRef={ref('ptck.correction.probe')}
              error={err('ptck.correction.probe')}
              onChange={(probe) => patchCorrection({ probe })}
            />
            <Fields>
              {number('ptck.correction.startC', t('accessories.peltier.start'), correction.startC, '°C', { min: -5, max: 100 })}
              {number('ptck.correction.endC', t('accessories.peltier.end'), correction.endC, '°C', { min: -5, max: 100 })}
              {number('ptck.correction.intervalC', t('accessories.peltier.interval'), correction.intervalC, '°C', { min: 0, max: 105, positive: true })}
              {number('ptck.correction.errorRangeC', t('accessories.peltier.correctionErrorRange'), correction.errorRangeC, '°C', { min: 0, max: 2, positive: true })}
            </Fields>
            {check(
              t('accessories.peltier.preciseMode'),
              correction.precise === true,
              (precise) => patchCorrection({ precise }),
              'ptck.correction',
            )}
            <Fields count={3}>
              {number('ptck.correction.rateCPerMin', t('accessories.peltier.rate'), correction.rateCPerMin, '°C/min', {
                min: 0,
                disabled: !correction.precise,
              })}
              {number('ptck.correction.holdMinutes', t('accessories.peltier.holdTime'), correction.holdMinutes, 'min', {
                min: 0,
                max: 1000,
                disabled: !correction.precise,
              })}
              {number('ptck.correction.waitMinutes', t('accessories.peltier.waitTime'), correction.waitMinutes, 'min', {
                min: 0,
                max: 1000,
                disabled: !correction.precise,
              })}
            </Fields>
          </FormSectionCard>
        )}
      </FormCardGrid>
    </Stack>
  );
}
