import { useTranslation } from 'react-i18next';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import TextField from '@mui/material/TextField';
import ToggleButton from '@mui/material/ToggleButton';
import ToggleButtonGroup from '@mui/material/ToggleButtonGroup';
import Typography from '@mui/material/Typography';
import { FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { formControlSx } from '../../shared/ui/forms/formStyles';
import { NumberInput } from '../../shared/ui/inputs/NumberInput';
import { accessoryDefaultText } from './methodAccessoryDecimals';
import {
  defaultSipper, defaultStirrer, SIPPER_PATH, STIRRER_PATH,
  type FluidicsCapability, type SipperDecimalText, type SipperDrafts, type SipperSettings, type SipperValue, type StirrerSettings,
} from './methodFluidics';

interface Props {
  capability?: FluidicsCapability | null;
  sipper?: SipperSettings | null;
  stirrer?: StirrerSettings | null;
  raw?: SipperDrafts;
  exact?: SipperDecimalText | null;
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onSipperChange: (next: SipperSettings, raw?: SipperDrafts, accepted?: SipperDrafts) => void;
  onStirrerChange: (next: StirrerSettings) => void;
}

export function MethodFluidicsSection({ capability, sipper, stirrer, raw, exact, fieldErrors, focusRef, onSipperChange, onStirrerChange }: Props) {
  const { t } = useTranslation('methods');
  const sip = { ...defaultSipper(capability), ...sipper };
  const mix = { ...defaultStirrer, ...stirrer };
  const speed = capability?.sipperPumpSpeed;
  const speeds = capability?.stirrerSpeeds ?? [];
  const error = (path: string, field: string) => fieldErrors[`${path}.${field}`];
  const anchor = (path: string, field: string) => focusRef(`${path}.${field}`);
  const patchSipper = (change: Partial<SipperSettings>) => onSipperChange({ ...sip, ...change });
  const patchStirrer = (change: Partial<StirrerSettings>) => onStirrerChange({ ...mix, ...change });
  const numeric = (field: SipperValue, label: string, min = 0, max = 9999, unitLabel = 's') =>
    <NumberInput label={label} unitLabel={unitLabel} required allowScientificNotation min={min} max={max}
      value={raw?.[field] ?? exact?.[field] ?? String(sip[field] ?? '')}
      error={!!error(SIPPER_PATH, field)} helperText={error(SIPPER_PATH, field)} inputRef={anchor(SIPPER_PATH, field)}
      onChange={(text) => {
        const next = accessoryDefaultText(text, min, max);
        onSipperChange(next === undefined ? sip : { ...sip, [field]: Number(next) }, { ...raw, [field]: text },
          next === undefined ? undefined : { [field]: next });
      }} />;
  const description = (path: string, label: string, value: string | null | undefined, onChange: (text: string | null) => void) =>
    <TextField label={label} size="small" value={value ?? ''} error={!!error(path, 'description')} helperText={error(path, 'description')}
      inputRef={anchor(path, 'description')} slotProps={{ htmlInput: { maxLength: 1000 } }} sx={formControlSx}
      onChange={(event) => onChange(event.target.value || null)} />;
  return <>
    <FormSection title={t('fluidics.sipperTitle')}>
      <Stack spacing={1.25}>
        <Box sx={{ border: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)', px: 1.5 }}>
          <FormControlLabel label={t('fluidics.enableSipper')} control={<Switch checked={sip.enabled}
            disabled={!sip.enabled && !capability?.sipperAvailable} slotProps={{ input: { ref: anchor(SIPPER_PATH, 'enabled') } }}
            onChange={(_, enabled) => patchSipper({ enabled })} />} />
        </Box>
        {!capability?.sipperAvailable && <Alert severity="info">{t('fluidics.sipperUnavailable')}</Alert>}
        {error(SIPPER_PATH, 'enabled') && <Alert severity="error">{error(SIPPER_PATH, 'enabled')}</Alert>}
        {(sip.enabled || error(SIPPER_PATH, 'description')) && description(SIPPER_PATH, t('fluidics.sipperDescription'), sip.description,
          (value) => patchSipper({ description: value }))}
        {sip.enabled && capability?.sipperAvailable && <>
          <Alert severity="info">{t('fluidics.sipperOfflineOnly')}</Alert>
          <Stack spacing={0.5}>
            <Typography variant="caption" color="text.secondary">{t('fluidics.afterInjection')}</Typography>
            <ToggleButtonGroup exclusive size="small" aria-label={t('fluidics.afterInjection')}
              value={sip.flush == null ? null : (sip.flush ? 'flush' : 'return')}
              onChange={(_, mode: string | null) => { if (mode) patchSipper({
                flush: mode === 'flush',
                ...(mode === 'flush' ? { promptBeforeFlushing: sip.promptBeforeFlushing ?? false } : {}),
              }); }}>
              <ToggleButton value="flush" ref={anchor(SIPPER_PATH, 'flush')}>{t('fluidics.flush')}</ToggleButton>
              <ToggleButton value="return">{t('fluidics.return')}</ToggleButton>
            </ToggleButtonGroup>
            {error(SIPPER_PATH, 'flush') && <Typography variant="caption" color="error">{error(SIPPER_PATH, 'flush')}</Typography>}
          </Stack>
          <FormGrid>
            {numeric('fillSeconds', t('fluidics.fillSeconds'))}
            {numeric('purgeSeconds', sip.flush ? t('fluidics.purgeSecondsFlush') : t('fluidics.purgeSecondsReturn'))}
            {numeric('delaySeconds', t('fluidics.delaySeconds'))}
            {speed && numeric('pumpSpeedRpm', t('fluidics.pumpSpeed'), speed.minRpm, speed.maxRpm, 'rpm')}
          </FormGrid>
          {!speed && <Typography variant="caption" color="text.secondary">{t('fluidics.noPumpSpeed')}</Typography>}
          {sip.flush && <Box>
            <FormControlLabel label={t('fluidics.promptBeforeFlushing')} control={<Checkbox size="small" checked={sip.promptBeforeFlushing === true}
              slotProps={{ input: { ref: anchor(SIPPER_PATH, 'promptBeforeFlushing') } }}
              onChange={(_, promptBeforeFlushing) => patchSipper({ promptBeforeFlushing })} />} />
            {error(SIPPER_PATH, 'promptBeforeFlushing') &&
              <Typography variant="caption" color="error">{error(SIPPER_PATH, 'promptBeforeFlushing')}</Typography>}
          </Box>}
        </>}
      </Stack>
    </FormSection>

    <FormSection title={t('fluidics.stirrerTitle')}>
      <Stack spacing={1.25}>
        <Box sx={{ border: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)', px: 1.5 }}>
          <FormControlLabel label={t('fluidics.enableStirrer')} control={<Switch checked={mix.enabled} disabled={!mix.enabled && !speeds.length}
            slotProps={{ input: { ref: anchor(STIRRER_PATH, 'enabled') } }} onChange={(_, enabled) => patchStirrer({ enabled })} />} />
        </Box>
        {!speeds.length && <Alert severity="info">{t('fluidics.stirrerUnavailable')}</Alert>}
        {error(STIRRER_PATH, 'enabled') && <Alert severity="error">{error(STIRRER_PATH, 'enabled')}</Alert>}
        {(mix.enabled || error(STIRRER_PATH, 'description')) && description(STIRRER_PATH, t('fluidics.stirrerDescription'), mix.description,
          (value) => patchStirrer({ description: value }))}
        {mix.enabled && speeds.length > 0 && <Stack spacing={0.5}>
          <Alert severity="info">{t('fluidics.stirrerOfflineOnly')}</Alert>
          <Typography variant="caption" color="text.secondary">{t('fluidics.stirrerSpeed')}</Typography>
          <ToggleButtonGroup exclusive size="small" aria-label={t('fluidics.stirrerSpeed')} value={mix.speed ?? null}
            onChange={(_, value: string | null) => { if (value) patchStirrer({ speed: value }); }}>
            {speeds.map((item, index) => <ToggleButton key={item} value={item} ref={index === 0 ? anchor(STIRRER_PATH, 'speed') : undefined}>
              {item}
            </ToggleButton>)}
          </ToggleButtonGroup>
          {error(STIRRER_PATH, 'speed') && <Typography variant="caption" color="error">{error(STIRRER_PATH, 'speed')}</Typography>}
        </Stack>}
      </Stack>
    </FormSection>
  </>;
}
