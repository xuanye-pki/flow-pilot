import { useId, useLayoutEffect, useRef, useState } from 'react';
import {
  Alert, Box, Button, Checkbox, Chip, Dialog, DialogActions, DialogTitle, FormControlLabel,
  MenuItem, Stack, Tab, Tabs, TextField, Typography,
} from '@mui/material';
import DragIndicatorIcon from '@mui/icons-material/DragIndicator';
import { Group, Panel, Separator } from 'react-resizable-panels';
import { MethodSampleGrid } from './MethodSampleGrid';
import { samplePasteColumns, type PasteColumn } from './methodSamplePaste';
import { dissolvedSolidUnit, isDerivedPreparation, isQuant, samplePreparationLabels, type EffectiveSampleConcentrations, type SamplePreparationMode, type SampleTemplate } from './methodSampleTemplate';
import type { SamplerLayout } from './methodAutoSampler';
import { configurableSampleColumn, displaySampleNumber, projectSampleColumns, requiredDisplayColumn,
  type SampleColumnDisplay, type SampleTableDisplay } from './sampleTableDisplay';

const NUMBER_FORMAT_EXAMPLE = '123.45678';
const COLUMN_DRAG_MIME = 'application/x-flow-pilot-format-column';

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

type Props = {
  active: boolean;
  initialColumnId?: string;
  methodName: string;
  methodType: string;
  template: SampleTemplate;
  sipper?: boolean;
  autoSampler?: SamplerLayout;
  targetTemperature?: number | null;
  cellSlots?: readonly number[];
  preparation?: { concentrationUnit: string; supportsDilution?: boolean; effective?: EffectiveSampleConcentrations };
  onClose: () => void;
} & (
  | { frozenRevision: number; stale?: never; notice?: never; onDirty?: never; onApply?: never }
  | { frozenRevision?: never; stale: boolean; notice?: string;
      onDirty: (dirty: boolean) => void; onApply: (value?: SampleTableDisplay, preparationMode?: SamplePreparationMode) => void }
);

export function MethodSampleDisplayWorkspace({
  active, stale, notice, frozenRevision, methodName, methodType, template, sipper, autoSampler, targetTemperature, cellSlots, preparation, initialColumnId,
  onDirty, onApply, onClose,
}: Props) {
  const readOnly = frozenRevision !== undefined;
  const quantified = isQuant(methodType);
  const factorVisible = !quantified && methodType !== 'TimeDrive';
  const columns = samplePasteColumns(template, quantified, factorVisible, cellSlots, targetTemperature, autoSampler, sipper);
  const [initial] = useState(() => initialize(columns, template.display));
  const [draft, setDraft] = useState(initial);
  const [selected, setSelected] = useState(() => initial.find(({ columnId }) => columnId === initialColumnId)?.columnId
    ?? initial[0]?.columnId ?? '');
  const [pane, setPane] = useState<'settings' | 'columns'>(() =>
    preparation && !initial.some(({ columnId }) => columnId === initialColumnId) ? 'settings' : 'columns');
  const activePane = preparation ? pane : 'columns';
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const draggedColumn = useRef<string>(undefined);
  const [dropColumn, setDropColumn] = useState<string>();
  const current = draft.find((item) => item.columnId === selected);
  const definition = columns.find((item) => item.id === selected);
  const definitions = new Map(columns.map((item) => [item.id, item]));
  const display: SampleTableDisplay = { columns: draft.map(preference) };
  const [initialMode] = useState<SamplePreparationMode>(() => {
    if (template.preparationMode === 'DissolvedSolid' || template.preparationMode === 'DissolvedAndDilution') return template.preparationMode;
    return 'Concentration';
  });
  const [draftMode, setDraftMode] = useState(initialMode);
  const modeChanged = !!preparation && draftMode !== initialMode;
  const unsupportedUnit = preparation?.concentrationUnit !== dissolvedSolidUnit;
  const cannotChoosePreparation = (mode: SamplePreparationMode) =>
    (isDerivedPreparation(mode) && unsupportedUnit) || (mode === 'DissolvedAndDilution' && !preparation?.supportsDilution);
  const formatDirty = isPending(initial, draft);
  const dirty = !readOnly && (formatDirty || modeChanged);
  const invalid = readOnly ? undefined : draft.find(invalidDigits);
  const slot = current ? draft.indexOf(current) : -1;
  // Preserve a legacy order for this edit session. New and already aligned layouts
  // keep the reference's two identity anchors without reordering a saved method.
  const firstMovableSlot = initial[0]?.columnId === 'sampleId' && initial[1]?.columnId === 'type' ? 2 : 0;
  const titleId = useId();
  const discardTitleId = useId();
  const paneId = useId();
  const titleRef = useRef<HTMLElement>(null);
  const digitsRef = useRef<HTMLInputElement>(null);
  const focusDigits = useRef(false);

  useLayoutEffect(() => {
    if (active) titleRef.current?.focus();
  }, [active]);
  useLayoutEffect(() => {
    setDropColumn(undefined);
    // Workbench Activity disconnects effects when hidden, and an interrupted
    // native drag is not guaranteed to dispatch dragend.
    return () => { draggedColumn.current = undefined; };
  }, [active, stale, readOnly]);
  useLayoutEffect(() => {
    if (focusDigits.current && active && activePane === 'columns' && digitsRef.current) {
      focusDigits.current = false;
      digitsRef.current.focus();
    }
  }, [selected, active, activePane]);

  function inspectColumn(id: string) {
    if (preparation) setPane('columns');
    setSelected(id);
  }

  function stage(next: DraftColumn[]) {
    if (!onDirty || stale) return;
    onDirty(isPending(initial, next) || modeChanged);
    setDraft(next);
  }
  function stagePreparation(next: SamplePreparationMode) {
    if (!onDirty || !preparation || stale || cannotChoosePreparation(next)) return;
    onDirty(formatDirty || next !== initialMode);
    setDraftMode(next);
  }
  function change(update: Partial<DraftColumn>) {
    stage(draft.map((item) => item.columnId === selected ? { ...item, ...update } : item));
  }
  function canMove(from: number, to: number) {
    return !readOnly && !stale && from !== to && from >= firstMovableSlot && from < draft.length &&
      to >= firstMovableSlot && to < draft.length;
  }

  function move(from: number, to: number) {
    if (!canMove(from, to)) return;
    const next = [...draft];
    const moved = next.splice(from, 1)[0]!;
    next.splice(to, 0, moved);
    stage(next);
    setSelected(moved.columnId);
  }

  function endColumnDrag() {
    draggedColumn.current = undefined;
    setDropColumn(undefined);
  }
  function close() {
    if (dirty) setConfirmDiscard(true);
    else onClose();
  }

  return <Box className="wb-workspace" sx={{ height: '100%' }} data-document-shortcuts="local" aria-labelledby={titleId}>
    <header className="wb-workspace-heading">
      <div>
        <Box component="h1" id={titleId} tabIndex={-1} ref={titleRef} sx={{ outline: 'none' }}>
          Format Table · 样品表
          {readOnly && <Chip size="small" variant="outlined" label={`V${frozenRevision} · 只读修订`} />}
        </Box>
        <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{methodName}</Typography>
      </div>
      <div className="wb-command-bar">
        <Button variant="outlined" onClick={close}>{readOnly ? '关闭' : '取消'}</Button>
        {onApply && <Button variant="contained" disabled={!dirty || !!invalid || stale || (modeChanged && cannotChoosePreparation(draftMode))}
          onClick={() => modeChanged ? onApply(formatDirty ? display : undefined, draftMode) : onApply(display)}>应用格式</Button>}
      </div>
    </header>
    <Stack spacing={0.75} sx={{ px: 'var(--wb-inset)', py: 1, borderBottom: '1px solid var(--wb-rule)' }}>
      <Typography variant="body2" color="text.secondary">
        {template.rows.length} 行 · {readOnly
          ? '仅显示该已发布修订保存的格式与样品数据，不读取当前草稿。'
          : preparation
            ? '显示格式不会改变原始数值。样品制备设置会影响定量浓度；应用后需保存草稿。'
            : '这里仅更改显示，原始、计算和导出值不变。应用后需保存草稿。'}
      </Typography>
      {stale && <Alert severity="warning">当前样品模板已变化。请取消并重新打开格式设置。</Alert>}
      {notice && <Alert severity="info">{notice}</Alert>}
      {invalid && <Alert severity="error" action={<Button size="small" color="inherit" onClick={() => {
        if (selected === invalid.columnId && activePane === 'columns') digitsRef.current?.focus();
        else { focusDigits.current = true; inspectColumn(invalid.columnId); }
      }}>定位位数</Button>}>
        {definitions.get(invalid.columnId)?.title ?? '列'}的位数设置无效。
      </Alert>}
    </Stack>
    <Box sx={{ flex: 1, minHeight: 0 }}>
      <Group orientation="horizontal">
        <Panel minSize="35%">
          <Box sx={{ height: '100%', minHeight: 0, p: 'var(--wb-inset)' }}>
            <MethodSampleGrid template={readOnly ? template : { ...template, display, preparationMode: modeChanged ? draftMode : template.preparationMode }}
              effectiveConcentrations={modeChanged ? undefined : preparation?.effective}
              quantified={quantified} factorVisible={factorVisible}
              autoSampler={autoSampler} targetTemperature={targetTemperature} cellSlots={cellSlots} sipper={sipper}
              fieldErrors={{}} previewSelectedColumn={activePane === 'columns' ? selected : ''}
              onInspectColumn={(id) => { if (draft.some((item) => item.columnId === id)) inspectColumn(id); }} />
          </Box>
        </Panel>
        <Separator className="wb-splitter" aria-label="调整表格预览和列设置宽度" />
        <Panel defaultSize="320px" minSize="240px" maxSize="480px">
          <Stack spacing={1.25} component="aside" aria-label={preparation ? "样品表格式设置" : "列显示设置"}
            sx={{ p: 'var(--wb-inset)', height: '100%', overflow: 'auto', bgcolor: 'var(--wb-subtle)' }}>
            {preparation && <Tabs value={activePane} variant="fullWidth" sx={{ minHeight: 38, '& .MuiTab-root': { minHeight: 38 } }}
              onChange={(_, next: 'settings' | 'columns') => {
              if (next === 'settings') endColumnDrag();
              setPane(next);
            }} aria-label="样品表格式">
              <Tab value="settings" label="表格设置" id={paneId + '-settings-tab'} aria-controls={paneId + '-settings'} />
              <Tab value="columns" label="列" id={paneId + '-columns-tab'} aria-controls={paneId + '-columns'} />
            </Tabs>}
            {preparation && <Box role="tabpanel" id={paneId + '-settings'} aria-labelledby={paneId + '-settings-tab'}
              hidden={activePane !== 'settings'}>
              <Stack spacing={1.25}>
              <Typography variant="h2">样品制备</Typography>
              <TextField select label="制备方式" size="small" value={draftMode} disabled={stale}
                onChange={event => stagePreparation(event.target.value as SamplePreparationMode)}
                helperText={unsupportedUnit
                  ? '制备计算仅适用于 mg/mL；请先在比尔定律定量中设置单位。'
                  : draftMode === 'DissolvedAndDilution'
                    ? '使用重量 (mg) ÷ 制备体积 (mL) ×（取液体积 ÷ 终体积）；手工浓度不会被改写。'
                    : draftMode === 'DissolvedSolid'
                      ? '使用重量 (mg) ÷ 制备体积 (mL)；手工浓度不会被改写。'
                      : '直接使用手工浓度。'}>
                <MenuItem value="Concentration">{samplePreparationLabels.Concentration}</MenuItem>
                <MenuItem value="DissolvedSolid" disabled={unsupportedUnit}>{samplePreparationLabels.DissolvedSolid}</MenuItem>
                {preparation.supportsDilution && <MenuItem value="DissolvedAndDilution" disabled={unsupportedUnit}>
                  {samplePreparationLabels.DissolvedAndDilution}
                </MenuItem>}
              </TextField>
              </Stack>
            </Box>}
            <Box role={preparation ? 'tabpanel' : undefined} id={preparation ? paneId + '-columns' : undefined}
              aria-labelledby={preparation ? paneId + '-columns-tab' : undefined} hidden={activePane !== 'columns'}>
            <Stack spacing={1.25}>
            <Typography variant="h2">列显示设置</Typography>
            <TextField select label="列" size="small" value={selected} disabled={stale}
              onChange={(event) => setSelected(event.target.value)}>
              {draft.map((item) => <MenuItem value={item.columnId} key={item.columnId}>
                {definitions.get(item.columnId)?.title ?? item.columnId}{item.hidden ? '（已隐藏）' : ''}
              </MenuItem>)}
            </TextField>
            <Box component="ol" aria-label="列顺序" sx={{
              display: 'grid', gap: 0.25, maxHeight: 168, overflow: 'auto', listStyle: 'none', m: 0, p: 0.25,
            }}>
              {draft.map(({ columnId, hidden }, index) => {
                const movable = !readOnly && !stale && index >= firstMovableSlot;
                const dragSource = () => draft.findIndex((item) => item.columnId === draggedColumn.current);
                return <Stack component="li" key={columnId} data-format-column={columnId} direction="row" spacing={0.5}
                  onDragOver={(event) => {
                    if (!active || !canMove(dragSource(), index) || !event.dataTransfer.types.includes(COLUMN_DRAG_MIME)) return;
                    event.preventDefault();
                    event.dataTransfer.dropEffect = 'move';
                    setDropColumn(columnId);
                  }}
                  onDragLeave={(event) => {
                    if (!(event.relatedTarget instanceof Node) || !event.currentTarget.contains(event.relatedTarget))
                      setDropColumn((current) => current === columnId ? undefined : current);
                  }}
                  onDrop={(event) => {
                    if (!active || !canMove(dragSource(), index) ||
                        event.dataTransfer.getData(COLUMN_DRAG_MIME) !== draggedColumn.current) return;
                    event.preventDefault();
                    move(dragSource(), index);
                    endColumnDrag();
                  }}
                  sx={{ px: 0.5, minHeight: 24, alignItems: 'center', borderRadius: 1, overflowWrap: 'anywhere',
                    bgcolor: columnId === selected ? 'action.selected' : undefined,
                    boxShadow: columnId === dropColumn ? 'inset 0 0 0 1px var(--wb-accent)' : undefined }}>
                  <Box component="span" aria-hidden="true" sx={{ minWidth: 18, display: 'flex' }}>
                    {movable && <Box component="span" draggable title="拖动列以调整顺序" sx={{ display: 'flex', cursor: 'grab' }}
                      onDragStart={(event) => {
                        if (!active || !movable) { event.preventDefault(); return; }
                        draggedColumn.current = columnId;
                        event.dataTransfer.effectAllowed = 'move';
                        event.dataTransfer.setData(COLUMN_DRAG_MIME, columnId);
                      }} onDragEnd={endColumnDrag}>
                      <DragIndicatorIcon sx={{ fontSize: 18, color: 'text.secondary' }} />
                    </Box>}
                  </Box>
                  <Button type="button" size="small" variant="text" color="inherit"
                    aria-pressed={columnId === selected} disabled={!active || stale} onClick={() => setSelected(columnId)}
                    sx={{ flex: 1, minWidth: 0, minHeight: 24, p: 0, justifyContent: 'flex-start', textAlign: 'left',
                      typography: 'body2', textTransform: 'none',
                      '&.Mui-focusVisible': { outline: '2px solid var(--wb-accent)', outlineOffset: -2 } }}>
                    {definitions.get(columnId)?.title ?? columnId}{hidden ? '（已隐藏）' : ''}
                  </Button>
                </Stack>;
              })}
            </Box>
            {current && definition && <>
              <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                <FormControlLabel control={<Checkbox checked={!current.hidden} disabled={readOnly || stale || requiredDisplayColumn(definition)}
                  onChange={(_, visible) => change({ hidden: !visible })} />} label="显示此列" />
                <Typography variant="caption" color="text.secondary">{slot + 1} / {draft.length}</Typography>
              </Stack>
              <Stack direction="row" spacing={1}>
                <Button variant="outlined" size="small" disabled={!canMove(slot, slot - 1)} onClick={() => move(slot, slot - 1)}>上移列</Button>
                <Button variant="outlined" size="small" disabled={!canMove(slot, slot + 1)} onClick={() => move(slot, slot + 1)}>下移列</Button>
              </Stack>
              {definition.numeric && <>
                <TextField select label="数字格式" size="small" value={current.mode} disabled={readOnly || stale}
                  onChange={(event) => change({ mode: event.target.value as PrecisionMode, digits: '3' })}>
                  <MenuItem value="Automatic">自动（原样）</MenuItem>
                  <MenuItem value="DecimalPlaces">小数位数</MenuItem>
                  <MenuItem value="SignificantFigures">有效数字</MenuItem>
                </TextField>
                {current.mode !== 'Automatic' && <TextField size="small" inputRef={digitsRef}
                  label={current.mode === 'DecimalPlaces' ? '小数位数' : '有效数字'} value={current.digits} disabled={readOnly || stale}
                  onChange={(event) => change({ digits: event.target.value })} error={invalidDigits(current)}
                  helperText={current.mode === 'DecimalPlaces' ? '允许 0–9' : '允许 1–9'}
                  slotProps={{ htmlInput: { inputMode: 'numeric' } }} />}
                <TextField size="small" label="格式示例"
                  value={invalidDigits(current) ? '—' : displaySampleNumber(NUMBER_FORMAT_EXAMPLE, preference(current))}
                  helperText={`示例原值：${NUMBER_FORMAT_EXAMPLE}（非样品数据）`}
                  slotProps={{ input: { readOnly: true } }} />
              </>}
            </>}
            </Stack>
            </Box>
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
