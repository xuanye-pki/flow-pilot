import { useId, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableContainer from '@mui/material/TableContainer';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useQuery } from '@tanstack/react-query';
import { ApiError, ProtocolError } from '../../../infrastructure/http/apiError';
import { spacing, typography } from '../../../shared/tokens/designTokens';
import type {
  WorkflowExecutionFormulaTrace, WorkflowFormulaTrace, WorkflowRegisteredStep, WorkflowRun, WorkflowRunClient,
} from './workflowRunClient';

const tableStyle = {
  minWidth: 480,
  '& thead': { bgcolor: 'background.default' },
  '& td, & th': { overflowWrap: 'anywhere' },
} as const;
const tableContainerStyle = {
  '&:focus-visible': {
    outline: `${spacing.focusRing}px solid`,
    outlineColor: 'primary.main',
    outlineOffset: `-${spacing.focusOffset}px`,
  },
} as const;
const factsStyle = {
  display: 'grid', gridTemplateColumns: 'max-content minmax(0, 1fr)',
  columnGap: `${spacing.panelPadding}px`, m: 0, '& dd': { m: 0, overflowWrap: 'anywhere' },
} as const;
const statusNames: Readonly<Record<string, string>> = {
  Pending: '等待计算', PendingCalculation: '正在计算', Completed: '已完成',
  NeedsAttention: '待处置', Failed: '失败',
};

function TraceError({ error, title, retry }: { error: unknown; title: string; retry: () => void }) {
  return <Alert severity="error" action={<Button color="inherit" size="small" onClick={retry}>重试</Button>}>
    {title}{error instanceof ApiError || error instanceof ProtocolError ? `：${error.message}` : '。'}
  </Alert>;
}

function VersionFacts({ version }: { version: WorkflowFormulaTrace['frozenVersion'] }) {
  return <Box component="dl" sx={factsStyle}>
    <dt>Processor</dt><dd>{version.processorId} · {version.processorVersion}</dd>
    <dt>解析器</dt><dd>{version.parserVersion}</dd>
    <dt>表达式语义</dt><dd>{version.expressionSemanticsVersion}</dd>
    <dt>函数</dt><dd>{version.functions.length === 0 ? '—' :
      version.functions.map(({ name, arity, version: functionVersion }) => (
        <div key={`${name}/${arity}`}>{name}/{arity} · {functionVersion}</div>
      ))}</dd>
  </Box>;
}

function TraceEvidence({ trace, selectedStep }: {
  trace: WorkflowExecutionFormulaTrace; selectedStep?: number;
}) {
  const { spectrum } = trace;
  const actualInputs = new Map(trace.actualInputs?.map((input) => [input.name, input]));

  return <>
    <Box component="dl" sx={factsStyle}>
      <dt>处理节点</dt><dd>{trace.nodeId}</dd>
      <dt>节点状态</dt><dd>{statusNames[trace.status] ?? trace.status}</dd>
    </Box>
    <section>
      <Typography variant="h2">本次输入</Typography>
      <TableContainer role="region" aria-label="本次输入表格" tabIndex={0} sx={tableContainerStyle}>
        <Table size="small" aria-label="本次输入" sx={tableStyle}>
          <TableHead><TableRow>
            <TableCell scope="col">变量</TableCell>
            <TableCell scope="col">类型</TableCell>
            <TableCell scope="col">来源</TableCell>
            <TableCell scope="col">纵坐标 / 声明单位</TableCell>
            <TableCell scope="col" align="right">实际采用值</TableCell>
          </TableRow></TableHead>
          <TableBody>
            <TableRow>
              <TableCell component="th" scope="row">[{spectrum.name}]</TableCell>
              <TableCell>{spectrum.type === 'spectrum' ? '光谱' : spectrum.type}</TableCell>
              <TableCell>节点：<code>{spectrum.sourceNodeId}</code><br />端口：<code>{spectrum.sourcePortId}</code></TableCell>
              <TableCell>{spectrum.unit}</TableCell>
              <TableCell align="right">—</TableCell>
            </TableRow>
            {trace.sampleFields.map((field) => {
              const actual = actualInputs.get(field.name);
              return <TableRow key={field.name}>
                <TableCell component="th" scope="row">[{field.name}]</TableCell>
                <TableCell>{field.type === 'number' ? '数值' : field.type}</TableCell>
                <TableCell>{field.source === 'sampleRow' ? '样品行' : field.source} · {field.fieldName}</TableCell>
                <TableCell>{field.unit || '—'}</TableCell>
                <TableCell align="right" sx={typography.code}>
                  {actual ? `${actual.value}${actual.unit ? ` ${actual.unit}` : ''}` : '—'}
                </TableCell>
              </TableRow>;
            })}
          </TableBody>
        </Table>
      </TableContainer>
      {trace.sampleFields.length > 0 && !trace.actualInputs &&
        <Typography color="text.secondary">计算尚未受理，未采用样品行值。</Typography>}
    </section>
    <section>
      <Typography variant="h2">处理步骤</Typography>
      <TableContainer role="region" aria-label="处理步骤表格" tabIndex={0} sx={tableContainerStyle}>
        <Table size="small" aria-label="处理步骤" sx={tableStyle}>
          <TableHead><TableRow>
            <TableCell scope="col" align="right">序号</TableCell>
            <TableCell scope="col">变量名</TableCell>
            <TableCell scope="col">表达式</TableCell>
            <TableCell scope="col">单位</TableCell>
            <TableCell scope="col">用途</TableCell>
          </TableRow></TableHead>
          <TableBody>{trace.steps.map((step, index) => (
            <TableRow key={step.name} selected={selectedStep === index + 1}
              aria-current={selectedStep === index + 1 ? 'true' : undefined}>
              <TableCell align="right">{index + 1}</TableCell>
              <TableCell component="th" scope="row" sx={typography.code}>{step.name}</TableCell>
              <TableCell sx={{ ...typography.code, whiteSpace: 'pre-wrap' }}>{step.expression}</TableCell>
              <TableCell>{!step.unit || (trace.formatVersion === 1 && step.unit === '1') ? '—' : step.unit}</TableCell>
              <TableCell>{selectedStep === index + 1 ? '所选登记结果' : step.registerResult ? '登记结果' : '中间变量'}</TableCell>
            </TableRow>
          ))}</TableBody>
        </Table>
      </TableContainer>
    </section>
    <section>
      <Typography variant="h2">版本信息</Typography>
      <Box component="dl" sx={factsStyle}>
        <dt>FormulaRevision</dt><dd>{trace.formulaRevision}</dd>
        <dt>快照格式版本</dt><dd>{trace.formatVersion}</dd>
        <dt>数值策略</dt><dd>{trace.numericPolicy}</dd>
      </Box>
      <Typography variant="h3" sx={{ mt: 1 }}>冻结版本</Typography>
      <VersionFacts version={trace.frozenVersion} />
      <Typography variant="h3" sx={{ mt: 1 }}>实际执行版本</Typography>
      {trace.executedVersions?.length ? trace.executedVersions.map((version, index) => (
        <Box key={index} sx={{ mt: 1, borderTop: 1, borderColor: 'divider' }}>
          <Typography variant="subtitle2">步骤 {index + 1} · {trace.steps[index]?.name}</Typography>
          <VersionFacts version={version} />
        </Box>
      )) : <Typography color="text.secondary">暂无执行版本证据。</Typography>}
    </section>
  </>;
}

const nodeKey = (id: string) => `node:${id}`;
const resultKey = ({ calculationId, stepNumber }: WorkflowRegisteredStep) => `result:${calculationId}:${stepNumber}`;

export function WorkflowFormulaTraceDialog({ client, run, initialResult, onClose }: {
  client: WorkflowRunClient; run: WorkflowRun; initialResult?: WorkflowRegisteredStep; onClose: () => void;
}) {
  const titleId = useId();
  const selectorId = useId();
  const [selected, setSelected] = useState(() => initialResult ? resultKey(initialResult) : undefined);
  const revisionId = run.revision.revisionId;
  const revision = useQuery({
    queryKey: ['workflow', 'chianti', 'formula-trace-nodes', revisionId],
    queryFn: async ({ signal }) => {
      const published = await client.getRevision(revisionId, signal);
      if (published.revisionId !== revisionId) throw new ProtocolError('发布修订与运行不匹配。');
      return published.plan.steps.filter((step) => step.typeId === 'processing.scientific')
        .map(({ id, title }) => ({ id, title }));
    },
    staleTime: Infinity,
    retry: false,
  });
  const nodes = revision.data ?? [];
  const results = [...(run.registration?.steps ?? [])];
  if (initialResult && !results.some((item) => resultKey(item) === resultKey(initialResult))) {
    results.push(initialResult);
  }
  const selection = selected ?? (nodes.length === 1 && results.length === 0 ? nodeKey(nodes[0].id) : '');
  const node = nodes.find(({ id }) => nodeKey(id) === selection);
  const result = results.find((item) => resultKey(item) === selection);
  const trace = useQuery({
    queryKey: ['workflow', 'chianti', 'formula-trace', run.runId, selection, run.status],
    enabled: !!result || (!!node && !revision.isError),
    queryFn: async ({ signal }) => {
      if (result) {
        const evidence = await client.getResultFormulaTrace(run.runId, result.calculationId, result.stepNumber, signal);
        const step = evidence.steps[result.stepNumber - 1];
        if (evidence.nodeId !== result.calculationNodeId || !step?.registerResult || step.name !== result.variableName) {
          throw new ProtocolError('追溯证据与所选登记结果不匹配。');
        }
        return evidence;
      }
      if (!node) throw new ProtocolError('未选择追溯对象。');
      const evidence = await client.getNodeFormulaTrace(run.runId, node.id, signal);
      if (evidence.nodeId !== node.id) throw new ProtocolError('追溯证据与所选处理节点不匹配。');
      return evidence;
    },
    retry: false,
    refetchInterval: node && run.status !== 'Completed' ? 2000 : false,
  });

  return <Dialog open onClose={onClose} aria-labelledby={titleId} maxWidth="md" fullWidth>
    <DialogTitle id={titleId}>运行公式追溯</DialogTitle>
    <DialogContent dividers sx={{ display: 'grid', gridTemplateColumns: 'minmax(0, 1fr)', gap: `${spacing.panelPadding}px` }}>
      {revision.isPending && <Typography role="status">正在读取处理节点…</Typography>}
      {revision.isError && <TraceError error={revision.error} title="无法读取处理节点"
        retry={() => void revision.refetch()} />}
      {revision.isSuccess && nodes.length === 0 && results.length === 0 && <Typography>该运行没有处理节点。</Typography>}
      {(nodes.length > 0 || results.length > 0) && <TextField id={selectorId} select label="追溯对象"
        value={node || result ? selection : ''}
        slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}
        onChange={(event) => setSelected(event.target.value)}>
        <option value="">选择处理节点或登记结果</option>
        {nodes.length > 0 && <optgroup label="处理节点">
          {nodes.map(({ id, title }) => <option key={id} value={nodeKey(id)}>{title} · {id}</option>)}
        </optgroup>}
        {results.length > 0 && <optgroup label="登记结果">
          {results.map((item) => <option key={resultKey(item)} value={resultKey(item)}>
            {item.variableName} · {item.calculationNodeId} · 步骤 {item.stepNumber} · {item.calculationId}
          </option>)}
        </optgroup>}
      </TextField>}
      {(result || (node && !revision.isError)) && (trace.isError ?
        <TraceError error={trace.error} title="公式追溯不可用" retry={() => void trace.refetch()} /> :
        trace.isPending ? <Typography role="status">正在读取公式追溯…</Typography> :
        <TraceEvidence trace={trace.data} selectedStep={result?.stepNumber} />)}
    </DialogContent>
    <DialogActions><Button onClick={onClose}>关闭</Button></DialogActions>
  </Dialog>;
}
