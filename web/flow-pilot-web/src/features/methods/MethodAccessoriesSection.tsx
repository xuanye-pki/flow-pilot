import { useTranslation } from 'react-i18next';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import TextField from '@mui/material/TextField';
import ToggleButton from '@mui/material/ToggleButton';
import ToggleButtonGroup from '@mui/material/ToggleButtonGroup';
import Typography from '@mui/material/Typography';
import { FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { formControlSx } from '../../shared/ui/forms/formStyles';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import { CELL_CHANGER_PATH, defaultCellChanger, physicalSlots, type LinearCellChanger, type MethodAccessories } from './methodAccessories';

type ChangerField = 'enabled' | 'slotCount' | 'enabledSlots' | 'autozeroEveryCell' | 'autozeroCell' | 'description';

interface Props {
  accessories?: MethodAccessories | null;
  counts: readonly number[];
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onChange: (changer: LinearCellChanger) => void;
}

export function MethodAccessoriesSection({ accessories, counts, fieldErrors, focusRef, onChange }: Props) {
  const { t } = useTranslation('methods');
  const changer = accessories?.linearCellChanger ?? defaultCellChanger(counts);
  const count = changer.slotCount;
  const enabled = changer.enabled;
  const slots = counts.includes(count) ? physicalSlots(count) : [];
  const selected = changer.enabledSlots ?? [];
  const conflicting = accessories?.legacyAutoSampler?.enabled === true;
  const unavailable = !counts.length;
  const error = (field: ChangerField) => fieldErrors[`${CELL_CHANGER_PATH}.${field}`];
  const ref = (field: ChangerField) => focusRef(`${CELL_CHANGER_PATH}.${field}`);
  const patch = (fields: Partial<LinearCellChanger>) => onChange({ ...changer, ...fields });
  const options = slots.map((slot) => ({ value: String(slot), label: String(slot) }));
  const countOptions = counts.map((value) => ({ value: String(value), label: `${value}+1` }));

  function toggle(checked: boolean) {
    if (!checked) return patch({ enabled: false });
    if (!slots.length) {
      return patch({ ...defaultCellChanger(counts), description: changer.description, enabled: true });
    }
    patch({
      enabled: true,
      enabledSlots: selected.length && new Set(selected).size === selected.length && selected.every((slot) => slots.includes(slot))
        ? selected : slots,
    });
  }

  function setCount(value: number) {
    patch({
      slotCount: value,
      enabledSlots: physicalSlots(value),
      autozeroCell: changer.autozeroCell != null && changer.autozeroCell <= value && changer.autozeroCell >= 1
        ? changer.autozeroCell : 1,
    });
  }

  return <FormSection title={t('accessories.title')}>
    <Stack spacing={2}>
      <Box sx={{ border: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)', px: 1.5 }}>
        <FormControlLabel label={t('accessories.enableCellChanger')}
          control={<Switch checked={enabled} disabled={!enabled && (conflicting || unavailable)}
            slotProps={{ input: { ref: ref('enabled') } }}
            onChange={(_, checked) => toggle(checked)} />} />
      </Box>
      {unavailable && <Alert severity="info">{t('accessories.unavailable')}</Alert>}
      {(conflicting || error('enabled')) && <Alert severity={error('enabled') ? 'error' : 'info'}>
        {error('enabled') ?? t('accessories.conflictWithSampler')}
      </Alert>}
      {enabled && <Alert severity="info">{t('accessories.offlineNotice')}</Alert>}
      <TextField label={t('accessories.description')} size="small" value={changer.description ?? ''} disabled={!enabled && !error('description')}
        error={!!error('description')} helperText={error('description')} slotProps={{ htmlInput: { maxLength: 1000 } }}
        inputRef={ref('description')} onChange={(event) => patch({ description: event.target.value || null })}
        sx={formControlSx} />
      <FormGrid>
        <Stack spacing={1.25}>
          <Typography variant="h3">{t('accessories.configurationTitle')}</Typography>
          <SearchSelect label={t('accessories.slotModel')} value={String(count)} clearable={false}
            disabled={!enabled || counts.length < 2} inputRef={ref('slotCount')}
            error={enabled && !!error('slotCount')} helperText={enabled ? error('slotCount') : undefined}
            options={countOptions} onChange={(value) => { if (value !== null) setCount(Number(value)); }} />
          <Stack spacing={0.5}>
            <Typography variant="caption" color="text.secondary">{t('accessories.autozero')}</Typography>
            <ToggleButtonGroup aria-label={t('accessories.autozero')} exclusive size="small" fullWidth
              value={changer.autozeroEveryCell ? 'every' : 'fixed'} disabled={!enabled}
              onChange={(_, value: 'every' | 'fixed' | null) => { if (value) patch({
                autozeroEveryCell: value === 'every',
                ...(value === 'fixed' && !slots.includes(changer.autozeroCell ?? 0)
                  ? { autozeroCell: slots[0] ?? null } : {}),
              }); }}>
              <ToggleButton value="every" color="primary" ref={ref('autozeroEveryCell')}>{t('accessories.everyCell')}</ToggleButton>
              <ToggleButton value="fixed" color="primary">{t('accessories.fixedCell')}</ToggleButton>
            </ToggleButtonGroup>
          </Stack>
          {!changer.autozeroEveryCell && <SearchSelect label={t('accessories.autozeroCell')} value={String(changer.autozeroCell ?? '')}
            clearable={false} disabled={!enabled} inputRef={ref('autozeroCell')}
            error={enabled && !!error('autozeroCell')} helperText={enabled ? error('autozeroCell') : undefined}
            options={options} onChange={(value) => { if (value !== null) patch({ autozeroCell: Number(value) }); }} />}
        </Stack>
        <Stack spacing={1.25}>
          <Typography variant="h3">{t('accessories.enabledSlots')} <Typography component="span" variant="caption" color="text.secondary">
            {selected.length} / {count}
          </Typography></Typography>
          <Box role="group" aria-label={t('accessories.enabledSlots')} sx={{ display: 'grid', gridTemplateColumns: 'repeat(4, minmax(0,1fr))', gap: 1 }}>
            {slots.map((slot, index) => {
              const active = selected.includes(slot);
              const zero = !changer.autozeroEveryCell && changer.autozeroCell === slot;
              return <ToggleButton key={slot} value={slot} size="small" selected={active}
                aria-label={zero ? t('accessories.slotLabelAutozero', { slot }) : t('accessories.slotLabel', { slot })}
                ref={index === 0 ? ref('enabledSlots') : undefined} disabled={!enabled || (active && selected.length === 1)}
                onChange={() => patch({ enabledSlots: active ? selected.filter((n) => n !== slot) : [...selected, slot].sort((a, b) => a - b) })}
                sx={{ px: 0, minWidth: 0, gap: 0.5,
                  '&.Mui-selected:not(.Mui-disabled)': {
                    color: 'primary.main', bgcolor: 'var(--wb-selection)', borderColor: 'var(--wb-selection-border)',
                  },
                }}>
                {slot}{zero && <Typography component="span" variant="caption">AZ</Typography>}
              </ToggleButton>;
            })}
          </Box>
          {enabled && error('enabledSlots') && <Typography color="error" variant="caption">{error('enabledSlots')}</Typography>}
          <Box><Button size="small" disabled={!enabled || selected.length === count} onClick={() => patch({ enabledSlots: slots })}>
            {t('accessories.enableAllSlots')}
          </Button></Box>
        </Stack>
      </FormGrid>
    </Stack>
  </FormSection>;
}
