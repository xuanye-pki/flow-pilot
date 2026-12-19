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

  return <FormSection title="附件">
    <Stack spacing={2}>
      <Box sx={{ border: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)', px: 1.5 }}>
        <FormControlLabel label="启用 Linear Cell Changer"
          control={<Switch checked={enabled} disabled={!enabled && (conflicting || unavailable)}
            slotProps={{ input: { ref: ref('enabled') } }}
            onChange={(_, checked) => toggle(checked)} />} />
      </Box>
      {unavailable && <Alert severity="info">Server 未提供此型号的线性池架能力。</Alert>}
      {(conflicting || error('enabled')) && <Alert severity={error('enabled') ? 'error' : 'info'}>
        {error('enabled') ?? '请先停用 Legacy AutoSampler，两个附件不能同时启用。'}
      </Alert>}
      {enabled && <Alert severity="info">线性池架仅支持配置，暂不能发布执行。</Alert>}
      <TextField label="线性池架说明" size="small" value={changer.description ?? ''} disabled={!enabled && !error('description')}
        error={!!error('description')} helperText={error('description')} slotProps={{ htmlInput: { maxLength: 1000 } }}
        inputRef={ref('description')} onChange={(event) => patch({ description: event.target.value || null })}
        sx={formControlSx} />
      <FormGrid>
        <Stack spacing={1.25}>
          <Typography variant="h3">配置</Typography>
          <SearchSelect label="池架型号" value={String(count)} clearable={false}
            disabled={!enabled || counts.length < 2} inputRef={ref('slotCount')}
            error={enabled && !!error('slotCount')} helperText={enabled ? error('slotCount') : undefined}
            options={countOptions} onChange={(value) => { if (value !== null) setCount(Number(value)); }} />
          <Stack spacing={0.5}>
            <Typography variant="caption" color="text.secondary">Autozero</Typography>
            <ToggleButtonGroup aria-label="Autozero" exclusive size="small" fullWidth
              value={changer.autozeroEveryCell ? 'every' : 'fixed'} disabled={!enabled}
              onChange={(_, value: 'every' | 'fixed' | null) => { if (value) patch({
                autozeroEveryCell: value === 'every',
                ...(value === 'fixed' && !slots.includes(changer.autozeroCell ?? 0)
                  ? { autozeroCell: slots[0] ?? null } : {}),
              }); }}>
              <ToggleButton value="every" color="primary" ref={ref('autozeroEveryCell')}>每个槽位</ToggleButton>
              <ToggleButton value="fixed" color="primary">固定槽位</ToggleButton>
            </ToggleButtonGroup>
          </Stack>
          {!changer.autozeroEveryCell && <SearchSelect label="Autozero 槽位" value={String(changer.autozeroCell ?? '')}
            clearable={false} disabled={!enabled} inputRef={ref('autozeroCell')}
            error={enabled && !!error('autozeroCell')} helperText={enabled ? error('autozeroCell') : undefined}
            options={options} onChange={(value) => { if (value !== null) patch({ autozeroCell: Number(value) }); }} />}
        </Stack>
        <Stack spacing={1.25}>
          <Typography variant="h3">可用样品槽位 <Typography component="span" variant="caption" color="text.secondary">
            {selected.length} / {count}
          </Typography></Typography>
          <Box role="group" aria-label="可用样品槽位" sx={{ display: 'grid', gridTemplateColumns: 'repeat(4, minmax(0,1fr))', gap: 1 }}>
            {slots.map((slot, index) => {
              const active = selected.includes(slot);
              const zero = !changer.autozeroEveryCell && changer.autozeroCell === slot;
              return <ToggleButton key={slot} value={slot} size="small" selected={active}
                aria-label={`槽位 ${slot}${zero ? '，固定 Autozero' : ''}`}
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
            启用所有槽位
          </Button></Box>
        </Stack>
      </FormGrid>
    </Stack>
  </FormSection>;
}
