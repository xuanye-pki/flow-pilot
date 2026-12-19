import { useId, useLayoutEffect, useRef, useState } from 'react';
import {
  Alert, Box, Button, Checkbox, Dialog, DialogActions, DialogTitle, FormControlLabel,
  MenuItem, Stack, TextField, Typography,
} from '@mui/material';
import { Group, Panel, Separator } from 'react-resizable-panels';
import { MethodSampleGrid } from './MethodSampleGrid';
import { samplePasteColumns, type PasteColumn } from './methodSamplePaste';
import { isQuant, type SampleTemplate } from './methodSampleTemplate';
import type { SamplerLayout } from './methodAutoSampler';
import { configurableSampleColumn, projectSampleColumns, requiredDisplayColumn,
  type SampleColumnDisplay, type SampleTableDisplay } from './sampleTableDisplay';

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

function isPending(initial: DraftColumn[], draft: DraftColumn[]) {
  return JSON.stringify(initial.map(preference)) !== JSON.stringify(draft.map(preference)) || draft.some(invalidDigits);
}

interface Props {
  active: boolean;
  stale: boolean;
  notice?: string;
  methodName: string;
  methodType: string;
  template: SampleTemplate;
  sipper?: boolean;
  autoSampler?: SamplerLayout;
  targetTemperature?: number | null;
  cellSlots?: readonly number[];
  onDirty: (dirty: boolean) => void;
  onApply: (value: SampleTableDisplay) => void;
  onClose: () => void;
}

export function MethodSampleDisplayWorkspace({
  active, stale, notice, methodName, methodType, template, sipper, autoSampler, targetTemperature, cellSlots,
  onDirty, onApply, onClose,
}: Props) {
  const quantified = isQuant(methodType);
  const factorVisible = !quantified && methodType !== 'TimeDrive';
  const columns = samplePasteColumns(template, quantified, factorVisible, cellSlots, targetTemperature, autoSampler, sipper);
  const [initial] = useState(() => initialize(columns, template.display));
  const [draft, setDraft] = useState(initial);
  const [selected, setSelected] = useState(initial[0]?.columnId ?? '');
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const current = draft.find((item) => item.columnId === selected);
  const definition = columns.find((item) => item.id === selected);
  const definitions = new Map(columns.map((item) => [item.id, item]));
  const display: SampleTableDisplay = { columns: draft.map(preference) };
  const dirty = isPending(initial, draft);
  const invalid = draft.find(invalidDigits);
  const slot = current ? draft.indexOf(current) : -1;
  const titleId = useId();
  const discardTitleId = useId();
  const titleRef = useRef<HTMLElement>(null);
  const digitsRef = useRef<HTMLInputElement>(null);
  const focusDigits = useRef(false);

  useLayoutEffect(() => {
    if (active) titleRef.current?.focus();
  }, [active]);
  useLayoutEffect(() => {
    if (focusDigits.current) {
      focusDigits.current = false;
      digitsRef.current?.focus();
    }
  }, [selected]);

  function stage(next: DraftColumn[]) {
    onDirty(isPending(initial, next));
    setDraft(next);
  }
  function change(update: Partial<DraftColumn>) {
    stage(draft.map((item) => item.columnId === selected ? { ...item, ...update } : item));
  }
  function move(direction: -1 | 1) {
    if (!current || slot + direction < 0 || slot + direction >= draft.length) return;
    const next = [...draft];
    [next[slot], next[slot + direction]] = [next[slot + direction]!, current];
    stage(next);
  }
  function close() {
    if (dirty) setConfirmDiscard(true);
    else onClose();
  }

  return <Box className="wb-workspace" sx={{ height: '100%' }} data-document-shortcuts="local" aria-labelledby={titleId}>
    <header className="wb-workspace-heading">
      <div>
        <Box component="h1" id={titleId} tabIndex={-1} ref={titleRef} sx={{ outline: 'none' }}>Format Table · 样品表</Box>
        <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{methodName}</Typography>
      </div>
      <div className="wb-command-bar">
        <Button variant="outlined" onClick={close}>取消</Button>
        <Button variant="contained" disabled={!dirty || !!invalid || stale} onClick={() => onApply(display)}>应用格式</Button>
      </div>
    </header>
    <Stack spacing={0.75} sx={{ px: 'var(--wb-inset)', py: 1, borderBottom: '1px solid var(--wb-rule)' }}>
      <Typography variant="body2" color="text.secondary">
        {template.rows.length} 行 · 这里仅更改显示，原始、计算和导出值不变。应用后需保存草稿。
      </Typography>
      {stale && <Alert severity="warning">当前样品模板已变化。请取消并重新打开格式设置。</Alert>}
      {notice && <Alert severity="info">{notice}</Alert>}
      {invalid && <Alert severity="error" action={<Button size="small" color="inherit" onClick={() => {
        if (selected === invalid.columnId) digitsRef.current?.focus();
        else { focusDigits.current = true; setSelected(invalid.columnId); }
      }}>定位位数</Button>}>
        {definitions.get(invalid.columnId)?.title ?? '列'}的位数设置无效。
      </Alert>}
    </Stack>
    <Box sx={{ flex: 1, minHeight: 0 }}>
      <Group orientation="horizontal">
        <Panel minSize="35%">
          <Box sx={{ height: '100%', minHeight: 0, p: 'var(--wb-inset)' }}>
            <MethodSampleGrid template={{ ...template, display }} quantified={quantified} factorVisible={factorVisible}
              autoSampler={autoSampler} targetTemperature={targetTemperature} cellSlots={cellSlots} sipper={sipper}
              fieldErrors={{}} previewSelectedColumn={selected}
              onInspectColumn={(id) => { if (draft.some((item) => item.columnId === id)) setSelected(id); }} />
          </Box>
        </Panel>
        <Separator className="wb-splitter" aria-label="调整表格预览和列设置宽度" />
        <Panel defaultSize="320px" minSize="240px" maxSize="480px">
          <Stack spacing={1.25} component="aside" aria-label="列显示设置"
            sx={{ p: 'var(--wb-inset)', height: '100%', overflow: 'auto', bgcolor: 'var(--wb-subtle)' }}>
            <Typography variant="h2">列显示设置</Typography>
            <TextField select label="列" size="small" value={selected} disabled={stale}
              onChange={(event) => setSelected(event.target.value)}>
              {draft.map((item) => <MenuItem value={item.columnId} key={item.columnId}>
                {definitions.get(item.columnId)?.title ?? item.columnId}{item.hidden ? '（已隐藏）' : ''}
              </MenuItem>)}
            </TextField>
            {current && definition && <>
              <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                <FormControlLabel control={<Checkbox checked={!current.hidden} disabled={stale || requiredDisplayColumn(definition)}
                  onChange={(_, visible) => change({ hidden: !visible })} />} label="显示此列" />
                <Typography variant="caption" color="text.secondary">{slot + 1} / {draft.length}</Typography>
              </Stack>
              <Stack direction="row" spacing={1}>
                <Button variant="outlined" size="small" disabled={stale || slot < 1} onClick={() => move(-1)}>上移列</Button>
                <Button variant="outlined" size="small" disabled={stale || slot >= draft.length - 1} onClick={() => move(1)}>下移列</Button>
              </Stack>
              {definition.numeric && <>
                <TextField select label="数字格式" size="small" value={current.mode} disabled={stale}
                  onChange={(event) => change({ mode: event.target.value as PrecisionMode, digits: '3' })}>
                  <MenuItem value="Automatic">自动（原样）</MenuItem>
                  <MenuItem value="DecimalPlaces">小数位数</MenuItem>
                  <MenuItem value="SignificantFigures">有效数字</MenuItem>
                </TextField>
                {current.mode !== 'Automatic' && <TextField size="small" inputRef={digitsRef}
                  label={current.mode === 'DecimalPlaces' ? '小数位数' : '有效数字'} value={current.digits} disabled={stale}
                  onChange={(event) => change({ digits: event.target.value })} error={invalidDigits(current)}
                  helperText={current.mode === 'DecimalPlaces' ? '允许 0–9' : '允许 1–9'}
                  slotProps={{ htmlInput: { inputMode: 'numeric' } }} />}
              </>}
            </>}
          </Stack>
        </Panel>
      </Group>
    </Box>
    <Dialog open={active && confirmDiscard} onClose={() => setConfirmDiscard(false)} aria-labelledby={discardTitleId}>
      <DialogTitle id={discardTitleId}>放弃未应用的表格格式？</DialogTitle>
      <DialogActions>
        <Button onClick={() => setConfirmDiscard(false)}>继续编辑</Button>
        <Button variant="outlined" color="error" onClick={onClose}>放弃格式更改</Button>
      </DialogActions>
    </Dialog>
  </Box>;
}
