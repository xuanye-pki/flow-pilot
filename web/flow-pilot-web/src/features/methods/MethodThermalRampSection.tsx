import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { Box, Button, Stack, Table, TableBody, TableCell, TableHead, TableRow, TextField, Typography } from '@mui/material';
import { FormSection } from '../../shared/ui/forms/FormLayout';
import {
  appendThermalStage, maxThermalStages, readThermalDraft, thermalColumns, thermalCurve, thermalStagePath,
  type ThermalDraftRow, type ThermalField, type ThermalStage,
} from './thermalRamp';

interface Props {
  rows: readonly ThermalDraftRow[];
  storedStages?: readonly ThermalStage[];
  onChange: (rows: readonly ThermalDraftRow[]) => void;
  fieldErrors: Readonly<Record<string, string>>;
  inputRef: (id: string, field: ThermalField) => (input: HTMLInputElement | null) => void;
  addRef: (button: HTMLButtonElement | null) => void;
}

export function MethodThermalRampSection({ rows, storedStages, onChange, fieldErrors, inputRef, addRef }: Props) {
  const { t } = useTranslation('methods');
  const draft = useMemo(() => readThermalDraft(rows), [rows]);
  const points = useMemo(() => draft.issues.length ? [] : thermalCurve(draft.stages), [draft]);
  const localErrorPaths = new Set(draft.issues.map(issue => issue.field));
  const hasIncompleteLegacyRow = storedStages?.some(stage => rows.some(row => row.id === stage.id &&
    thermalColumns.some(({ field }) => stage[field] == null && row[field].trim() === '')));
  return (
    <Stack spacing={2}>
      <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
        <Typography variant="h2">{t('thermalRamp.title')}</Typography>
        <Button ref={addRef} size="small" variant="outlined" disabled={rows.length >= maxThermalStages}
          onClick={() => onChange(appendThermalStage(rows))}>{t('thermalRamp.addStage')}</Button>
      </Stack>
      <FormSection title={t('thermalRamp.tableTitle')}>
        {hasIncompleteLegacyRow && (
          <Typography color="text.secondary" variant="body2">{t('thermalRamp.incompleteLegacy')}</Typography>
        )}
        <Box sx={{ overflowX: 'auto' }}>
          <Table size="small" aria-label={t('thermalRamp.tableTitle')} sx={{ minWidth: 700, '& th, & td': { px: 0.5, whiteSpace: 'nowrap' } }}>
            <TableHead>
              <TableRow>
                <TableCell scope="col">#</TableCell>
                {thermalColumns.map(({ field, label, units }) => (
                  <TableCell key={field} scope="col">{label}{units && <Typography component="div" variant="caption">{units}</Typography>}</TableCell>
                ))}
                <TableCell scope="col">{t('thermalRamp.actionsHeader')}</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {rows.map((row, index) => (
                <TableRow key={row.id}>
                  <TableCell component="th" scope="row">{index + 1}</TableCell>
                  {thermalColumns.map(({ field, label, units }) => {
                    const path = thermalStagePath(index, field);
                    return (
                      <TableCell key={field}>
                        <TextField fullWidth size="small" value={row[field]}
                          inputRef={inputRef(row.id, field)} error={Boolean(fieldErrors[path]) || localErrorPaths.has(path)}
                          slotProps={{ htmlInput: {
                            'aria-label': t('thermalRamp.stageFieldAria', { index: index + 1, label, unit: units ? ` (${units})` : '' }),
                            inputMode: field === 'cycles' ? 'numeric' : 'decimal',
                          } }}
                          onChange={event => onChange(rows.map(candidate => candidate.id === row.id
                            ? { ...candidate, [field]: event.target.value } : candidate))}
                          sx={{ minWidth: 70, '& input': { px: 0.75, fontVariantNumeric: 'tabular-nums' } }} />
                      </TableCell>
                    );
                  })}
                  <TableCell>
                    <Button size="small" color="inherit" disabled={rows.length <= 1}
                      aria-label={t('thermalRamp.deleteStageAria', { index: index + 1 })} onClick={() => onChange(rows.filter(candidate => candidate.id !== row.id))}>{t('common.delete')}</Button>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Box>
      </FormSection>
      <FormSection title={t('thermalRamp.previewTitle')}>
        {points.length ? <ThermalPreview points={points} /> : (
          <Typography color="error" variant="body2">{t('thermalRamp.previewInvalid')}</Typography>
        )}
      </FormSection>
    </Stack>
  );
}

function ThermalPreview({ points }: { points: readonly [number, number][] }) {
  const { t } = useTranslation('methods');
  const total = points.at(-1)![0];
  const temperatures = points.map(([, temperature]) => temperature);
  const min = Math.min(...temperatures);
  const max = Math.max(...temperatures);
  const x = (minutes: number) => 60 + (minutes / (total || 1)) * 600;
  const y = (temperature: number) => 190 - ((temperature - min) / (max - min || 1)) * 144;
  const path = points.map(([minute, temperature], index) => `${index ? 'L' : 'M'}${x(minute).toFixed(3)} ${y(temperature).toFixed(3)}`).join('');
  return (
    <Box component="figure" sx={{ m: 0 }}>
      <Typography component="figcaption" variant="body2" sx={{ fontVariantNumeric: 'tabular-nums' }}>
        {t('thermalRamp.previewCaption', { minutes: total.toFixed(2) })}
      </Typography>
      <Box component="svg" role="img" aria-label={t('thermalRamp.previewAria')} viewBox="0 0 720 230"
        sx={{ width: '100%', display: 'block', color: 'text.secondary', '& text': { fontSize: 12, fill: 'currentColor' } }}>
        <path d="M60 46 V190 H660" fill="none" stroke="var(--wb-rule-strong)" />
        <path d="M60 46 H660 M60 118 H660" fill="none" stroke="var(--wb-rule)" />
        <text x="51" y="50" textAnchor="end">{max}</text>
        <text x="51" y="193" textAnchor="end">{min}</text>
        <text x="60" y="25">{t('thermalRamp.axisTemp')}</text>
        <text x="60" y="209">0</text>
        <text x="660" y="209" textAnchor="end">{total.toFixed(2)}</text>
        <text x="360" y="225" textAnchor="middle">{t('thermalRamp.axisTime')}</text>
        <Box component="path" d={path} fill="none" stroke="currentColor" strokeWidth={2.25} sx={{ color: 'primary.main' }} />
      </Box>
    </Box>
  );
}
