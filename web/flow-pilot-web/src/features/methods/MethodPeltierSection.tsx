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

  return <FormSection title={`${capability.controllerKind} Peltier`}>
    <Stack spacing={1.5}>
      <Box sx={{ border: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)', px: 1.5 }}>
        <FormControlLabel label={`启用 ${capability.controllerKind} Peltier`}
          control={<Switch checked={settings.enabled} disabled={!settings.enabled && ptckMode && conflictsWithHolder}
            slotProps={{ input: { ref: ref('enabled') } }}
            onChange={(_, enabled) => patch({ enabled, ...(ptckMode ? { ptck } : { routine }) })} />} />
      </Box>
      {err('enabled') && <Alert severity="error">{err('enabled')}</Alert>}
      {!settings.enabled && ptckMode && conflictsWithHolder &&
        <Alert severity="info">请先停用 Legacy AutoSampler；PTCK 需要联动线性池架。</Alert>}
      {(settings.enabled || err('description')) && <TextField label="温控说明" size="small" value={settings.description ?? ''}
        error={!!err('description')} helperText={err('description')} inputRef={ref('description')}
        slotProps={{ htmlInput: { maxLength: 1000 } }} sx={formControlSx}
        onChange={(event) => patch({ description: event.target.value || null })} />}
      {settings.enabled && <>
        <Alert severity="info">温控仅支持离线配置，暂不能发布执行。</Alert>
        {!ptckMode && routine && <>
          <FormGroup row>
            {check('温度控制', routine.temperatureControl, (temperatureControl) => patch({ routine: { ...routine, temperatureControl } }), 'routine')}
            {check('外接温度探头', routine.externalProbe, (externalProbe) => patch({ routine: { ...routine, externalProbe } }))}
          </FormGroup>
          {routine.temperatureControl && <FormGrid>
            {number('targetTemperatureC', '目标温度', settings.targetTemperatureC, '°C', { min: -5, max: 100 })}
          </FormGrid>}
        </>}
        {ptckMode && ptck && <>
          <FormGrid>
            {number('targetTemperatureC', '目标温度', settings.targetTemperatureC, '°C', { min: -5, max: 100 })}
            {number('ptck.errorRangeC', '允许误差', ptck.errorRangeC, '°C', { min: 0, max: 2 })}
            <SearchSelect label="监控通道" value={ptck.monitor ?? ''} options={monitorOptions}
              clearable={false} disabled={ptck.predicted ?? false} inputRef={ref('ptck.monitor')}
              error={!!err('ptck.monitor')} helperText={err('ptck.monitor')}
              onChange={(monitor) => patchPtck({ monitor })} />
          </FormGrid>
          <Box>
            <Typography variant="caption" color="text.secondary">显示通道</Typography>
            <FormGroup row>
              {check('Block', ptck.displayBlock === true, (displayBlock) => patchPtck({ displayBlock }))}
              {check('Probe 1', ptck.displayProbe1 === true, (displayProbe1) => patchPtck({ displayProbe1 }))}
              {check('Probe 2', ptck.displayProbe2 === true, (displayProbe2) => patchPtck({ displayProbe2 }))}
              {check('预测温度', ptck.predicted === true, (predicted) => patchPtck({ predicted, correction }), 'ptck')}
            </FormGroup>
          </Box>
          {ptck.predicted && <FormSection title="温度校正">
            <Stack spacing={1.25}>
              <FormGrid>
                {number('ptck.correction.startC', '校正起始温度', correction.startC, '°C', { min: -5, max: 100 })}
                {number('ptck.correction.endC', '校正结束温度', correction.endC, '°C', { min: -5, max: 100 })}
                {number('ptck.correction.intervalC', '校正间隔', correction.intervalC, '°C', { min: 0, max: 105 })}
                {number('ptck.correction.errorRangeC', '校正允许误差', correction.errorRangeC, '°C', { min: 0, max: 2 })}
                <SearchSelect label="校正探头" value={correction.probe ?? ''} options={probeOptions} clearable={false}
                  inputRef={ref('ptck.correction.probe')} error={!!err('ptck.correction.probe')}
                  helperText={err('ptck.correction.probe')} onChange={(probe) => patchCorrection({ probe })} />
              </FormGrid>
              <Box>{check('精确模式', correction.precise === true, (precise) => patchCorrection({ precise }), 'ptck.correction')}</Box>
              {correction.precise && <FormGrid>
                {number('ptck.correction.rateCPerMin', '温度变化速率', correction.rateCPerMin, '°C/min', { min: 0 })}
                {number('ptck.correction.holdMinutes', '保温时间', correction.holdMinutes, 'min', { min: 0, max: 1000 })}
                {number('ptck.correction.waitMinutes', '等待时间', correction.waitMinutes, 'min', { min: 0, max: 1000 })}
              </FormGrid>}
            </Stack>
          </FormSection>}
        </>}
      </>}
    </Stack>
  </FormSection>;
}
