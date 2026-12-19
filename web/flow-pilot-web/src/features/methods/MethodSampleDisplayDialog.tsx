import { useState } from 'react';
import {
  Alert, Box, Button, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle, FormControlLabel,
  MenuItem, Stack, Table, TableBody, TableCell, TableContainer, TableHead, TableRow, TextField, Typography,
} from '@mui/material';
import type { PasteColumn } from './methodSamplePaste';
import type { SampleRow } from './methodSampleTemplate';
import {
  configurableSampleColumn, displaySampleNumber, projectSampleColumns, requiredDisplayColumn,
  type SampleColumnDisplay, type SampleTableDisplay,
} from './sampleTableDisplay';

type PrecisionMode = 'Automatic' | 'DecimalPlaces' | 'SignificantFigures';
type DraftColumn = { columnId: string; hidden: boolean; mode: PrecisionMode; digits: string };

function initialize(columns: readonly PasteColumn[], value?: SampleTableDisplay | null): DraftColumn[] {
  const byId = new Map(value?.columns.map((item) => [item.columnId, item]));
  return projectSampleColumns(columns, value, true).filter(configurableSampleColumn).map((column) => {
    const pref = byId.get(column.id);
    const mode = pref?.precisionMode === 'DecimalPlaces' || pref?.precisionMode === 'SignificantFigures' ? pref.precisionMode : 'Automatic';
    return { columnId: column.id, hidden: pref?.hidden ?? false, mode, digits: pref?.digits?.toString() ?? '3' };
  });
}

function invalidDigits(item: DraftColumn) {
  return item.mode !== 'Automatic' && (!/^[0-9]$/u.test(item.digits) || (item.mode === 'SignificantFigures' && item.digits === '0'));
}

function preference(column: DraftColumn): SampleColumnDisplay {
  return {
    columnId: column.columnId,
    ...(column.hidden ? { hidden: true } : {}),
    ...(column.mode === 'Automatic' || invalidDigits(column) ? {} : { precisionMode: column.mode, digits: Number(column.digits) }),
  };
}

interface Props {
  active: boolean;
  stale: boolean;
  columns: PasteColumn[];
  rows: readonly SampleRow[];
  rawValue: (row: SampleRow, column: PasteColumn) => string;
  value?: SampleTableDisplay | null;
  onApply: (value: SampleTableDisplay) => void;
  onClose: () => void;
}

export function MethodSampleDisplayDialog({ active, stale, columns, rows, rawValue, value, onApply, onClose }: Props) {
  const [initial] = useState(() => initialize(columns, value));
  const [draft, setDraft] = useState(initial);
  const [selected, setSelected] = useState(initial[0]?.columnId ?? '');
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const current = draft.find((item) => item.columnId === selected);
  const definition = columns.find((item) => item.id === selected);
  const definitions = new Map(columns.map((item) => [item.id, item]));
  const display: SampleTableDisplay = { columns: draft.map(preference) };
  const byId = new Map(display.columns.map((item) => [item.columnId, item]));
  const dirty = JSON.stringify(initial.map(preference)) !== JSON.stringify(display.columns) ||
    draft.some((item) => invalidDigits(item));
  const preview = projectSampleColumns(columns, display);
  const invalid = draft.some(invalidDigits);
  const slot = current ? draft.indexOf(current) : -1;

  function change(update: Partial<DraftColumn>) {
    setDraft((items) => items.map((item) => item.columnId === selected ? { ...item, ...update } : item));
  }
  function move(direction: -1 | 1) {
    if (!current || slot + direction < 0 || slot + direction >= draft.length) return;
    const next = [...draft];
    [next[slot], next[slot + direction]] = [next[slot + direction]!, current];
    setDraft(next);
  }
  function close() {
    if (dirty) setConfirmDiscard(true);
    else onClose();
  }

  return <Dialog open={active} onClose={close} fullWidth maxWidth="lg" aria-labelledby="sample-format-title">
    <DialogTitle id="sample-format-title">Format Table · 样品表</DialogTitle>
    <DialogContent dividers>
      <Stack spacing={1.5}>
        <Typography variant="body2" color="text.secondary">
          调整可见列、顺序和显示位数。应用后仍需保存草稿；录入值、处理数据与导出值不变。
        </Typography>
        {stale && <Alert severity="warning">当前样品模板已在其他操作中变化。请取消并重新打开格式设置。</Alert>}
        {confirmDiscard && <Alert severity="warning">放弃未应用的表格格式？</Alert>}
        <Box sx={{ display: 'grid', gridTemplateColumns: { xs: 'minmax(0,1fr)', md: 'minmax(0,1fr) 286px' }, gap: 2, opacity: stale ? 0.65 : 1 }}>
          <TableContainer sx={{ border: '1px solid var(--wb-rule)', maxHeight: 'min(52vh, 420px)' }}>
            <Table size="small" stickyHeader aria-label="样品表显示预览" sx={{ '& td, & th': { whiteSpace: 'nowrap' } }}>
              <TableHead>
                <TableRow>{preview.map((column) => <TableCell key={column.id}>
                  {column.title}{column.unit ? ` (${column.unit})` : ''}
                </TableCell>)}</TableRow>
              </TableHead>
              <TableBody>
                {rows.slice(0, 12).map((row) => <TableRow key={row.id}>
                  {preview.map((column) => {
                    const raw = rawValue(row, column);
                    return <TableCell key={column.id} align={column.numeric ? 'right' : 'left'}>
                      {(column.numeric ? displaySampleNumber(raw, byId.get(column.id)) : raw) || '—'}
                    </TableCell>;
                  })}
                </TableRow>)}
                {!rows.length && <TableRow><TableCell colSpan={preview.length}>暂无默认样品行。</TableCell></TableRow>}
                {rows.length > 12 && <TableRow><TableCell colSpan={preview.length}>预览前 12 行，共 {rows.length} 行。</TableCell></TableRow>}
              </TableBody>
            </Table>
          </TableContainer>
          <Stack spacing={1.25} component="aside" aria-label="列显示设置">
            <TextField select label="列" size="small" value={selected} disabled={stale || confirmDiscard}
              onChange={(event) => setSelected(event.target.value)}>
              {draft.map((item) => <MenuItem value={item.columnId} key={item.columnId}>
                {definitions.get(item.columnId)?.title ?? item.columnId}{item.hidden ? '（已隐藏）' : ''}
              </MenuItem>)}
            </TextField>
            {current && definition && <>
              <FormControlLabel control={<Checkbox checked={!current.hidden}
                disabled={stale || confirmDiscard || requiredDisplayColumn(definition)}
                onChange={(_, visible) => change({ hidden: !visible })} />} label="显示此列" />
              <Stack direction="row" spacing={1}>
                <Button variant="outlined" size="small" disabled={stale || confirmDiscard || slot < 1} onClick={() => move(-1)}>上移列</Button>
                <Button variant="outlined" size="small" disabled={stale || confirmDiscard || slot >= draft.length - 1} onClick={() => move(1)}>下移列</Button>
              </Stack>
              {definition.numeric && <>
                <TextField select label="数字格式" size="small" value={current.mode} disabled={stale || confirmDiscard}
                  onChange={(event) => change({ mode: event.target.value as PrecisionMode, digits: '3' })}>
                  <MenuItem value="Automatic">自动（原样）</MenuItem>
                  <MenuItem value="DecimalPlaces">小数位数</MenuItem>
                  <MenuItem value="SignificantFigures">有效数字</MenuItem>
                </TextField>
                {current.mode !== 'Automatic' && <TextField size="small"
                  label={current.mode === 'DecimalPlaces' ? '小数位数' : '有效数字'} value={current.digits} disabled={stale || confirmDiscard}
                  onChange={(event) => change({ digits: event.target.value })} error={invalidDigits(current)}
                  helperText={current.mode === 'DecimalPlaces' ? '允许 0–9' : '允许 1–9'}
                  slotProps={{ htmlInput: { inputMode: 'numeric' } }} />}
              </>}
            </>}
            {invalid && !current?.digits && <Typography color="error" variant="body2">请填写有效位数。</Typography>}
            {invalid && current && !invalidDigits(current) && <Typography color="error" variant="body2">
              {definitions.get(draft.find(invalidDigits)!.columnId)?.title}的位数设置无效。
            </Typography>}
          </Stack>
        </Box>
      </Stack>
    </DialogContent>
    <DialogActions>
      {confirmDiscard ? <>
        <Button onClick={() => setConfirmDiscard(false)}>继续编辑</Button>
        <Button variant="outlined" color="error" onClick={onClose}>放弃格式更改</Button>
      </> : <>
        <Button onClick={close}>取消</Button>
        <Button variant="contained" disabled={!dirty || invalid || stale} onClick={() => onApply(display)}>应用格式</Button>
      </>}
    </DialogActions>
  </Dialog>;
}
