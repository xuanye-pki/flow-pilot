import { Box, Stack, Table, TableBody, TableCell, TableHead, TableRow, Typography } from '@mui/material';
import { readPositions, type Formula, type FormulaSpectrum } from './formulaEditing';

export function FormulaSummary({ formula, spectrum, diagnosticCount, revision }: {
  formula: Formula;
  spectrum?: FormulaSpectrum;
  diagnosticCount?: number;
  revision?: string;
}) {
  const { steps, numericVariables } = formula;
  const registered = steps.filter(step => step.registerResult);
  const rows = [
    ['光谱来源', `[${formula.spectrumName ?? 'Spectrum'}] · ${spectrum?.source ?? '未绑定'}`],
    ['纵坐标', spectrum?.unit ?? '—'],
    ['采样范围', spectrum?.start == null ? '—' : `${spectrum.start} → ${spectrum.end} nm · 间隔 ${spectrum.interval} nm`],
    ['样品行字段', numericVariables.map(({ name, unit }) => unit ? `${name} (${unit})` : name).join('、') || '—'],
    ['读取位置', readPositions(steps).join('、') || '—'],
    ['中间变量', steps.filter(step => !step.registerResult).map(({ name }) => name).join('、') || '—'],
    ['诊断数', diagnosticCount ?? '未校验'],
    ['FormulaRevision', revision ?? '未冻结'],
  ];
  return (
    <Stack component="section" aria-label="处理过程摘要" spacing={1} sx={{ minWidth: 0 }}>
      <Typography component="h3" variant="subtitle2">处理过程摘要</Typography>
      <Box component="dl" sx={{ m: 0, display: 'grid', gridTemplateColumns: 'max-content minmax(0, 1fr)', gap: 0.5 }}>
        {rows.map(([label, value]) => (
          <Box key={label} sx={{ display: 'contents' }}>
            <Typography component="dt" variant="body2" color="text.secondary">{label}</Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, overflowWrap: 'anywhere' }}>{value}</Typography>
          </Box>
        ))}
      </Box>
      <Table size="small" aria-label="登记结果" sx={{ '& td, & th': { px: 0.5, overflowWrap: 'anywhere' }, tableLayout: 'fixed' }}>
        <TableHead><TableRow><TableCell>结果</TableCell><TableCell>单位</TableCell><TableCell>表达式</TableCell></TableRow></TableHead>
        <TableBody>{registered.length ? registered.map((step, index) => (
          <TableRow key={index}><TableCell>{step.name}</TableCell><TableCell>{step.unit || '—'}</TableCell><TableCell>{step.expression}</TableCell></TableRow>
        )) : <TableRow><TableCell colSpan={3}>无登记结果</TableCell></TableRow>}</TableBody>
      </Table>
    </Stack>
  );
}
