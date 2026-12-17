import { useState, type ReactNode } from 'react';
import { Box, Button, Stack, Typography } from '@mui/material';
import { ChevronDown, ChevronRight } from 'lucide-react';
import { readPositions, type Formula, type FormulaSpectrum } from './formulaEditing';

type Field = { name: string; type?: string; unit?: string | null };

function FieldPreview({ label, items, showDetails, empty }: {
  label: string; items: Field[]; showDetails: boolean; empty?: ReactNode;
}) {
  const [expanded, setExpanded] = useState(false);
  const showAll = expanded || showDetails;
  return (
    <Box role="group" aria-label={label} sx={{ display: 'grid', gridTemplateColumns: 'max-content minmax(0, 1fr)', gap: 1 }}>
      <Typography variant="body2" color="text.secondary" sx={{ minWidth: '6em' }}>{label} ({items.length})</Typography>
      <Box>
        {!items.length && (empty ?? <Typography variant="body2" color="text.secondary">无登记结果</Typography>)}
        {(showAll ? items : items.slice(0, 2)).map(({ name, type, unit }, index) => {
          const kind = type === 'spectrum' ? '光谱' : '数值';
          const description = unit ? `${kind}（${unit}）` : kind;
          return (
            <Stack key={index} direction="row" spacing={1} sx={{ justifyContent: 'space-between', alignItems: 'baseline', overflowWrap: 'anywhere' }}>
              <Typography variant="body2" noWrap={!showAll} title={showAll ? undefined : name}>{name || '未命名'}</Typography>
              <Typography variant="body2" noWrap={!showAll} title={showAll ? undefined : description} color="text.secondary"
                sx={{ flexShrink: 0, maxWidth: '48%' }}>{description}</Typography>
            </Stack>
          );
        })}
        {!showDetails && items.length > 2 && <Button size="small" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
          {expanded ? '收起' : `另有 ${items.length - 2} 项`}
        </Button>}
      </Box>
    </Box>
  );
}

function Revision({ value }: { value: string }) {
  const [copied, setCopied] = useState<boolean>();
  async function copy() {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  }
  return (
    <Box>
      <Typography component="code" variant="body2" title={value} sx={{ userSelect: copied === false ? 'all' : 'auto' }}>
        {value.length > 20 && copied !== false ? `${value.slice(0, 10)}…${value.slice(-6)}` : value}
      </Typography>
      <Button size="small" aria-label="复制完整 FormulaRevision" onClick={copy}>复制</Button>
      <Typography component="span" variant="caption" role="status">
        {copied !== undefined && (copied ? '已复制' : '复制失败，请手动复制')}
      </Typography>
    </Box>
  );
}

export function FormulaSummary({ formula, spectrum, diagnosticCount, revision, compact = false, onLocateRegistration }: {
  formula: Formula;
  spectrum?: FormulaSpectrum;
  diagnosticCount?: number;
  revision?: string;
  compact?: boolean;
  onLocateRegistration?: () => void;
}) {
  const [details, setDetails] = useState(false);
  const { steps, numericVariables } = formula;
  const registered = steps.filter(step => step.registerResult);
  const inputs = [{ name: formula.spectrumName ?? 'Spectrum', type: 'spectrum', unit: spectrum?.unit }, ...numericVariables];
  const source = spectrum?.source ?? '未绑定';
  const rows = details ? [
    ['光谱来源', source],
    ['采样范围', spectrum?.start == null || spectrum.end == null ? '—' :
      `${spectrum.start} → ${spectrum.end} nm${spectrum.interval == null ? '' : ` · 间隔 ${spectrum.interval} nm`}`],
    ['样品行字段', numericVariables.map(({ name, unit }) => unit ? `${name} (${unit})` : name).join('、') || '—'],
    ['读取位置', readPositions(steps).join('、') || '—'],
    ['中间变量', steps.filter(step => !step.registerResult).map(({ name }) => name).join('、') || '—'],
  ] : [];

  return (
    <Stack component="section" aria-label="处理过程摘要" spacing={1} sx={{ minWidth: 0 }}>
      {!compact && <>
        <Typography variant="subtitle2">
          {steps.length} 个步骤 · {registered.length} 项登记结果 · {diagnosticCount == null ? '未校验' : `${diagnosticCount} 项诊断`}
        </Typography>
        <Typography variant="body2" noWrap title={source}>光谱来源 · {source}</Typography>
      </>}
      <FieldPreview label="输入" items={inputs} showDetails={details} />
      <FieldPreview label="登记结果" items={registered} showDetails={details} empty={onLocateRegistration && (
        <Box>
          <Typography variant="body2" color="warning.main">草稿提示：至少将一个步骤登记为结果。</Typography>
          <Button size="small" onClick={onLocateRegistration}>去登记</Button>
        </Box>
      )} />
      <Button size="small" sx={{ alignSelf: 'start' }} aria-expanded={details} onClick={() => setDetails(!details)}
        startIcon={details ? <ChevronDown size={16} /> : <ChevronRight size={16} />}>处理详情</Button>
      {details && <Box component="dl" sx={{ m: 0, display: 'grid', gridTemplateColumns: 'max-content minmax(0, 1fr)',
        gap: 0.5, '& dd': { m: 0, overflowWrap: 'anywhere' } }}>
        {rows.map(([label, value]) => (
          <Box key={label} sx={{ display: 'contents' }}>
            <Typography component="dt" variant="body2" color="text.secondary">{label}</Typography>
            <Typography component="dd" variant="body2">{value}</Typography>
          </Box>
        ))}
        <Typography component="dt" variant="body2" color="text.secondary">FormulaRevision</Typography>
        <Box component="dd">{revision ? <Revision key={revision} value={revision} /> : '未冻结'}</Box>
      </Box>}
    </Stack>
  );
}
