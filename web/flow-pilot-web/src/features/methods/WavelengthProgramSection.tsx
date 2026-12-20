import AddOutlinedIcon from '@mui/icons-material/AddOutlined';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutlined';
import ArrowUpwardIcon from '@mui/icons-material/ArrowUpward';
import ArrowDownwardIcon from '@mui/icons-material/ArrowDownward';
import { Alert, Box, Button, Chip, IconButton, Stack, TextField, Typography } from '@mui/material';
import { FormSection } from '../../shared/ui/forms/FormLayout';
import { NumberInput } from '../../shared/ui/inputs/NumberInput';
import { compareNumberDrafts } from '../../shared/ui/inputs/numberDraft';
import { ScanCollectionCard, ScanEstimateFrame } from './ScanCycleAndPreview';
import {
  discreteWavelengthLimits as limits, readWavelengthBatch, readWavelengthDraft, wavelengthPath, wavelengthRowPath,
  type WavelengthDecimalText, type WavelengthDraftRow, type WavelengthRow,
} from './wavelengthProgram';

export type WavelengthBatchDraft = { input: string; error: string; notice: string };

interface Props {
  rows: readonly WavelengthDraftRow[];
  referencedIds?: readonly string[];
  onChange: (rows: readonly WavelengthDraftRow[]) => void;
  fieldErrors: Record<string, string>;
  batch: WavelengthBatchDraft;
  onBatchChange: (value: WavelengthBatchDraft) => void;
  batchInputRef: (el: HTMLInputElement | null) => void;
  rowInputRef: (id: string) => (el: HTMLInputElement | null) => void;
}

function DiscretePreview({ rows, decimalText }: { rows: WavelengthRow[]; decimalText: WavelengthDecimalText[] }) {
  const values = rows.map(row => row.wavelengthNm);
  const min = Math.min(...values);
  const max = Math.max(...values);
  const span = Math.max(1, max - min);
  const x = (value: number) => min === max ? 150 : 29 + 242 * ((value - min + span * 0.08) / (span * 1.16));
  const lanes = new Map<number, number>();
  const exact = new Map(decimalText.map(row => [row.id, row.text]));
  return <Box component="figure" sx={{ m: 0, bgcolor: 'action.hover', border: 1, borderColor: 'divider', borderRadius: 1, px: 1.5 }}>
    <svg role="img" aria-label={`离散波长预览，${rows.length} 个配置点，不是测量数据`} viewBox="0 0 300 125"
      width="100%" style={{ display: 'block', maxHeight: 160 }}>
      <line x1={24} y1={82} x2={276} y2={82} stroke="var(--wb-rule)" />
      {rows.map((row, index) => {
        const label = `第 ${index + 1} 行：${exact.get(row.id) ?? row.wavelengthNm} nm`;
        const lane = lanes.get(row.wavelengthNm) ?? 0;
        lanes.set(row.wavelengthNm, lane + 1);
        return <circle key={row.id} cx={x(row.wavelengthNm)} cy={67 - (lane % 4) * 12} r={4}
          fill="var(--wb-accent)" data-wavelength-point={row.wavelengthNm}><title>{label}</title></circle>;
      })}
      <text x={x(min)} y={102} fill="currentColor" fontSize={11} textAnchor={min === max ? 'middle' : 'start'}>{min} nm</text>
      {min !== max && <text x={x(max)} y={102} fill="currentColor" fontSize={11} textAnchor="end">{max} nm</text>}
      <text x={150} y={120} fill="currentColor" fontSize={10} textAnchor="middle">波长 (nm)</text>
    </svg>
  </Box>;
}

export function WavelengthProgramPreview({ rows }: { rows: readonly WavelengthDraftRow[] }) {
  const { values, issues, decimalText } = readWavelengthDraft(rows);
  return <Stack spacing={1} sx={{ mb: 2 }}>
    <Typography component="h2" variant="body2" sx={{ fontWeight: 600 }}>已选波长</Typography>
    {issues.length === 0 ? <DiscretePreview rows={values} decimalText={decimalText} />
      : <Alert severity="info">输入完整、有效的离散波长后显示预览。</Alert>}
  </Stack>;
}

export function WavelengthProgramSection({ rows, referencedIds, onChange, fieldErrors, batch, onBatchChange, batchInputRef, rowInputRef }: Props) {
  const { issues, values } = readWavelengthDraft(rows);
  const quant = referencedIds !== undefined;
  const count = issues.length === 0 ? values.length : null;
  const errors = Object.fromEntries(issues.map(({ field, message }) => [field, message]));

  function append() {
    const result = readWavelengthBatch(batch.input, rows);
    if (result.error) { onBatchChange({ input: batch.input, error: result.error, notice: '' }); return; }
    if (result.values.length) {
      onChange([...rows, ...result.values.map(input => ({ id: crypto.randomUUID(), input }))]);
    }
    onBatchChange({ input: '', error: '', notice: result.skipped
      ? `添加 ${result.values.length} 个波长，跳过 ${result.skipped} 个重复值。`
      : `添加 ${result.values.length} 个波长。` });
  }

  function move(index: number, delta: number) {
    const next = [...rows];
    const target = index + delta;
    if (target < 0 || target >= rows.length) return;
    [next[index], next[target]] = [next[target]!, next[index]!];
    onChange(next);
  }

  const editor = (
    <Stack spacing={1.5}>
      <Stack direction="row" sx={{ justifyContent: quant ? 'flex-end' : 'space-between', alignItems: 'center', gap: 1 }}>
        {!quant && <Typography variant="body2" color="text.secondary">190–1100 nm · 按下表顺序 · 仅离线配置</Typography>}
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
          {referencedIds && <Button size="small" disabled={issues.length > 0 || rows.length < 2}
            onClick={() => onChange([...rows].sort((left, right) =>
              compareNumberDrafts(left.input.trim(), right.input.trim(), { allowScientificNotation: true }) ?? 0))}>
            按波长升序
          </Button>}
          {!quant && <Chip size="small" color="primary" variant="outlined" label={`${rows.length} 个波长`} />}
        </Stack>
      </Stack>
      <Stack component="ol" aria-label="离散波长顺序" spacing={1} sx={{ m: 0, p: 0.75, listStyle: 'none',
        maxHeight: 340, overflow: 'auto', border: quant ? 0 : 1, borderColor: 'divider', borderRadius: 1 }}>
        {rows.map(({ id, input }, index) => {
          const path = wavelengthRowPath(index);
          return <Box component="li" key={id} data-wavelength-row={id} sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
            <Box sx={{ minWidth: 30, textAlign: 'center', color: 'text.secondary', fontVariantNumeric: 'tabular-nums' }}>{index + 1}</Box>
            <Box sx={{ flex: 1, minWidth: 0 }}>
              <NumberInput label={`第 ${index + 1} 行波长`} required allowScientificNotation min={limits.min} max={limits.max}
                value={input} unitLabel="nm" inputRef={rowInputRef(id)}
                error={Boolean(errors[path] || fieldErrors[path])}
                helperText={errors[path] || fieldErrors[path]}
                onChange={raw => onChange(rows.map(row => row.id === id ? { ...row, input: raw } : row))}
              />
            </Box>
            {referencedIds?.includes(id) && <Chip size="small" variant="outlined" label="已绑定" />}
            {referencedIds && <>
              <IconButton size="small" aria-label={`上移第 ${index + 1} 行波长`} disabled={index === 0}
                onClick={() => move(index, -1)}><ArrowUpwardIcon fontSize="small" /></IconButton>
              <IconButton size="small" aria-label={`下移第 ${index + 1} 行波长`} disabled={index + 1 === rows.length}
                onClick={() => move(index, 1)}><ArrowDownwardIcon fontSize="small" /></IconButton>
            </>}
            <IconButton size="small" aria-label={`删除第 ${index + 1} 行波长`}
              onClick={() => onChange(rows.filter(row => row.id !== id))}><DeleteOutlineIcon fontSize="small" /></IconButton>
          </Box>;
        })}
        {rows.length === 0 && <Typography component="li" variant="body2" sx={{ p: 1 }}>尚无波长。</Typography>}
      </Stack>
      <Stack direction="row" sx={{ gap: 1, alignItems: 'flex-start' }}>
        <TextField size="small" fullWidth multiline maxRows={3} label="添加或粘贴波长 (nm)"
          placeholder="例如 320.15, 260.125" value={batch.input} inputRef={batchInputRef}
          error={!!(batch.error || fieldErrors[wavelengthPath] || errors[wavelengthPath])}
          helperText={batch.error || fieldErrors[wavelengthPath] || errors[wavelengthPath] || '用逗号、空格或换行分隔。按输入顺序添加。'}
          onChange={event => onBatchChange({ input: event.target.value, error: '', notice: '' })}
          onKeyDown={event => {
            if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) { event.preventDefault(); append(); }
          }} />
        <Button variant="outlined" sx={{ flexShrink: 0 }} startIcon={<AddOutlinedIcon />} onClick={append}>添加</Button>
      </Stack>
      {batch.notice && <Typography role="status" variant="caption" color="text.secondary">{batch.notice}</Typography>}
    </Stack>
  );

  return <FormSection title={quant ? 'Wavelength Quant · 离散波长' : 'Wavelength Program · 离散波长'}>
    {quant ? <Stack spacing={1.5}>
      <ScanEstimateFrame label="离散采集估算">
        <Typography variant="body2">预计采点：<strong>{count === null ? '—' : `${count} 点`}</strong></Typography>
        <Typography variant="body2">单次参考耗时：<strong>{count === null ? '—' : `约 ${(count * 1.5).toFixed(1)} s`}</strong></Typography>
        <Typography variant="caption" color="text.secondary">1.5 s/点，不代表实测耗时或可执行性</Typography>
      </ScanEstimateFrame>
      <ScanCollectionCard title="测量" meta="190–1100 nm · 仅离线配置">{editor}</ScanCollectionCard>
    </Stack> : editor}
  </FormSection>;
}
