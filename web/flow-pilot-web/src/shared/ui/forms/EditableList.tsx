import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import ArrowDownwardIcon from '@mui/icons-material/ArrowDownward';
import ArrowUpwardIcon from '@mui/icons-material/ArrowUpward';
import DeleteOutlinedIcon from '@mui/icons-material/DeleteOutlined';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import Stack from '@mui/material/Stack';

interface ListEntry { id: string }

export interface EditableListProps<T extends ListEntry> {
  label: string;
  value: readonly T[];
  onChange: (value: T[]) => void;
  createRow: () => T;
  renderRow: (row: T, update: (row: T) => void, state: { index: number; disabled: boolean; readOnly: boolean }) => ReactNode;
  disabled?: boolean;
  readOnly?: boolean;
}

export function EditableList<T extends ListEntry>({
  label, value, onChange, createRow, renderRow, disabled = false, readOnly = false,
}: EditableListProps<T>) {
  const { t } = useTranslation('common');
  function move(index: number, offset: number) {
    const next = [...value];
    [next[index], next[index + offset]] = [next[index + offset], next[index]];
    onChange(next);
  }

  return <Stack spacing={1}>
    <Box component="ol" aria-label={label} sx={{ m: 0, pl: 3, '& > li + li': { mt: 1 } }}>
      {value.map((row, index) => (
        <li key={row.id}>
          <Box sx={{ display: 'flex', gap: 1, flexWrap: 'wrap', alignItems: 'center' }}>
            <Box sx={{ flex: '1 1 12rem', minWidth: 0 }}>{renderRow(row, (updated) => {
              if (disabled || readOnly) return;
              onChange(value.map((entry) => entry.id === row.id ? { ...updated, id: row.id } : entry));
            }, { index, disabled, readOnly })}</Box>
            {readOnly ? null : <Box sx={{ flexShrink: 0 }}>
              <IconButton type="button" aria-label={t('editableList.moveUp', { index: index + 1 })} disabled={disabled || index === 0}
                onClick={() => move(index, -1)}><ArrowUpwardIcon fontSize="small" /></IconButton>
              <IconButton type="button" aria-label={t('editableList.moveDown', { index: index + 1 })} disabled={disabled || index === value.length - 1}
                onClick={() => move(index, 1)}><ArrowDownwardIcon fontSize="small" /></IconButton>
              <IconButton type="button" aria-label={t('editableList.delete', { index: index + 1 })} disabled={disabled}
                onClick={() => onChange(value.filter((entry) => entry.id !== row.id))}><DeleteOutlinedIcon fontSize="small" /></IconButton>
            </Box>}
          </Box>
        </li>
      ))}
    </Box>
    {readOnly ? null : <Button type="button" variant="outlined" disabled={disabled}
      sx={{ alignSelf: 'flex-start' }} onClick={() => {
        const row = createRow();
        if (!value.some((entry) => entry.id === row.id)) onChange([...value, row]);
      }}>{t('editableList.addRow')}</Button>}
  </Stack>;
}
