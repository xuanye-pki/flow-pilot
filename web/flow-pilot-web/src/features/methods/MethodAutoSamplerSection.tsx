import { useTranslation } from 'react-i18next';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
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
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import {
  AUTO_SAMPLER_PATH, changeSamplerTray, defaultAutoSampler,
  type AutoSampler, type AutoSamplerCapability, type AutoSamplerDecimalText, type SamplerDraftInputs, type SamplerValue,
} from './methodAutoSampler';

interface Props {
  capability?: AutoSamplerCapability | null;
  value?: AutoSampler | null;
  raw?: SamplerDraftInputs;
  exact?: AutoSamplerDecimalText | null;
  conflict: boolean;
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onChange: (value: AutoSampler, raw?: SamplerDraftInputs, accepted?: SamplerDraftInputs) => void;
}

export function MethodAutoSamplerSection({ capability, value, raw, exact, conflict, fieldErrors, focusRef, onChange }: Props) {
  const { t } = useTranslation('methods');
  const settings = value == null ? defaultAutoSampler() : {
    ...defaultAutoSampler(), ...value,
    probeDepthMm: value.probeDepthMm, fillSeconds: value.fillSeconds,
    purgeSeconds: value.purgeSeconds, delaySeconds: value.delaySeconds,
  };
  const model = capability?.models.find((item) => item.model === settings.model);
  const trayCounts = model?.trayPositions ?? [];
  const count = settings.trayPositions ?? 0;
  const err = (name: string) => fieldErrors[`${AUTO_SAMPLER_PATH}.${name}`];
  const anchor = (name: string) => focusRef(`${AUTO_SAMPLER_PATH}.${name}`);
  const patch = (change: Partial<AutoSampler>) => onChange({ ...settings, ...change });
  const layout = (change: Partial<AutoSampler>) => capability && onChange(changeSamplerTray(settings, change, capability));
  const number = (field: SamplerValue, label: string) => {
    const depth = field === 'probeDepthMm';
    if (!capability) return null;
    const min = depth ? capability.minProbeDepthMm : capability.minDurationSeconds;
    const max = depth ? capability.maxProbeDepthMm : capability.maxDurationSeconds;
    return <NumberInput label={label} unitLabel={depth ? 'mm' : 's'} required allowScientificNotation min={min} max={max}
      value={raw?.[field] ?? exact?.[field] ?? String(settings[field] ?? '')}
      error={!!err(field)} helperText={err(field)} inputRef={anchor(field)}
      onChange={(text) => {
        const next = accessoryDefaultText(text, min, max);
        onChange(next === undefined ? settings : { ...settings, [field]: Number(next) }, { ...raw, [field]: text },
          next === undefined ? undefined : { [field]: next });
      }} />;
  };
  const unknown = capability != null && !model;
  return <FormSection title={t('autoSampler.title')}>
    <Stack spacing={1.5}>
      <Box sx={{ border: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)', px: 1.5 }}>
        <FormControlLabel label={t('autoSampler.enable')}
          control={<Switch checked={settings.enabled} disabled={!settings.enabled && (conflict || !model)}
            slotProps={{ input: { ref: anchor('enabled') } }}
            onChange={(_, enabled) => { if (enabled) layout({ enabled }); else patch({ enabled }); }} />} />
      </Box>
      {!capability && <Alert severity="info">{t('autoSampler.unavailable')}</Alert>}
      {unknown && <Alert severity="warning">{t('autoSampler.unknownModel', { model: settings.model || t('autoSampler.unspecifiedModel') })}</Alert>}
      {(err('enabled') || conflict) && <Alert severity={err('enabled') ? 'error' : 'info'}>
        {err('enabled') ?? t('autoSampler.conflictHint')}
      </Alert>}
      {capability && (settings.enabled || unknown) && <FormGrid>
        <SearchSelect label={t('autoSampler.modelLabel')} value={settings.model ?? ''} clearable={false} inputRef={anchor('model')}
          error={!!err('model')} helperText={err('model')} options={capability.models.map(({ model: value }) => ({ value, label: value }))}
          onChange={(model) => { if (model) layout({ model }); }} />
        {settings.enabled && model && <>
          <SearchSelect label={t('autoSampler.trayLayout')} value={String(count)} clearable={false} inputRef={anchor('trayPositions')}
            error={!!err('trayPositions')} helperText={err('trayPositions')}
            options={trayCounts.map((value) => ({ value: String(value), label: t('autoSampler.trayPositionsOption', { count: value }) }))}
            onChange={(trayPositions) => { if (trayPositions) layout({ trayPositions: Number(trayPositions) }); }} />
          <SearchSelect label={t('autoSampler.autozeroPosition')} value={String(settings.autozeroPosition ?? '')} clearable={false} inputRef={anchor('autozeroPosition')}
            error={!!err('autozeroPosition')} helperText={err('autozeroPosition')}
            options={trayCounts.includes(count) ? Array.from({ length: count }, (_, i) => ({ label: String(i + 1), value: String(i + 1) })) : []}
            onChange={(autozeroPosition) => { if (autozeroPosition) layout({ autozeroPosition: Number(autozeroPosition) }); }} />
          {number('probeDepthMm', t('autoSampler.probeDepth'))}
        </>}
      </FormGrid>}
      {(settings.enabled || err('description')) && <TextField label={t('autoSampler.description')} size="small" value={settings.description ?? ''}
        error={!!err('description')} helperText={err('description')} inputRef={anchor('description')}
        slotProps={{ htmlInput: { maxLength: 1000 } }} sx={formControlSx}
        onChange={(event) => patch({ description: event.target.value || null })} />}
      {settings.enabled && model && <>
        <FormSection title={t('autoSampler.flowTimingTitle')}>
          <Stack spacing={1}>
            <Stack spacing={0.5}>
              <Typography variant="caption" color="text.secondary">{t('autoSampler.afterSampling')}</Typography>
              <ToggleButtonGroup exclusive size="small" aria-label={t('autoSampler.afterSampling')} value={settings.flush == null ? null : settings.flush ? 'flush' : 'return'}
                onChange={(_, mode: string | null) => { if (mode) patch({ flush: mode === 'flush' }); }}>
                <ToggleButton value="flush" ref={anchor('flush')}>{t('autoSampler.flush')}</ToggleButton>
                <ToggleButton value="return">{t('autoSampler.return')}</ToggleButton>
              </ToggleButtonGroup>
              {err('flush') && <Typography variant="caption" color="error">{err('flush')}</Typography>}
            </Stack>
            <FormGrid>
              {number('fillSeconds', t('autoSampler.fillSeconds'))}
              {number('purgeSeconds', settings.flush ? t('autoSampler.purgeSecondsFlush') : t('autoSampler.purgeSecondsReturn'))}
              {number('delaySeconds', t('autoSampler.delaySeconds'))}
            </FormGrid>
          </Stack>
        </FormSection>
        <Alert severity="info">{t('autoSampler.offlineNotice')}</Alert>
      </>}
    </Stack>
  </FormSection>;
}
