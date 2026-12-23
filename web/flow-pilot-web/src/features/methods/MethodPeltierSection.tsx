import { useTranslation } from 'react-i18next';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import FormGroup from '@mui/material/FormGroup';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { formControlSx } from '../../shared/ui/forms/formStyles';
import { NumberInput } from '../../shared/ui/inputs/NumberInput';
import { accessoryDefaultText } from './methodAccessoryDecimals';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import {
  defaultPeltier, defaultTemperatureCorrection, TEMPERATURE_PATH, withTemperatureNumber,
  type Peltier, type TemperatureCapability, type TemperatureDraftInputs, type TemperatureField,
} from './methodTemperature';

interface Props {
  capability: TemperatureCapability;
  value?: Peltier | null;
  raw?: TemperatureDraftInputs;
  exact?: TemperatureDraftInputs;
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onChange: (next: Peltier, raw?: TemperatureDraftInputs, accepted?: TemperatureDraftInputs) => void;
  conflictsWithHolder: boolean;
}

const probeOptions = ['Probe 1', 'Probe 2'].map((value) => ({ label: value, value }));
const monitorOptions = [{ value: 'Block', label: 'Block' }, ...probeOptions];

export function MethodPeltierSection({ capability, value, raw, exact, fieldErrors, focusRef, onChange, conflictsWithHolder }: Props) {
  const { t } = useTranslation('methods');
  const settings = value ?? defaultPeltier(capability.controllerKind);
  const defaults = defaultPeltier(capability.controllerKind);
  const routine = settings.routine ?? defaults.routine;
  const ptck = settings.ptck ?? defaults.ptck;
  const correction = ptck?.correction ?? defaultTemperatureCorrection;
  const ptckMode = capability.controllerKind === 'PTCK';
  const err = (field: string) => fieldErrors[`${TEMPERATURE_PATH}.${field}`];
  const ref = (field: string) => focusRef(`${TEMPERATURE_PATH}.${field}`);
  const patch = (update: Partial<Peltier>) => onChange({ ...settings, ...update });
  const patchPtck = (update: Partial<NonNullable<Peltier['ptck']>>) => patch({ ptck: { ...ptck, ...update } });
  const patchCorrection = (update: Partial<NonNullable<NonNullable<Peltier['ptck']>['correction']>>) =>
    patchPtck({ correction: { ...correction, ...update } });
  const number = (field: TemperatureField, label: string, saved: number | null | undefined, unitLabel = '°C',
    limits: { min?: number; max?: number } = {}) => <NumberInput label={label} value={raw?.[field] ?? exact?.[field] ?? (saved == null ? '' : String(saved))}
      required allowScientificNotation unitLabel={unitLabel} {...limits}
      error={!!err(field)} helperText={err(field)} inputRef={ref(field)}
      onChange={(text) => {
        const draft = { ...raw, [field]: text };
        const next = ptckMode ? { ...settings, ptck } : settings;
        const accepted = accessoryDefaultText(text);
        onChange(withTemperatureNumber(next, field, accepted === undefined ? undefined : Number(accepted)), draft,
          accepted === undefined ? undefined : { [field]: accepted });
      }} />;
  const check = (name: string, checked: boolean, onChange: (checked: boolean) => void, field?: string) =>
    <FormControlLabel label={name} control={<Checkbox size="small" checked={checked}
      slotProps={{ input: field ? { ref: ref(field) } : undefined }} onChange={(_, enabled) => onChange(enabled)} />} />;

  return <FormSection title={t('peltier.title', { kind: capability.controllerKind })}>
    <Stack spacing={1.5}>
      <Box sx={{ border: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)', px: 1.5 }}>
        <FormControlLabel label={t('peltier.enable', { kind: capability.controllerKind })}
          control={<Switch checked={settings.enabled} disabled={!settings.enabled && ptckMode && conflictsWithHolder}
            slotProps={{ input: { ref: ref('enabled') } }}
            onChange={(_, enabled) => patch({ enabled, ...(ptckMode ? { ptck } : { routine }) })} />} />
      </Box>
      {err('enabled') && <Alert severity="error">{err('enabled')}</Alert>}
      {!settings.enabled && ptckMode && conflictsWithHolder &&
        <Alert severity="info">{t('peltier.conflictWithSampler')}</Alert>}
      {(settings.enabled || err('description')) && <TextField label={t('peltier.description')} size="small" value={settings.description ?? ''}
        error={!!err('description')} helperText={err('description')} inputRef={ref('description')}
        slotProps={{ htmlInput: { maxLength: 1000 } }} sx={formControlSx}
        onChange={(event) => patch({ description: event.target.value || null })} />}
      {settings.enabled && <>
        <Alert severity="info">{t('peltier.offlineNotice')}</Alert>
        {!ptckMode && routine && <>
          <FormGroup row>
            {check(t('peltier.temperatureControl'), routine.temperatureControl, (temperatureControl) => patch({ routine: { ...routine, temperatureControl } }), 'routine')}
            {check(t('peltier.externalProbe'), routine.externalProbe, (externalProbe) => patch({ routine: { ...routine, externalProbe } }))}
          </FormGroup>
          {routine.temperatureControl && <FormGrid>
            {number('targetTemperatureC', t('peltier.targetTemperature'), settings.targetTemperatureC, '°C', { min: -5, max: 100 })}
          </FormGrid>}
        </>}
        {ptckMode && ptck && <>
          <FormGrid>
            {number('targetTemperatureC', t('peltier.targetTemperature'), settings.targetTemperatureC, '°C', { min: -5, max: 100 })}
            {number('ptck.errorRangeC', t('peltier.errorRange'), ptck.errorRangeC, '°C', { min: 0, max: 2 })}
            <SearchSelect label={t('peltier.monitorChannel')} value={ptck.monitor ?? ''} options={monitorOptions}
              clearable={false} disabled={ptck.predicted ?? false} inputRef={ref('ptck.monitor')}
              error={!!err('ptck.monitor')} helperText={err('ptck.monitor')}
              onChange={(monitor) => patchPtck({ monitor })} />
          </FormGrid>
          <Box>
            <Typography variant="caption" color="text.secondary">{t('peltier.displayChannels')}</Typography>
            <FormGroup row>
              {check('Block', ptck.displayBlock === true, (displayBlock) => patchPtck({ displayBlock }))}
              {check('Probe 1', ptck.displayProbe1 === true, (displayProbe1) => patchPtck({ displayProbe1 }))}
              {check('Probe 2', ptck.displayProbe2 === true, (displayProbe2) => patchPtck({ displayProbe2 }))}
              {check(t('peltier.predictedTemperature'), ptck.predicted === true, (predicted) => patchPtck({ predicted, correction }), 'ptck')}
            </FormGroup>
          </Box>
          {ptck.predicted && <FormSection title={t('peltier.correctionTitle')}>
            <Stack spacing={1.25}>
              <FormGrid>
                {number('ptck.correction.startC', t('peltier.correctionStart'), correction.startC, '°C', { min: -5, max: 100 })}
                {number('ptck.correction.endC', t('peltier.correctionEnd'), correction.endC, '°C', { min: -5, max: 100 })}
                {number('ptck.correction.intervalC', t('peltier.correctionInterval'), correction.intervalC, '°C', { min: 0, max: 105 })}
                {number('ptck.correction.errorRangeC', t('peltier.correctionErrorRange'), correction.errorRangeC, '°C', { min: 0, max: 2 })}
                <SearchSelect label={t('peltier.correctionProbe')} value={correction.probe ?? ''} options={probeOptions} clearable={false}
                  inputRef={ref('ptck.correction.probe')} error={!!err('ptck.correction.probe')}
                  helperText={err('ptck.correction.probe')} onChange={(probe) => patchCorrection({ probe })} />
              </FormGrid>
              <Box>{check(t('peltier.preciseMode'), correction.precise === true, (precise) => patchCorrection({ precise }), 'ptck.correction')}</Box>
              {correction.precise && <FormGrid>
                {number('ptck.correction.rateCPerMin', t('peltier.rateCPerMin'), correction.rateCPerMin, '°C/min', { min: 0 })}
                {number('ptck.correction.holdMinutes', t('peltier.holdMinutes'), correction.holdMinutes, 'min', { min: 0, max: 1000 })}
                {number('ptck.correction.waitMinutes', t('peltier.waitMinutes'), correction.waitMinutes, 'min', { min: 0, max: 1000 })}
              </FormGrid>}
            </Stack>
          </FormSection>}
        </>}
      </>}
    </Stack>
  </FormSection>;
}
