import type { ReactNode } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { useTranslation } from 'react-i18next';
import {
  FormCardGrid,
  FormInput,
  FormNumberInput,
  FormSectionCard,
  FormSegmented,
  FormSelect,
} from '../../../shared/ui/form';
import { accessoryDefaultText } from '../domain/methodAccessoryDecimals';
import {
  AUTO_SAMPLER_PATH,
  changeSamplerTray,
  defaultAutoSampler,
  type AutoSampler,
  type AutoSamplerCapability,
  type AutoSamplerDecimalText,
  type SamplerDraftInputs,
  type SamplerValue,
} from '../domain/methodAutoSampler';

interface Props {
  capability?: AutoSamplerCapability | null;
  value?: AutoSampler | null;
  raw?: SamplerDraftInputs;
  exact?: AutoSamplerDecimalText | null;
  readOnly?: boolean;
  conflict: boolean;
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onChange: (value: AutoSampler, raw?: SamplerDraftInputs, accepted?: SamplerDraftInputs) => void;
}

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

export function MethodAutoSamplerSection({
  capability,
  value,
  raw,
  exact,
  readOnly = false,
  conflict,
  fieldErrors,
  focusRef,
  onChange,
}: Props) {
  const { t } = useTranslation('methods');
  const settings = value == null ? defaultAutoSampler() : {
    ...defaultAutoSampler(),
    ...value,
    probeDepthMm: value.probeDepthMm,
    fillSeconds: value.fillSeconds,
    purgeSeconds: value.purgeSeconds,
    delaySeconds: value.delaySeconds,
  };
  const model = capability?.models.find((item) => item.model === settings.model);
  const trayCounts = model?.trayPositions ?? [];
  const count = settings.trayPositions ?? 0;
  const disabled = readOnly || !settings.enabled;
  const err = (name: string) => fieldErrors[`${AUTO_SAMPLER_PATH}.${name}`];
  const anchor = (name: string) => focusRef(`${AUTO_SAMPLER_PATH}.${name}`);
  const patch = (change: Partial<AutoSampler>) => onChange({ ...settings, ...change });
  const layout = (change: Partial<AutoSampler>) => capability && onChange(changeSamplerTray(settings, change, capability));
  const unknown = capability != null && !model;

  const number = (field: SamplerValue, label: string) => {
    if (!capability) return null;
    const depth = field === 'probeDepthMm';
    const min = depth ? capability.minProbeDepthMm : capability.minDurationSeconds;
    const max = depth ? capability.maxProbeDepthMm : capability.maxDurationSeconds;
    return (
      <FormNumberInput
        id={`acc-as-${field}`}
        label={label}
        unit={depth ? 'mm' : 's'}
        required
        disabled={disabled}
        min={min}
        max={max}
        value={raw?.[field] ?? exact?.[field] ?? String(settings[field] ?? '')}
        error={err(field)}
        inputRef={anchor(field)}
        onValueChange={(text) => {
          const next = /[eE]/.test(text) ? undefined : accessoryDefaultText(text, min, max);
          onChange(
            next === undefined ? settings : { ...settings, [field]: Number(next) },
            { ...raw, [field]: text },
            next === undefined ? undefined : { [field]: next },
          );
        }}
      />
    );
  };

  const totalFluidic = Number(
    (
      (Number(settings.fillSeconds ?? 0) || 0) +
      (Number(settings.purgeSeconds ?? 0) || 0) +
      (Number(settings.delaySeconds ?? 0) || 0)
    ).toFixed(6),
  );

  return (
    <Stack spacing={1.5}>
      {!capability && <Alert severity="info">{t('autoSampler.unavailable')}</Alert>}
      {unknown && (
        <Alert severity="warning">
          {t('autoSampler.unknownModel', { model: settings.model || t('autoSampler.unspecifiedModel') })}
        </Alert>
      )}
      {(err('enabled') || conflict) && (
        <Alert severity={err('enabled') ? 'error' : 'info'}>
          {err('enabled') ?? t('autoSampler.conflictHint')}
        </Alert>
      )}
      {settings.enabled && model && <Alert severity="info">{t('autoSampler.offlineNotice')}</Alert>}

      <FormInput
        label={t('accessories.description')}
        value={settings.description ?? ''}
        disabled={readOnly || (!settings.enabled && !err('description'))}
        error={err('description')}
        inputRef={anchor('description')}
        maxLength={1000}
        onChange={(event) => patch({ description: event.target.value || null })}
      />

      {capability && (
        <FormCardGrid minTwoColWidth={700} sx={{ alignItems: 'start' }}>
          <FormSectionCard title={t('accessories.autoSampler.cardTray')}>
            <Fields>
              <FormSelect<string>
                label={t('accessories.autoSampler.model')}
                disabled={disabled && !unknown}
                value={settings.model ?? ''}
                inputRef={anchor('model')}
                error={err('model')}
                options={capability.models.map(({ model: val }) => ({ value: val, label: val }))}
                onChange={(nextModel) => { if (nextModel) layout({ model: nextModel }); }}
              />
              {model && (
                <>
                  <FormSelect<string>
                    label={t('accessories.autoSampler.trayLayout')}
                    disabled={disabled}
                    value={String(count)}
                    inputRef={anchor('trayPositions')}
                    error={err('trayPositions')}
                    options={trayCounts.map((val) => ({
                      value: String(val),
                      label: t('accessories.autoSampler.trayPositions', { count: val }),
                    }))}
                    onChange={(trayPositions) => {
                      if (trayPositions) layout({ trayPositions: Number(trayPositions) });
                    }}
                  />
                  <FormSelect<string>
                    label={t('accessories.autoSampler.autozeroPosition')}
                    disabled={disabled}
                    value={String(settings.autozeroPosition ?? '')}
                    inputRef={anchor('autozeroPosition')}
                    error={err('autozeroPosition')}
                    options={trayCounts.includes(count)
                      ? Array.from({ length: count }, (_, i) => ({ label: String(i + 1), value: String(i + 1) }))
                      : []}
                    onChange={(autozeroPosition) => {
                      if (autozeroPosition) layout({ autozeroPosition: Number(autozeroPosition) });
                    }}
                  />
                  {number('probeDepthMm', t('accessories.autoSampler.probeDepth'))}
                </>
              )}
            </Fields>
          </FormSectionCard>

          {model && (
            <FormSectionCard title={t('accessories.fluidic.cardTiming')}>
              <FormSegmented<'flush' | 'return'>
                label={t('accessories.fluidic.afterSampling')}
                disabled={disabled}
                inputRef={anchor('flush')}
                value={settings.flush ? 'flush' : 'return'}
                options={[
                  { value: 'flush', label: t('accessories.fluidic.flush') },
                  { value: 'return', label: t('accessories.fluidic.return') },
                ]}
                onChange={(mode) => patch({ flush: mode === 'flush' })}
              />
              {err('flush') && (
                <Typography variant="caption" color="error">
                  {err('flush')}
                </Typography>
              )}
              <Fields count={3}>
                {number('fillSeconds', t('accessories.fluidic.fillTime'))}
                {number(
                  'purgeSeconds',
                  settings.flush ? t('accessories.fluidic.flushTime') : t('accessories.fluidic.returnTime'),
                )}
                {number('delaySeconds', t('accessories.fluidic.delayTime'))}
              </Fields>
              <Typography variant="body2" color="text.secondary" className="tabular-nums">
                {t('accessories.fluidic.defaultTime', { seconds: totalFluidic })}
              </Typography>
            </FormSectionCard>
          )}
        </FormCardGrid>
      )}
    </Stack>
  );
}
