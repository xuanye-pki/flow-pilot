import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import ListItemButton from '@mui/material/ListItemButton';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import Typography from '@mui/material/Typography';
import { Droplets, Grid3x3, Pipette, RotateCw, Thermometer } from 'lucide-react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import type { MethodAccessories } from '../domain/methodAccessories';
import { defaultCellChanger } from '../domain/methodAccessories';
import { changeSamplerTray, defaultAutoSampler, type AutoSampler, type AutoSamplerCapability, type AutoSamplerDecimalText, type SamplerDraftInputs } from '../domain/methodAutoSampler';
import { defaultSipper, defaultStirrer, type FluidicsCapability, type SipperDecimalText, type SipperDrafts, type SipperSettings, type StirrerSettings } from '../domain/methodFluidics';
import { defaultPeltier, type Peltier, type TemperatureCapability, type TemperatureDraftInputs } from '../domain/methodTemperature';
import { MethodAccessoriesSection } from './MethodAccessoriesSection';
import { MethodAutoSamplerSection } from './MethodAutoSamplerSection';
import { MethodFluidicsSection } from './MethodFluidicsSection';
import { MethodPeltierSection } from './MethodPeltierSection';

export type AccessoryPane = 'cellChanger' | 'autoSampler' | 'peltier' | 'sipper' | 'stirrer';

const accessoryIcons = {
  cellChanger: Grid3x3,
  autoSampler: Pipette,
  peltier: Thermometer,
  sipper: Droplets,
  stirrer: RotateCw,
} as const;

export function accessoryDisplayName(item: AccessoryPane, t: TFunction<'methods'>): string {
  switch (item) {
    case 'cellChanger': return t('accessories.names.cellChanger');
    case 'autoSampler': return t('accessories.names.autoSampler');
    case 'peltier': return t('accessories.names.peltier');
    case 'sipper': return t('accessories.names.sipper');
    case 'stirrer': return t('accessories.names.stirrer');
  }
}

export function accessorySummary(
  item: AccessoryPane,
  accessories: MethodAccessories | null | undefined,
  options: {
    temperature?: TemperatureCapability | null;
    fluidicCapability?: FluidicsCapability | null;
    offLabel: string;
  },
): string {
  const { offLabel, temperature, fluidicCapability } = options;
  switch (item) {
    case 'cellChanger': {
      const c = accessories?.linearCellChanger;
      if (!c?.enabled) return offLabel;
      return `${c.slotCount}+1 · ${c.enabledSlots?.length ?? 0}/${c.slotCount} active`;
    }
    case 'autoSampler': {
      const s = accessories?.legacyAutoSampler;
      if (!s?.enabled) return offLabel;
      return `${s.model ?? '—'} · ${s.trayPositions ?? 0}-pos · ${s.flush ? 'Flush' : 'Return'}`;
    }
    case 'peltier': {
      const p = accessories?.peltier;
      if (!p?.enabled) return offLabel;
      const target = `${p.targetTemperatureC ?? 25} °C`;
      if (temperature?.controllerKind === 'PTCK' || p.kind === 'PTCK') {
        return `${target} · ${p.ptck?.predicted ? 'Predicted' : p.ptck?.monitor ?? 'Block'}`;
      }
      if (!p.routine?.temperatureControl) {
        return p.routine?.externalProbe ? 'Probe only' : 'Control off';
      }
      return `${target}${p.routine?.externalProbe ? ' · Probe' : ''}`;
    }
    case 'sipper': {
      const s = accessories?.sipper;
      if (!s?.enabled) return offLabel;
      const speedPart = fluidicCapability?.sipperPumpSpeed && s.pumpSpeedRpm != null
        ? `${s.pumpSpeedRpm} rpm · `
        : '';
      return `${speedPart}${s.flush ? 'Flush' : 'Return'}`;
    }
    case 'stirrer': {
      const m = accessories?.stirrer;
      if (!m?.enabled) return offLabel;
      return m.speed ?? '—';
    }
  }
}

export interface MethodAccessoriesWorkspaceProps {
  available: AccessoryPane[];
  selected: AccessoryPane | undefined;
  onSelect: (pane: AccessoryPane) => void;
  accessories: MethodAccessories | null | undefined;
  cellCounts: readonly number[];
  samplerCapability?: AutoSamplerCapability | null;
  temperature?: TemperatureCapability | null;
  fluidicCapability?: FluidicsCapability | null;
  samplerDraftInputs?: SamplerDraftInputs;
  autoSamplerDecimalText?: AutoSamplerDecimalText | null;
  temperatureDraftInputs?: TemperatureDraftInputs;
  temperatureDecimalInputs?: TemperatureDraftInputs;
  sipperDrafts?: SipperDrafts;
  sipperDecimalText?: SipperDecimalText | null;
  readOnly: boolean;
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onCellChangerChange: (changer: NonNullable<MethodAccessories['linearCellChanger']>) => void;
  onAutoSamplerChange: (value: AutoSampler, raw?: SamplerDraftInputs, accepted?: SamplerDraftInputs) => void;
  onPeltierChange: (next: Peltier, raw?: TemperatureDraftInputs, accepted?: TemperatureDraftInputs) => void;
  onSipperChange: (next: SipperSettings, raw?: SipperDrafts, accepted?: SipperDrafts) => void;
  onStirrerChange: (next: StirrerSettings) => void;
}

export function MethodAccessoriesWorkspace({
  available,
  selected,
  onSelect,
  accessories,
  cellCounts,
  samplerCapability,
  temperature,
  fluidicCapability,
  samplerDraftInputs,
  autoSamplerDecimalText,
  temperatureDraftInputs,
  temperatureDecimalInputs,
  sipperDrafts,
  sipperDecimalText,
  readOnly,
  fieldErrors,
  focusRef,
  onCellChangerChange,
  onAutoSamplerChange,
  onPeltierChange,
  onSipperChange,
  onStirrerChange,
}: MethodAccessoriesWorkspaceProps) {
  const { t } = useTranslation('methods');
  const cellChanger = accessories?.linearCellChanger;
  const autoSampler = accessories?.legacyAutoSampler;
  const peltier = accessories?.peltier;
  const sipper = accessories?.sipper;
  const stirrer = accessories?.stirrer;

  const isEnabled = (item: AccessoryPane): boolean => {
    switch (item) {
      case 'cellChanger': return cellChanger?.enabled === true;
      case 'autoSampler': return autoSampler?.enabled === true;
      case 'peltier': return peltier?.enabled === true;
      case 'sipper': return sipper?.enabled === true;
      case 'stirrer': return stirrer?.enabled === true;
    }
  };

  const canEnable = (item: AccessoryPane): boolean => {
    if (isEnabled(item)) return true;
    switch (item) {
      case 'cellChanger':
        return cellCounts.length > 0 && autoSampler?.enabled !== true;
      case 'autoSampler': {
        const current = autoSampler ?? defaultAutoSampler();
        const model = samplerCapability?.models.find((m) => m.model === current.model);
        return Boolean(model) && cellChanger?.enabled !== true && !(peltier?.enabled === true && peltier.kind === 'PTCK');
      }
      case 'peltier':
        if (!temperature) return false;
        return temperature.controllerKind !== 'PTCK' || autoSampler?.enabled !== true;
      case 'sipper':
        return Boolean(fluidicCapability?.sipperAvailable);
      case 'stirrer':
        return Boolean(fluidicCapability?.stirrerSpeeds?.length);
    }
  };

  const toggleItem = (item: AccessoryPane, checked: boolean) => {
    onSelect(item);
    switch (item) {
      case 'cellChanger': {
        const base = cellChanger ?? defaultCellChanger(cellCounts);
        if (!checked) {
          onCellChangerChange({ ...base, enabled: false });
          return;
        }
        const slots = cellCounts.includes(base.slotCount)
          ? Array.from({ length: base.slotCount }, (_, i) => i + 1)
          : [];
        if (!slots.length) {
          onCellChangerChange({ ...defaultCellChanger(cellCounts), description: base.description, enabled: true });
          return;
        }
        const validSelected = base.enabledSlots?.length &&
          new Set(base.enabledSlots).size === base.enabledSlots.length &&
          base.enabledSlots.every((slot) => slots.includes(slot))
          ? base.enabledSlots
          : slots;
        onCellChangerChange({ ...base, enabled: true, enabledSlots: validSelected });
        return;
      }
      case 'autoSampler': {
        const base = autoSampler == null ? defaultAutoSampler() : { ...defaultAutoSampler(), ...autoSampler };
        if (checked && samplerCapability) {
          onAutoSamplerChange(changeSamplerTray(base, { enabled: true }, samplerCapability));
        } else {
          onAutoSamplerChange({ ...base, enabled: checked });
        }
        return;
      }
      case 'peltier': {
        if (!temperature) return;
        const defaults = defaultPeltier(temperature.controllerKind);
        const base = peltier ?? defaults;
        onPeltierChange({
          ...base,
          enabled: checked,
          ...(temperature.controllerKind === 'PTCK'
            ? { ptck: base.ptck ?? defaults.ptck }
            : { routine: base.routine ?? defaults.routine }),
        });
        return;
      }
      case 'sipper': {
        const base = { ...defaultSipper(fluidicCapability), ...sipper };
        onSipperChange({ ...base, enabled: checked });
        return;
      }
      case 'stirrer': {
        const base = { ...defaultStirrer, ...stirrer };
        onStirrerChange({ ...base, enabled: checked });
        return;
      }
    }
  };

  const activeName = selected ? accessoryDisplayName(selected, t) : '';
  const activeHeading = selected === 'peltier' && temperature
    ? t('accessories.peltierHeading', { temperature: temperature.controllerKind })
    : activeName;
  const activeEnabled = selected ? isEnabled(selected) : false;

  return (
    <Stack
      tabIndex={-1}
      ref={focusRef('accessories')}
      sx={{ maxWidth: 1160, gap: 2, containerType: 'inline-size' }}
    >
      <Typography variant="h2">{t('accessories.title')}</Typography>

      {!available.length ? (
        <Typography variant="body2" color="text.secondary">
          {t('editor.noAccessories')}
        </Typography>
      ) : (
        <Box
          sx={{
            display: 'grid',
            gap: 2,
            alignItems: 'start',
            gridTemplateColumns: 'minmax(0, 1fr)',
            '@container (min-width: 580px)': { gridTemplateColumns: '216px minmax(0, 1fr)' },
          }}
        >
          <Box
            role="group"
            aria-label={t('accessories.selectionAria')}
            sx={{
              '@container (min-width: 580px)': { position: 'sticky', top: 0 },
              border: 1,
              borderColor: 'divider',
              bgcolor: 'background.paper',
              display: 'grid',
              gridTemplateColumns: 'repeat(auto-fit, minmax(min(100%, 176px), 1fr))',
            }}
          >
            {available.map((item) => {
              const Icon = accessoryIcons[item];
              const name = accessoryDisplayName(item, t);
              const enabled = isEnabled(item);
              const isSelected = item === selected;
              const switchDisabled = readOnly || (!enabled && !canEnable(item));
              return (
                <Stack
                  key={item}
                  direction="row"
                  sx={{
                    alignItems: 'center',
                    pr: 1,
                    bgcolor: isSelected ? 'var(--wb-selection)' : undefined,
                    borderLeft: 2,
                    borderColor: isSelected ? 'var(--wb-accent)' : 'transparent',
                  }}
                >
                  <ListItemButton
                    id={`accessory-${item}`}
                    onClick={() => onSelect(item)}
                    aria-pressed={isSelected}
                    sx={{ minWidth: 0, gap: 0.75, px: 0.75, py: 'var(--wb-form-gap)' }}
                  >
                    <Icon
                      size={16}
                      style={{ flexShrink: 0 }}
                      color={isSelected ? 'var(--wb-accent)' : 'var(--wb-muted)'}
                    />
                    <Stack sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
                      <Typography variant="body1">{name}</Typography>
                      <Typography variant="caption" color="text.secondary" className="tabular-nums">
                        {accessorySummary(item, accessories, {
                          temperature,
                          fluidicCapability,
                          offLabel: t('accessories.off'),
                        })}
                      </Typography>
                    </Stack>
                  </ListItemButton>
                  <Switch
                    size="small"
                    checked={enabled}
                    disabled={switchDisabled}
                    slotProps={{ input: { 'aria-label': t('accessories.enableAria', { name }) } }}
                    onChange={(_, checked) => toggleItem(item, checked)}
                  />
                </Stack>
              );
            })}
          </Box>

          {selected && (
            <Stack key={selected} sx={{ gap: 'var(--wb-field-gap)', minWidth: 0 }}>
              <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 1 }}>
                <Typography variant="h3">{activeHeading}</Typography>
                {!activeEnabled && !readOnly && canEnable(selected) && (
                  <Button variant="outlined" onClick={() => toggleItem(selected, true)}>
                    {t('accessories.enableButton', { name: activeName })}
                  </Button>
                )}
              </Stack>

              {temperature?.controllerKind === 'PTCK' &&
                peltier?.enabled &&
                (selected === 'cellChanger' || selected === 'peltier') && (
                  <Typography variant="body2" color="text.secondary">
                    {t('accessories.ptckHint')}
                  </Typography>
                )}

              {selected === 'cellChanger' && (
                <MethodAccessoriesSection
                  accessories={accessories}
                  counts={cellCounts}
                  readOnly={readOnly}
                  fieldErrors={fieldErrors}
                  focusRef={focusRef}
                  onChange={onCellChangerChange}
                />
              )}

              {selected === 'autoSampler' && (
                <MethodAutoSamplerSection
                  capability={samplerCapability}
                  value={autoSampler}
                  raw={samplerDraftInputs}
                  exact={autoSamplerDecimalText}
                  readOnly={readOnly}
                  conflict={cellChanger?.enabled === true || (peltier?.enabled === true && peltier.kind === 'PTCK')}
                  fieldErrors={fieldErrors}
                  focusRef={focusRef}
                  onChange={onAutoSamplerChange}
                />
              )}

              {selected === 'peltier' && temperature && (
                <MethodPeltierSection
                  capability={temperature}
                  value={peltier}
                  raw={temperatureDraftInputs}
                  exact={temperatureDecimalInputs}
                  readOnly={readOnly}
                  conflictsWithHolder={autoSampler?.enabled === true}
                  fieldErrors={fieldErrors}
                  focusRef={focusRef}
                  onChange={onPeltierChange}
                />
              )}

              {(selected === 'sipper' || selected === 'stirrer') && (
                <MethodFluidicsSection
                  capability={fluidicCapability}
                  sipper={sipper}
                  stirrer={stirrer}
                  raw={sipperDrafts}
                  exact={sipperDecimalText}
                  readOnly={readOnly}
                  mode={selected}
                  fieldErrors={fieldErrors}
                  focusRef={focusRef}
                  onSipperChange={onSipperChange}
                  onStirrerChange={onStirrerChange}
                />
              )}
            </Stack>
          )}
        </Box>
      )}
    </Stack>
  );
}
