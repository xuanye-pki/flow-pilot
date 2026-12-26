import { useMemo } from 'react';
import type { EChartsOption } from 'echarts';
import { useTranslation } from 'react-i18next';
import { useTheme } from '@mui/material/styles';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import Typography from '@mui/material/Typography';
import { Copy, Plus, Trash2 } from 'lucide-react';
import { SpectrumChart } from '../../../shared/adapters/charts/SpectrumChart';
import { colors, spacing, typography } from '../../../shared/tokens/designTokens';
import { FormInput, FormSectionCard } from '../../../shared/ui/form';
import {
  appendThermalStage,
  maxThermalStages,
  readThermalDraft,
  thermalColumns,
  thermalCurve,
  thermalStagePath,
  type ThermalDraftRow,
  type ThermalField,
  type ThermalStage,
} from '../domain/thermalRamp';

interface Props {
  rows: readonly ThermalDraftRow[];
  storedStages?: readonly ThermalStage[];
  onChange: (rows: readonly ThermalDraftRow[]) => void;
  fieldErrors: Readonly<Record<string, string>>;
  readOnly?: boolean;
  inputRef: (id: string, field: ThermalField) => (input: HTMLInputElement | null) => void;
  addRef: (button: HTMLButtonElement | null) => void;
}

function advanceRow(event: React.KeyboardEvent, nextId: string) {
  if (event.key !== 'Enter' || event.nativeEvent.isComposing) return;
  event.preventDefault();
  const next = document.getElementById(nextId);
  if (next instanceof HTMLInputElement) {
    next.focus();
    next.select();
  }
}

export function MethodThermalRampSection({
  rows,
  storedStages,
  onChange,
  fieldErrors,
  readOnly = false,
  inputRef,
  addRef,
}: Props) {
  const { t } = useTranslation('methods');
  const draft = useMemo(() => readThermalDraft(rows), [rows]);
  const points = useMemo(() => (draft.issues.length ? [] : thermalCurve(draft.stages)), [draft]);
  const localErrorPaths = new Set(draft.issues.map((issue) => issue.field));
  const hasIncompleteLegacyRow = storedStages?.some((stage) => rows.some((row) => row.id === stage.id &&
    thermalColumns.some(({ field }) => stage[field] == null && row[field].trim() === '')));

  const errorEntries = useMemo(() => {
    const map = new Map<string, string>();
    for (const issue of draft.issues) {
      if (!map.has(issue.field)) map.set(issue.field, issue.message);
    }
    for (const [field, message] of Object.entries(fieldErrors)) {
      if (field.startsWith('configuration.ramp') && !map.has(field)) map.set(field, message);
    }
    return Array.from(map.entries());
  }, [draft.issues, fieldErrors]);

  function duplicateStage(index: number) {
    if (rows.length >= maxThermalStages) return;
    const row = rows[index]!;
    const next = [...rows];
    next.splice(index + 1, 0, {
      ...row,
      id: crypto.randomUUID(),
      savedSeconds: row.savedSeconds ? { ...row.savedSeconds } : undefined,
    });
    onChange(next);
  }

  return (
    <Stack spacing={2}>
      <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
        <Typography variant="h2">{t('curves.ramp.title')}</Typography>
        <Button
          ref={addRef}
          variant="outlined"
          startIcon={<Plus size={14} />}
          disabled={readOnly || rows.length >= maxThermalStages}
          onClick={() => onChange(appendThermalStage(rows))}
        >
          {t('curves.ramp.addRamp')}
        </Button>
      </Stack>

      <FormSectionCard title={t('curves.ramp.programCardTitle')} tooltip={t('curves.ramp.programTooltip')} contentSx={{ overflowX: 'auto' }}>
        {hasIncompleteLegacyRow && (
          <Typography color="text.secondary" variant="body2">{t('thermalRamp.incompleteLegacy')}</Typography>
        )}
        <Table size="small" aria-label={t('curves.ramp.tableAria')} sx={{ '& td, & th': { px: 0.5, textAlign: 'center' } }}>
          <TableHead>
            <TableRow>
              <TableCell>#</TableCell>
              {thermalColumns.map(({ field, label, units }) => (
                <TableCell key={field}>
                  {label}
                  {units && <><br />({units})</>}
                </TableCell>
              ))}
              <TableCell />
            </TableRow>
          </TableHead>
          <TableBody>
            {rows.map((row, index) => (
              <TableRow key={row.id}>
                <TableCell className="tabular-nums">{index + 1}</TableCell>
                {thermalColumns.map(({ field, label, units }) => {
                  const path = thermalStagePath(index, field);
                  return (
                    <TableCell key={field} sx={{ minWidth: 64 }}>
                      <FormInput
                        id={`ramp-cell-${index}-${field}`}
                        ariaLabel={t('thermalRamp.stageFieldAria', { index: index + 1, label, unit: units ? ` (${units})` : '' })}
                        numeric
                        disabled={readOnly}
                        value={row[field]}
                        inputRef={inputRef(row.id, field)}
                        error={Boolean(fieldErrors[path]) || localErrorPaths.has(path)}
                        onKeyDown={(event) => advanceRow(event, `ramp-cell-${index + (event.shiftKey ? -1 : 1)}-${field}`)}
                        onChange={(event) => onChange(rows.map((candidate) => candidate.id === row.id
                          ? { ...candidate, [field]: event.target.value } : candidate))}
                        inputSx={{ '& input': { px: 0.5 } }}
                      />
                    </TableCell>
                  );
                })}
                <TableCell sx={{ whiteSpace: 'nowrap' }}>
                  <IconButton
                    aria-label={t('curves.ramp.duplicateAria', { index: index + 1 })}
                    disabled={readOnly || rows.length >= maxThermalStages}
                    onClick={() => duplicateStage(index)}
                  >
                    <Copy size={16} />
                  </IconButton>
                  <IconButton
                    aria-label={t('curves.ramp.deleteAria', { index: index + 1 })}
                    disabled={readOnly || rows.length <= 1}
                    onClick={() => onChange(rows.filter((candidate) => candidate.id !== row.id))}
                  >
                    <Trash2 size={16} />
                  </IconButton>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </FormSectionCard>

      {errorEntries.map(([field, message]) => (
        <Typography key={field} id={field + '-error'} color="error">
          {message}
        </Typography>
      ))}

      <FormSectionCard
        title={t('curves.ramp.previewTitle')}
        meta={points.length ? `${points.at(-1)![0].toFixed(2)} min` : undefined}
      >
        {points.length ? (
          <ThermalPreviewChart points={points} />
        ) : (
          <Typography color="error">{t('curves.ramp.checkSettings')}</Typography>
        )}
      </FormSectionCard>
    </Stack>
  );
}

function ThermalPreviewChart({ points }: { points: readonly [number, number][] }) {
  const { t } = useTranslation('methods');
  const theme = useTheme();
  const mode = theme.palette.mode === 'dark' ? 'dark' : 'light';
  const option = useMemo<EChartsOption>(() => {
    const palette = colors[mode];
    const primaryCurve = mode === 'dark' ? colors.series.tealDark : colors.series.teal;
    const axisText = {
      color: palette.textSecondary,
      fontFamily: typography.chartLabel.fontFamily,
      fontSize: typography.chartLabel.fontSize,
    };
    const axis = {
      axisLabel: axisText,
      nameTextStyle: axisText,
      axisLine: { lineStyle: { color: palette.borderStrong } },
      splitLine: { lineStyle: { color: palette.border, width: spacing.chart.gridLine } },
      nameLocation: 'middle' as const,
    };
    return {
      animation: false,
      grid: { top: 16, left: 76, right: 26, bottom: 54 },
      tooltip: { trigger: 'item', renderMode: 'richText', backgroundColor: palette.surface, textStyle: axisText },
      xAxis: { ...axis, type: 'value', name: t('thermalRamp.axisTime'), nameGap: 32 },
      yAxis: { ...axis, type: 'value', scale: true, name: t('thermalRamp.axisTemp'), nameGap: 52 },
      series: [{ type: 'line', data: points.map(([x, y]) => [x, y]), showSymbol: true, color: primaryCurve }],
    };
  }, [points, mode, t]);

  return <SpectrumChart option={option} height={300} ariaLabel={t('thermalRamp.previewAria')} />;
}
