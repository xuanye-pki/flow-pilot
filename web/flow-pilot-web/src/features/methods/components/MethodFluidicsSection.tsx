import type { ReactNode } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { useTranslation } from 'react-i18next';
import {
  FormCardGrid,
  FormInput,
  FormNumberInput,
  FormSectionCard,
  FormSegmented,
} from '../../../shared/ui/form';
import { accessoryDefaultText } from '../domain/methodAccessoryDecimals';
import {
  defaultSipper,
  defaultStirrer,
  SIPPER_PATH,
  STIRRER_PATH,
  type FluidicsCapability,
  type SipperDecimalText,
  type SipperDrafts,
  type SipperSettings,
  type SipperValue,
  type StirrerSettings,
} from '../domain/methodFluidics';

interface Props {
  capability?: FluidicsCapability | null;
  sipper?: SipperSettings | null;
  stirrer?: StirrerSettings | null;
  raw?: SipperDrafts;
  exact?: SipperDecimalText | null;
  readOnly?: boolean;
  mode?: 'sipper' | 'stirrer' | 'both';
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onSipperChange: (next: SipperSettings, raw?: SipperDrafts, accepted?: SipperDrafts) => void;
  onStirrerChange: (next: StirrerSettings) => void;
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

export function MethodFluidicsSection({
  capability,
  sipper,
  stirrer,
  raw,
  exact,
  readOnly = false,
  mode = 'both',
  fieldErrors,
  focusRef,
  onSipperChange,
  onStirrerChange,
}: Props) {
  const { t } = useTranslation('methods');
  const sip = { ...defaultSipper(capability), ...sipper };
  const mix = { ...defaultStirrer, ...stirrer };
  const speed = capability?.sipperPumpSpeed;
  const speeds = capability?.stirrerSpeeds ?? [];
  const sipDisabled = readOnly || !sip.enabled;
  const mixDisabled = readOnly || !mix.enabled;
  const error = (path: string, field: string) => fieldErrors[`${path}.${field}`];
  const anchor = (path: string, field: string) => focusRef(`${path}.${field}`);
  const patchSipper = (change: Partial<SipperSettings>) => onSipperChange({ ...sip, ...change });
  const patchStirrer = (change: Partial<StirrerSettings>) => onStirrerChange({ ...mix, ...change });

  const numeric = (field: SipperValue, label: string, min = 0, max = 9999, unit = 's') => (
    <FormNumberInput
      id={`acc-sipper-${field}`}
      label={label}
      unit={unit}
      required
      disabled={sipDisabled}
      min={min}
      max={max}
      value={raw?.[field] ?? exact?.[field] ?? String(sip[field] ?? '')}
      error={error(SIPPER_PATH, field)}
      inputRef={anchor(SIPPER_PATH, field)}
      onValueChange={(text) => {
        const next = /[eE]/.test(text) ? undefined : accessoryDefaultText(text, min, max);
        onSipperChange(
          next === undefined ? sip : { ...sip, [field]: Number(next) },
          { ...raw, [field]: text },
          next === undefined ? undefined : { [field]: next },
        );
      }}
    />
  );

  const totalFluidic = Number(
    (
      (Number(sip.fillSeconds ?? 0) || 0) +
      (Number(sip.purgeSeconds ?? 0) || 0) +
      (Number(sip.delaySeconds ?? 0) || 0)
    ).toFixed(6),
  );

  const showSipper = mode === 'sipper' || mode === 'both';
  const showStirrer = mode === 'stirrer' || mode === 'both';

  return (
    <Stack spacing={1.5}>
      {showSipper && (
        <Stack spacing={1.5}>
          {!capability?.sipperAvailable && <Alert severity="info">{t('fluidics.sipperUnavailable')}</Alert>}
          {error(SIPPER_PATH, 'enabled') && <Alert severity="error">{error(SIPPER_PATH, 'enabled')}</Alert>}
          {sip.enabled && capability?.sipperAvailable && (
            <Alert severity="info">{t('fluidics.sipperOfflineOnly')}</Alert>
          )}

          <FormInput
            label={t('accessories.description')}
            value={sip.description ?? ''}
            disabled={readOnly || (!sip.enabled && !error(SIPPER_PATH, 'description'))}
            error={error(SIPPER_PATH, 'description')}
            inputRef={anchor(SIPPER_PATH, 'description')}
            maxLength={1000}
            onChange={(event) => patchSipper({ description: event.target.value || null })}
          />

          <FormCardGrid minTwoColWidth={700} sx={{ alignItems: 'start' }}>
            <FormSectionCard title={t('accessories.fluidic.cardTiming')}>
              <FormSegmented<'flush' | 'return'>
                label={t('accessories.fluidic.afterSampling')}
                disabled={sipDisabled || !capability?.sipperAvailable}
                inputRef={anchor(SIPPER_PATH, 'flush')}
                value={sip.flush ? 'flush' : 'return'}
                options={[
                  { value: 'flush', label: t('accessories.fluidic.flush') },
                  { value: 'return', label: t('accessories.fluidic.return') },
                ]}
                onChange={(nextMode) =>
                  patchSipper({
                    flush: nextMode === 'flush',
                    ...(nextMode === 'flush' ? { promptBeforeFlushing: sip.promptBeforeFlushing ?? false } : {}),
                  })
                }
              />
              {error(SIPPER_PATH, 'flush') && (
                <Typography variant="caption" color="error">
                  {error(SIPPER_PATH, 'flush')}
                </Typography>
              )}
              <Fields count={3}>
                {numeric('fillSeconds', t('accessories.fluidic.fillTime'))}
                {numeric(
                  'purgeSeconds',
                  sip.flush ? t('accessories.fluidic.flushTime') : t('accessories.fluidic.returnTime'),
                )}
                {numeric('delaySeconds', t('accessories.fluidic.delayTime'))}
              </Fields>
              <Typography variant="body2" color="text.secondary" className="tabular-nums">
                {t('accessories.fluidic.defaultTime', { seconds: totalFluidic })}
              </Typography>
              <FormControlLabel
                label={t('accessories.fluidic.promptBeforeFlushing')}
                control={
                  <Checkbox
                    disabled={sipDisabled || !sip.flush || !capability?.sipperAvailable}
                    checked={sip.promptBeforeFlushing === true}
                    slotProps={{ input: { ref: anchor(SIPPER_PATH, 'promptBeforeFlushing') } }}
                    onChange={(_, promptBeforeFlushing) => patchSipper({ promptBeforeFlushing })}
                  />
                }
              />
              {error(SIPPER_PATH, 'promptBeforeFlushing') && (
                <Typography variant="caption" color="error">
                  {error(SIPPER_PATH, 'promptBeforeFlushing')}
                </Typography>
              )}
            </FormSectionCard>

            {speed && (
              <FormSectionCard title={t('accessories.sipper.cardPump')}>
                {numeric('pumpSpeedRpm', t('accessories.sipper.pumpSpeed'), speed.minRpm, speed.maxRpm, 'rpm')}
              </FormSectionCard>
            )}
          </FormCardGrid>
        </Stack>
      )}

      {showStirrer && (
        <Stack spacing={1.5}>
          {!speeds.length && <Alert severity="info">{t('fluidics.stirrerUnavailable')}</Alert>}
          {error(STIRRER_PATH, 'enabled') && <Alert severity="error">{error(STIRRER_PATH, 'enabled')}</Alert>}
          {mix.enabled && speeds.length > 0 && <Alert severity="info">{t('fluidics.stirrerOfflineOnly')}</Alert>}

          <FormInput
            label={t('accessories.description')}
            value={mix.description ?? ''}
            disabled={readOnly || (!mix.enabled && !error(STIRRER_PATH, 'description'))}
            error={error(STIRRER_PATH, 'description')}
            inputRef={anchor(STIRRER_PATH, 'description')}
            maxLength={1000}
            onChange={(event) => patchStirrer({ description: event.target.value || null })}
          />

          <FormCardGrid minTwoColWidth={700} sx={{ alignItems: 'start' }}>
            <FormSectionCard title={t('accessories.stirrer.cardSpeed')}>
              <FormSegmented<string>
                label={t('accessories.stirrer.stirrerSpeed')}
                disabled={mixDisabled || !speeds.length}
                inputRef={anchor(STIRRER_PATH, 'speed')}
                value={mix.speed ?? speeds[0] ?? ''}
                options={speeds.map((item) => ({ value: item, label: item }))}
                onChange={(val) => patchStirrer({ speed: val })}
              />
              {error(STIRRER_PATH, 'speed') && (
                <Typography variant="caption" color="error">
                  {error(STIRRER_PATH, 'speed')}
                </Typography>
              )}
            </FormSectionCard>
          </FormCardGrid>
        </Stack>
      )}
    </Stack>
  );
}
