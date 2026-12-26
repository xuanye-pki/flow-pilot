import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import ToggleButton from '@mui/material/ToggleButton';
import Typography from '@mui/material/Typography';
import { useTranslation } from 'react-i18next';
import {
  FormCardGrid,
  FormInput,
  FormSectionCard,
  FormSegmented,
  FormSelect,
} from '../../../shared/ui/form';
import {
  CELL_CHANGER_PATH,
  defaultCellChanger,
  physicalSlots,
  type LinearCellChanger,
  type MethodAccessories,
} from '../domain/methodAccessories';

type ChangerField = 'enabled' | 'slotCount' | 'enabledSlots' | 'autozeroEveryCell' | 'autozeroCell' | 'description';

interface Props {
  accessories?: MethodAccessories | null;
  counts: readonly number[];
  readOnly?: boolean;
  fieldErrors: Record<string, string>;
  focusRef: (anchor: string) => (node: HTMLElement | null) => void;
  onChange: (changer: LinearCellChanger) => void;
}

export function MethodAccessoriesSection({
  accessories,
  counts,
  readOnly = false,
  fieldErrors,
  focusRef,
  onChange,
}: Props) {
  const { t } = useTranslation('methods');
  const changer = accessories?.linearCellChanger ?? defaultCellChanger(counts);
  const count = changer.slotCount;
  const enabled = changer.enabled;
  const disabled = readOnly || !enabled;
  const slots = counts.includes(count) ? physicalSlots(count) : [];
  const selected = changer.enabledSlots ?? [];
  const conflicting = accessories?.legacyAutoSampler?.enabled === true;
  const unavailable = !counts.length;
  const error = (field: ChangerField) => fieldErrors[`${CELL_CHANGER_PATH}.${field}`];
  const ref = (field: ChangerField) => focusRef(`${CELL_CHANGER_PATH}.${field}`);
  const patch = (fields: Partial<LinearCellChanger>) => onChange({ ...changer, ...fields });

  function setCount(value: number) {
    patch({
      slotCount: value,
      enabledSlots: physicalSlots(value),
      autozeroCell: changer.autozeroCell != null && changer.autozeroCell <= value && changer.autozeroCell >= 1
        ? changer.autozeroCell
        : 1,
    });
  }

  return (
    <Stack spacing={1.5}>
      {unavailable && <Alert severity="info">{t('accessories.unavailable')}</Alert>}
      {(conflicting || error('enabled')) && (
        <Alert severity={error('enabled') ? 'error' : 'info'}>
          {error('enabled') ?? t('accessories.conflictWithSampler')}
        </Alert>
      )}
      {enabled && <Alert severity="info">{t('accessories.offlineNotice')}</Alert>}

      <FormInput
        label={t('accessories.description')}
        value={changer.description ?? ''}
        disabled={readOnly || (!enabled && !error('description'))}
        error={error('description')}
        inputRef={ref('description')}
        maxLength={1000}
        onChange={(event) => patch({ description: event.target.value || null })}
      />

      <FormCardGrid minTwoColWidth={700} sx={{ alignItems: 'start' }}>
        <FormSectionCard title={t('accessories.cellChanger.cardConfig')}>
          <FormSelect<number>
            label={t('accessories.cellChanger.model')}
            value={count}
            disabled={disabled || counts.length < 2}
            inputRef={ref('slotCount')}
            error={enabled ? error('slotCount') : undefined}
            options={counts.map((value) => ({ value, label: `${value}+1` }))}
            onChange={setCount}
          />
          <FormSegmented<'every' | 'fixed'>
            label={t('accessories.cellChanger.autozero')}
            disabled={disabled}
            inputRef={ref('autozeroEveryCell')}
            value={changer.autozeroEveryCell ? 'every' : 'fixed'}
            options={[
              { value: 'every', label: t('accessories.cellChanger.everyCell') },
              { value: 'fixed', label: t('accessories.cellChanger.fixedCell') },
            ]}
            onChange={(value) =>
              patch({
                autozeroEveryCell: value === 'every',
                ...(value === 'fixed' && !slots.includes(changer.autozeroCell ?? 0)
                  ? { autozeroCell: slots[0] ?? null }
                  : {}),
              })
            }
          />
          {!changer.autozeroEveryCell && (
            <FormSelect<string>
              label={t('accessories.cellChanger.autozeroCell')}
              disabled={disabled}
              inputRef={ref('autozeroCell')}
              value={String(changer.autozeroCell ?? '')}
              error={enabled ? error('autozeroCell') : undefined}
              options={slots.map((slot) => ({ value: String(slot), label: String(slot) }))}
              onChange={(value) => patch({ autozeroCell: Number(value) })}
            />
          )}
        </FormSectionCard>

        <FormSectionCard
          title={t('accessories.cellChanger.cardPositions')}
          meta={t('accessories.cellChanger.activeCount', { active: selected.length, total: count })}
        >
          <Box
            role="group"
            aria-label={t('accessories.cellChanger.cardPositions')}
            sx={{ display: 'grid', gridTemplateColumns: 'repeat(4, minmax(0, 1fr))', gap: 1 }}
          >
            {slots.map((slot, index) => {
              const active = selected.includes(slot);
              const zero = !changer.autozeroEveryCell && changer.autozeroCell === slot;
              return (
                <ToggleButton
                  key={slot}
                  value={slot}
                  selected={active}
                  size="small"
                  aria-label={zero ? t('accessories.slotLabelAutozero', { slot }) : t('accessories.slotLabel', { slot })}
                  ref={index === 0 ? ref('enabledSlots') : undefined}
                  disabled={disabled || (active && selected.length === 1)}
                  onChange={() =>
                    patch({
                      enabledSlots: active
                        ? selected.filter((n) => n !== slot)
                        : [...selected, slot].sort((a, b) => a - b),
                    })
                  }
                  sx={{ px: 0, minWidth: 0, gap: 0.5 }}
                >
                  {slot}
                  {zero && (
                    <Typography component="span" variant="caption">
                      AZ
                    </Typography>
                  )}
                </ToggleButton>
              );
            })}
          </Box>
          {enabled && error('enabledSlots') && (
            <Typography color="error" variant="caption">
              {error('enabledSlots')}
            </Typography>
          )}
          <Button
            sx={{ alignSelf: 'end' }}
            disabled={disabled || selected.length === count}
            onClick={() => patch({ enabledSlots: slots })}
          >
            {t('accessories.cellChanger.enableAll')}
          </Button>
        </FormSectionCard>
      </FormCardGrid>
    </Stack>
  );
}
