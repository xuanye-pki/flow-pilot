import { useEffect, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableContainer from '@mui/material/TableContainer';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../../infrastructure/http/apiError';
import { typography } from '../../../shared/tokens/designTokens';
import { WorkflowFormulaTraceDialog } from './WorkflowFormulaTrace';
import type {
  WorkflowRegisteredStep, WorkflowRegistrationRecord, WorkflowRun, WorkflowRunClient, WorkflowRunSummary, WorkflowRunWait,
  WorkflowSampleInputSubmission, WorkflowScanTarget,
} from './workflowRunClient';

const samplesKey = ['samples'] as const;
const revisionsKey = ['workflow', 'chianti', 'revisions'] as const;
const runsKey = ['workflow', 'chianti', 'runs'] as const;
const runKey = (runId: string) => [...runsKey, runId] as const;
const resultsKey = (runId: string) => [...runKey(runId), 'results'] as const;
const scanTargetKey = ['workflow', 'chianti', 'scan-target'] as const;

const statusLabels: Record<WorkflowRun['status'], string> = {
  WaitingForPreparation: '等待制样确认',
  WaitingForReview: '等待人工复核',
  PendingScan: '扫描步骤',
  ScanNeedsAttention: '扫描待处置',
  PendingCalculation: '正在执行科学计算',
  CalculationNeedsAttention: '科学计算待处置',
  PendingRegistration: '正在登记结果',
  Completed: '已登记',
};
const scanPhaseLabels: Record<NonNullable<WorkflowRun['scan']>['phase'], string> = {
  Submitting: '正在受理扫描',
  Acquiring: '采集中',
  AwaitingArtifact: '等待原谱发布',
  NeedsAttention: '扫描待处置',
  HandedOff: '原谱已交接',
};
const acquisitionStateLabels: Record<string, string> = {
  Accepted: '已受理', Armed: '正在启动', Running: '正在采集', Completing: '正在发布原谱',
  Completed: '已完成采集', Interrupted: '已中断', Failed: '失败', Unknown: '结果未知', Rejected: '已拒绝',
};
const dateFormat = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });
const actions = {
  display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 'var(--wb-form-gap)',
} as const;
const sectionContent = {
  display: 'grid', gap: 'var(--wb-inset)', padding: 'var(--wb-inset)', bgcolor: 'background.paper',
} as const;
const textLimit = { htmlInput: { maxLength: 200 } };
const nativeSelect = { select: { native: true }, inputLabel: { shrink: true } } as const;

function WorkflowError({ error, fallback }: { error: unknown; fallback: string }) {
  return error ? <Alert severity="error">{error instanceof ApiError ? error.message : fallback}</Alert> : null;
}

export function WorkflowRuns({ client, open }: {
  client: WorkflowRunClient;
  open: (run: Pick<WorkflowRunSummary, 'runId' | 'sample'>) => void;
}) {
  const query = useQueryClient();
  const samples = useQuery({ queryKey: samplesKey, queryFn: ({ signal }) => client.listSamples(signal) });
  const revisions = useQuery({
    queryKey: revisionsKey, queryFn: ({ signal }) => client.listRevisions(signal), staleTime: 0,
  });
  const runs = useQuery({ queryKey: runsKey, queryFn: ({ signal }) => client.listRuns(signal), staleTime: 0 });
  const [sampleName, setSampleName] = useState('');
  const [sampleId, setSampleId] = useState('');
  const [revisionId, setRevisionId] = useState('');
  const [history, setHistory] = useState(false);
  const rows = runs.data?.filter((run) => (run.status === 'Completed') === history);
  const selectedSample = samples.data?.find((sample) => sample.sampleId === sampleId);
  const selectedRevision = revisions.data?.find((revision) => revision.revisionId === revisionId) ?? revisions.data?.[0];

  const createSample = useMutation({
    mutationFn: client.createSample,
    onSuccess: async (sample) => {
      await query.cancelQueries({ queryKey: samplesKey });
      query.setQueryData(samplesKey, (previous: typeof samples.data) =>
        [sample, ...(previous ?? []).filter((item) => item.sampleId !== sample.sampleId)]);
      setSampleId(sample.sampleId);
      setSampleName('');
      void query.invalidateQueries({ queryKey: samplesKey });
    },
  });
  const start = useMutation({
    mutationFn: ({ sample, revision }: { sample: string; revision: string }) => client.start(sample, revision),
    onSuccess: (run) => {
      query.setQueryData(runKey(run.runId), run);
      void query.invalidateQueries({ queryKey: runsKey, exact: true });
      open(run);
    },
  });
  const loading = samples.isPending || revisions.isPending || runs.isPending;

  return <div className="wb-workspace">
    <header className="wb-workspace-heading">
      <h1>工作流运行</h1>
      <Button variant="outlined" disabled={samples.isFetching || revisions.isFetching || runs.isFetching}
        onClick={() => void Promise.all([samples.refetch(), revisions.refetch(), runs.refetch()])}>刷新记录</Button>
    </header>

    <section aria-label="启动单样品分析">
      <div className="wb-section-head"><h2>启动单样品分析</h2></div>
      <Box sx={sectionContent}>
        <Box component="form" sx={actions} onSubmit={(event) => {
          event.preventDefault();
          const name = sampleName.trim();
          if (name && !createSample.isPending) createSample.mutate(name);
        }}>
          <TextField label="新样品名称" value={sampleName} slotProps={textLimit}
            onChange={(event) => setSampleName(event.target.value)} />
          <Button type="submit" variant="outlined" disabled={!sampleName.trim() || createSample.isPending}>录入样品</Button>
        </Box>
        <WorkflowError error={createSample.error} fallback="未能保存样品，请重试。" />
        <Box component="form" sx={actions} onSubmit={(event) => {
          event.preventDefault();
          if (selectedSample && selectedRevision && !start.isPending) {
            start.mutate({ sample: selectedSample.sampleId, revision: selectedRevision.revisionId });
          }
        }}>
          <TextField select label="选择样品" slotProps={nativeSelect} value={selectedSample?.sampleId ?? ''}
            onChange={(event) => setSampleId(event.target.value)}>
            <option value="">请选择</option>
            {samples.data?.map((sample) => <option key={sample.sampleId} value={sample.sampleId}>
              {sample.name} · {sample.sampleId.slice(-8)}
            </option>)}
          </TextField>
          <TextField select label="已发布修订" slotProps={nativeSelect} value={selectedRevision?.revisionId ?? ''}
            onChange={(event) => setRevisionId(event.target.value)}>
            {!selectedRevision && <option value="">暂无修订</option>}
            {revisions.data?.map((revision) => <option key={revision.revisionId} value={revision.revisionId}>
              V{revision.revisionNumber} · {dateFormat.format(new Date(revision.publishedAtUtc))}
            </option>)}
          </TextField>
          <Button type="submit" variant="contained"
            disabled={!selectedSample || !selectedRevision || start.isPending}>启动运行</Button>
        </Box>
        {!revisions.isPending && !revisions.error && !selectedRevision &&
          <Alert severity="info">请先在工作流设计器发布 Chianti 修订。</Alert>}
        <WorkflowError error={samples.error} fallback="无法加载样品。" />
        <WorkflowError error={revisions.error} fallback="无法加载已发布修订。" />
        <WorkflowError error={start.error} fallback="未能确认启动结果，请刷新运行记录。" />
      </Box>
    </section>

    <section aria-label={history ? '结果历史' : '运行记录'}>
      <Tabs value={history ? 'results' : 'runs'} aria-label="工作流记录"
        onChange={(_, value: string) => {
          setHistory(value === 'results');
          void runs.refetch();
        }}>
        <Tab value="runs" label="运行记录" id="chianti-runs-tab" aria-controls="chianti-runs-panel" />
        <Tab value="results" label="结果历史" id="chianti-results-tab" aria-controls="chianti-runs-panel" />
      </Tabs>
      <div role="tabpanel" id="chianti-runs-panel" aria-labelledby={history ? 'chianti-results-tab' : 'chianti-runs-tab'}>
      <WorkflowError error={runs.error} fallback="无法加载运行记录。" />
      {loading && <p className="wb-empty" role="status">正在加载…</p>}
      {rows?.length ? <TableContainer>
        <Table size="small" aria-label={history ? '结果历史' : '工作流运行记录'}>
          <TableHead><TableRow>{['样品', '修订', '状态', '启动时间'].map((label) =>
            <TableCell key={label} scope="col">{label}</TableCell>)}</TableRow></TableHead>
          <TableBody>{rows.map((run) => <TableRow key={run.runId}>
            <TableCell><button className="wb-cell-link" type="button"
              aria-label={(history ? '打开结果 ' : '打开运行 ') + run.sample.name} onClick={() => open(run)}>{run.sample.name}</button></TableCell>
            <TableCell>V{run.revisionNumber}</TableCell>
            <TableCell>{statusLabels[run.status]}</TableCell>
            <TableCell>{dateFormat.format(new Date(run.startedAtUtc))}</TableCell>
          </TableRow>)}</TableBody>
        </Table>
      </TableContainer> : !runs.isPending && !runs.error ? <p className="wb-empty">{history ? '暂无登记结果' : '暂无运行记录'}</p> : null}
      </div>
    </section>
  </div>;
}

function RunFact({ label, value, mono = false }: { label: string; value: string; mono?: boolean }) {
  return <Box sx={{ overflowWrap: 'anywhere' }}>
    <Typography component="dt" variant="body2" color="text.secondary">{label}</Typography>
    <Typography component="dd" sx={{ m: 0, ...(mono ? typography.code : typography.bodyMd) }}>{value}</Typography>
  </Box>;
}

function InstrumentLabel({ target }: { target: WorkflowScanTarget | null | undefined }) {
  return <Typography>
    扫描目标 {target
      ? <>{target.displayName ?? target.instrumentId} · {target.serialNumber}{target.isSimulated ? ' · 模拟来源' : ''}</>
      : '未连接仪器'}
  </Typography>;
}

function manualRoleLabel(role: string) {
  return role === 'review' ? '结果复核' : '制样确认';
}

function validateSampleValue(raw: string) {
  const text = raw.trim();
  if (!text) return '此字段必填。';
  const number = Number(text);
  if (!/^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?$/i.test(text) || !Number.isFinite(number) || number <= 0) {
    return '请输入有限正数。';
  }
}

function WaitActionForm({ client, runId, wait, isPreparation, target, targetLoading }: {
  client: WorkflowRunClient;
  runId: string;
  wait: WorkflowRunWait;
  isPreparation: boolean;
  target: WorkflowScanTarget | null | undefined;
  targetLoading: boolean;
}) {
  const query = useQueryClient();
  const [operatorName, setOperatorName] = useState('');
  const [values, setValues] = useState(() => new Map<string, string>());
  const [invalidFocus, setInvalidFocus] = useState<{ name: string }>();
  const inputRefs = useRef(new Map<string, HTMLInputElement>());
  const pending = useRef<{ content: string; responseKey: string } | null>(null);
  const sampleRow = wait.sampleRow;
  const fieldInputs = (sampleRow?.fields ?? []).map(({ name, unit }) => {
    const raw = values.get(name) ?? '';
    return { name, unit: unit ?? null, raw, error: validateSampleValue(raw) };
  });
  useEffect(() => {
    if (invalidFocus) inputRefs.current.get(invalidFocus.name)?.focus();
  }, [invalidFocus]);
  const confirmation = useMutation({
    mutationFn: ({ operatorName, responseKey, instrumentId, sampleInput }: {
      operatorName: string; responseKey: string; instrumentId?: string; sampleInput?: WorkflowSampleInputSubmission;
    }) => client.confirm(runId, wait.waitId, responseKey, operatorName, instrumentId, sampleInput),
    onSettled: async () => {
      await Promise.all([
        query.invalidateQueries({ queryKey: runKey(runId) }),
        query.invalidateQueries({ queryKey: resultsKey(runId) }),
        query.invalidateQueries({ queryKey: runsKey, exact: true }),
        query.invalidateQueries({ queryKey: scanTargetKey }),
      ]);
    },
  });
  return <Box sx={{ display: 'grid', gap: 'var(--wb-inset)' }}>
    <Alert severity="warning" role="status">
      {isPreparation ? '等待操作员确认制样' : '等待人工复核'}
    </Alert>
    <Typography sx={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{wait.instruction}</Typography>
    {isPreparation && (targetLoading ? <Typography>正在查询扫描目标…</Typography> : <InstrumentLabel target={target} />)}
    <Box component="form" sx={{ display: 'grid', gap: 'var(--wb-form-gap)' }} onSubmit={(event) => {
      event.preventDefault();
      const name = operatorName.trim();
      if (!name || (isPreparation && targetLoading) || confirmation.isPending) return;
      const firstInvalid = fieldInputs.find((field) => field.error);
      if (firstInvalid) {
        setInvalidFocus({ name: firstInvalid.name });
        return;
      }
      const sampleInput = sampleRow ? {
        rowId: sampleRow.rowId,
        fields: fieldInputs.map((field) => ({ name: field.name, unit: field.unit, value: Number(field.raw) })),
      } : undefined;
      const content = JSON.stringify([name, sampleInput]);
      if (pending.current?.content !== content) {
        pending.current = { content, responseKey: crypto.randomUUID() };
      }
      confirmation.mutate({
        operatorName: name, responseKey: pending.current.responseKey, sampleInput,
        instrumentId: isPreparation ? target?.instrumentId : undefined,
      });
    }}>
      {fieldInputs.length > 0 && (
        <Box sx={{ ...actions, alignItems: 'flex-start' }}>
          {fieldInputs.map(({ name, unit, raw, error }) => (
            <TextField key={name} label={unit ? `${name} (${unit})` : name}
              value={raw} disabled={confirmation.isPending}
              slotProps={{ htmlInput: { inputMode: 'decimal', 'aria-required': true } }}
              inputRef={(input: HTMLInputElement | null) => {
                if (input) inputRefs.current.set(name, input);
                else inputRefs.current.delete(name);
              }}
              error={Boolean(invalidFocus && error)} helperText={invalidFocus && error}
              onChange={(event) => {
                const text = event.target.value;
                setValues((previous) => new Map(previous).set(name, text));
              }} />
          ))}
        </Box>
      )}
      <Box sx={actions}>
        <TextField label="操作员姓名" slotProps={textLimit} value={operatorName} disabled={confirmation.isPending}
          onChange={(event) => setOperatorName(event.target.value)} />
        <Button type="submit" variant="contained" loading={confirmation.isPending}
          disabled={!operatorName.trim() || (isPreparation && targetLoading) || confirmation.isPending}>
          {isPreparation ? (target ? '确认制样并扫描' : '确认制样') : '确认复核并登记'}
        </Button>
      </Box>
    </Box>
    <WorkflowError error={confirmation.error} fallback="未能确认提交结果，请刷新状态或重试。" />
  </Box>;
}

function ScanStart({ client, run, target }: {
  client: WorkflowRunClient;
  run: WorkflowRun;
  target: WorkflowScanTarget | null | undefined;
}) {
  const query = useQueryClient();
  const scan = useMutation({
    mutationFn: (instrumentId: string) => client.beginScan(run.runId, instrumentId),
    onSuccess: (current) => query.setQueryData(runKey(run.runId), current),
    onSettled: async () => {
      await Promise.all([
        query.invalidateQueries({ queryKey: runKey(run.runId) }),
        query.invalidateQueries({ queryKey: runsKey, exact: true }),
        query.invalidateQueries({ queryKey: scanTargetKey }),
      ]);
    },
  });
  const frozenMethod = run.currentStep.scan;
  return <Box sx={sectionContent}>
    <Alert severity="info" role="status">等待确认扫描目标</Alert>
    <InstrumentLabel target={target} />
    {frozenMethod && (
      <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
        <RunFact label="冻结采集方法" value={`${frozenMethod.methodName} · V${frozenMethod.methodRevisionNumber} (${frozenMethod.methodCode})`} />
        <RunFact label="方法修订 ID" value={frozenMethod.methodRevisionId} mono />
        <RunFact label="扫描参数" value={`${frozenMethod.startNm} → ${frozenMethod.endNm} nm · 间隔 ${frozenMethod.intervalNm} nm · ${frozenMethod.measurementMode} (${frozenMethod.resultUnit})`} />
      </Box>
    )}
    {target && <Box sx={actions}>
      <Button variant="contained" disabled={scan.isPending} onClick={() => scan.mutate(target.instrumentId)}>
        启动扫描
      </Button>
    </Box>}
    <WorkflowError error={scan.error} fallback="未能确认扫描状态，请刷新运行详情。" />
  </Box>;
}

function isAwaitingPartialSpectrum(scan: WorkflowRun['scan']) {
  return scan?.phase === 'NeedsAttention' && scan.evidence?.coverageState === 'Partial' &&
    !scan.evidence.artifactId && scan.failureCode !== 'SpectrumIntegrityError' &&
    scan.failureCode !== 'ScanEvidenceMismatch';
}

function ScanProgress({ scan }: { scan: NonNullable<WorkflowRun['scan']> }) {
  const { evidence, output, parameters, phase, target } = scan;
  const partialSpectrum = phase === 'NeedsAttention' && evidence?.coverageState === 'Partial' && evidence.artifactId
    ? evidence : null;
  const spectrum = output ?? partialSpectrum;
  return <Box sx={sectionContent}>
    <Alert severity={phase === 'NeedsAttention' ? 'warning' : phase === 'HandedOff' ? 'success' : 'info'} role="status">
      {scanPhaseLabels[phase]}{scan.reason ? ' · ' + scan.reason : ''}
    </Alert>
    <InstrumentLabel target={target} />
    <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
      <RunFact label="仪器 ID" value={target.instrumentId} mono />
      <RunFact label="冻结采集方法" value={`${parameters.methodName} · V${parameters.methodRevisionNumber} (${parameters.methodCode})`} />
      <RunFact label="方法修订 ID" value={parameters.methodRevisionId} mono />
      <RunFact label="扫描参数" value={`${parameters.startNm} → ${parameters.endNm} nm · 间隔 ${parameters.intervalNm} nm · 速度码 ${parameters.speedCode} · ${parameters.measurementMode} (${parameters.resultUnit})`} />
      <RunFact label="扫描请求键" value={scan.idempotencyKey} mono />
      {evidence && <>
        <RunFact label="采集 ID" value={evidence.acquisitionId} mono />
        <RunFact label="采集状态" value={acquisitionStateLabels[evidence.acquisitionState] ?? evidence.acquisitionState} />
        <RunFact label="谱点覆盖" value={`${evidence.receivedPointCount} / ${evidence.expectedPointCount}`} />
        {evidence.operationId && <RunFact label="操作 ID" value={evidence.operationId} mono />}
      </>}
      {spectrum?.artifactId && <RunFact label="原谱 Artifact ID" value={spectrum.artifactId} mono />}
    </Box>
    {isAwaitingPartialSpectrum(scan) && <Typography color="text.secondary">正在核验部分原谱。</Typography>}
    {spectrum && <Box sx={actions}>
      <Button component="a" variant="outlined" download href={`/api/acquisitions/${encodeURIComponent(spectrum.acquisitionId)}/sp`}>
        {output ? '下载原始 .sp' : '下载部分原谱 .sp'}
      </Button>
    </Box>}
  </Box>;
}

function CalculationSteps({ calculations }: { calculations: NonNullable<WorkflowRun['calculations']> }) {
  return <Box sx={sectionContent}>
    {calculations.map((calc) => (
      <Box key={calc.nodeId} sx={{ borderTop: 1, borderColor: 'divider', pt: 1.5, '&:first-of-type': { borderTop: 0, pt: 0 } }}>
        <Typography variant="h3" sx={{ mb: 1 }}>
          {calc.nodeTitle} · {calc.status === 'Completed' ? '已完成' : '待处置'}
        </Typography>
        <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
          <RunFact label="处理配置" value={calc.configId} mono />
          {calc.pathLengthMm != null && <RunFact label="实际光程" value={`${calc.pathLengthMm} mm`} />}
          <RunFact label="输入原谱节点" value={calc.sourceNodeId} mono />
          {calc.calculationId && <RunFact label="计算 ID" value={calc.calculationId} mono />}
        </Box>
        {(calc.failureCode || calc.reason) && (
          <Alert severity="warning" role="status" sx={{ mt: 1 }}>
            {calc.failureCode ? `${calc.failureCode} · ` : ''}{calc.reason ?? '科学计算待处置'}
          </Alert>
        )}
        {calc.status === 'Completed' && calc.calculationId && (
          <Box sx={{ ...actions, mt: 1 }}>
            <Button component="a" variant="outlined" size="small" download
              href={`/api/scientific-calculations/${encodeURIComponent(calc.calculationId)}/artifact`}>
              下载计算产物
            </Button>
          </Box>
        )}
      </Box>
    ))}
  </Box>;
}

function RegisteredResults({ record, openTrace }: {
  record: WorkflowRegistrationRecord; openTrace: (step: WorkflowRegisteredStep) => void;
}) {
  return <Box sx={sectionContent}>
    <Alert severity="success" role="status">
      已完成结果登记（{record.results.length} 项正式结果 · {dateFormat.format(new Date(record.registeredAtUtc))}）
    </Alert>
    {record.confirmations.length > 0 && (
      <Box component="section" aria-label="确认与复核追溯" sx={{ borderTop: 1, borderColor: 'divider', pt: 1.5 }}>
        <Typography variant="h3" sx={{ mb: 1 }}>确认与复核追溯</Typography>
        <Box sx={{ display: 'grid', gap: 'var(--wb-inset)' }}>
          {record.confirmations.map((item) => (
            <Box key={item.waitId} sx={{ borderTop: 1, borderColor: 'divider', pt: 1, '&:first-of-type': { borderTop: 0, pt: 0 } }}>
              <Typography variant="subtitle2" sx={{ mb: 0.75 }}>
                {item.nodeTitle} · {manualRoleLabel(item.role)}
              </Typography>
              <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
                <RunFact label="确认阶段" value={manualRoleLabel(item.role)} />
                <RunFact label="操作员" value={item.operatorName} />
                <RunFact label="确认时间" value={dateFormat.format(new Date(item.confirmedAtUtc))} />
                <RunFact label="确认说明" value={item.instruction} />
                <RunFact label="Wait ID" value={item.waitId} mono />
                <RunFact label="响应键" value={item.responseKey} mono />
              </Box>
            </Box>
          ))}
        </Box>
      </Box>
    )}
    {record.acquisitions.map((acq) => (
      <Box key={acq.acquisitionId} sx={{ borderTop: 1, borderColor: 'divider', pt: 1.5 }}>
        <Typography variant="h3" sx={{ mb: 1 }}>采集与方法追溯 · {acq.scanNodeTitle}</Typography>
        <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
          <RunFact label="采集方法" value={`${acq.methodSnapshot.methodName ?? '-'} · V${acq.methodSnapshot.methodRevisionNumber ?? '-'}`} />
          <RunFact label="方法修订 ID" value={acq.methodSnapshot.methodRevisionId ?? '-'} mono />
          <RunFact label="光谱范围" value={`${acq.methodSnapshot.startWavelengthNm} → ${acq.methodSnapshot.endWavelengthNm} nm · 间隔 ${acq.methodSnapshot.intervalNm} nm`} />
          <RunFact label="测量模式与狭缝" value={`${acq.methodSnapshot.measurementMode} (${acq.methodSnapshot.resultUnit}) · 狭缝 ${acq.methodSnapshot.slitBandwidthNm ?? '-'} nm`} />
          <RunFact label="采集 ID" value={acq.acquisitionId} mono />
          <RunFact label="原谱 Artifact ID" value={acq.artifactId ?? '-'} mono />
        </Box>
      </Box>
    ))}
    {record.results.map((item) => {
      const { calculationId, calculationNodeId, stepNumber, variableName } = item;
      return (
      <Box key={`${item.calculationId}:${item.stepNumber ?? 'legacy'}`} sx={{ borderTop: 1, borderColor: 'divider', pt: 1.5 }}>
        <Typography variant="h3" sx={{ mb: 1 }}>
          {item.variableName ? `${item.calculationNodeTitle} · ${item.variableName}` : item.calculationNodeTitle}
        </Typography>
        {stepNumber != null && variableName && (
          <Button size="small" variant="outlined" sx={{ mb: 1 }}
            onClick={() => openTrace({ calculationId, calculationNodeId, stepNumber, variableName })}>
            查看 {variableName} 公式追溯
          </Button>
        )}
        <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
          <RunFact label="结果数值（未舍入）" value={item.result.unit && (item.result.unit !== '1' || item.stepNumber != null)
            ? `${item.result.value} ${item.result.unit}` : String(item.result.value)} mono />
          <RunFact label="处理配置" value={`${item.config.configId} (${item.config.formulaRevision})`} mono />
          {item.input.pathLengthMm != null && item.config.referencePathLengthMm != null &&
            <RunFact label="实际光程 / 归一化光程" value={`${item.input.pathLengthMm} mm / ${item.config.referencePathLengthMm} mm`} />}
          <RunFact label="计算 ID" value={item.calculationId} mono />
          <RunFact label="输入原谱 Artifact ID" value={item.input.artifactId} mono />
          <RunFact label="输入原谱 SHA-256" value={item.input.contentSha256} mono />
          <RunFact label="结果 Artifact ID" value={item.resultManifest.artifactId} mono />
          <RunFact label="结果 Artifact SHA-256" value={item.resultManifest.contentSha256} mono />
          {item.provenance && <RunFact label="执行尝试 ID" value={item.provenance.attemptId} mono />}
        </Box>
        {item.result.readings.length > 0 && <TableContainer sx={{ mt: 1 }}>
          <Table size="small" aria-label={`${item.calculationNodeTitle} 吸光度读数`}>
            <TableHead><TableRow>
              <TableCell scope="col">波长（nm）</TableCell>
              <TableCell scope="col" align="right">吸光度</TableCell>
              <TableCell scope="col" align="right">归一化吸光度</TableCell>
            </TableRow></TableHead>
            <TableBody>{item.result.readings.map((reading) => <TableRow key={reading.wavelengthNm}>
              <TableCell component="th" scope="row">{reading.wavelengthNm}</TableCell>
              <TableCell align="right" sx={typography.code}>{String(reading.absorbance)}</TableCell>
              <TableCell align="right" sx={typography.code}>{String(reading.normalizedAbsorbance)}</TableCell>
            </TableRow>)}</TableBody>
          </Table>
        </TableContainer>}
      </Box>
      );
    })}
  </Box>;
}

function resolveWaits(run: WorkflowRun): WorkflowRunWait[] {
  if (run.waits && run.waits.length > 0) return run.waits;
  if (run.preparation) {
    return [{
      waitId: run.preparation.waitId,
      nodeId: run.currentStep.id,
      nodeTitle: run.currentStep.title,
      role: 'preparation',
      instruction: run.preparation.instruction,
      receipt: run.preparation.receipt,
    }];
  }
  return [];
}

export function WorkflowRunDetails({ client, runId }: { client: WorkflowRunClient; runId: string }) {
  return <WorkflowRunDetailsContent key={runId} client={client} runId={runId} />;
}

function WorkflowRunDetailsContent({ client, runId }: { client: WorkflowRunClient; runId: string }) {
  const [trace, setTrace] = useState<{ result?: WorkflowRegisteredStep }>();
  const state = useQuery({
    queryKey: runKey(runId), queryFn: ({ signal }) => client.get(runId, signal), staleTime: 0,
    refetchInterval: ({ state: { data } }) => {
      const status = data?.status;
      const scan = data?.scan;
      if (status === 'CalculationNeedsAttention' && data?.result?.failureCode === 'FrozenVersionUnavailable') {
        return 5000;
      }
      return status === 'PendingCalculation' || status === 'PendingRegistration' ||
        (scan && (status === 'PendingScan' || scan.failureCode === 'SubmissionUncertain' ||
          isAwaitingPartialSpectrum(scan))) ? 1000 : false;
    },
  });
  const run = state.data;
  const completed = run?.status === 'Completed';
  const results = useQuery({
    queryKey: resultsKey(runId), queryFn: ({ signal }) => client.getResults(runId, signal),
    enabled: completed, staleTime: Infinity,
  });
  const needsTarget = !!run && !run.scan && (run.status === 'WaitingForPreparation' || run.status === 'PendingScan');
  const target = useQuery({
    queryKey: scanTargetKey,
    queryFn: ({ signal }) => client.getScanTarget(signal),
    enabled: needsTarget,
    refetchInterval: needsTarget ? 2000 : false,
  });

  const waits = run ? resolveWaits(run) : [];
  const activeWait = run ? (run.currentWait ?? waits.find((w) => !w.receipt)) : undefined;
  const displayWaits = activeWait && !waits.some((w) => w.waitId === activeWait.waitId)
    ? [...waits, activeWait]
    : waits;
  const waitingForConfirm = run?.status === 'WaitingForPreparation' || run?.status === 'WaitingForReview';

  return <div className="wb-workspace">
    <header className="wb-workspace-heading">
      <div><h1>{run?.sample.name ?? '工作流运行详情'}</h1>
        {run && <p>{run.workflowTitle} · V{run.revision.revisionNumber} · {statusLabels[run.status]}</p>}
      </div>
      <Box sx={actions}>
        {run && <Button variant="outlined" onClick={() => setTrace({})}>查看公式追溯</Button>}
        <Button variant="outlined" disabled={state.isFetching || results.isFetching}
          onClick={() => void Promise.all([
            state.refetch(), needsTarget ? target.refetch() : undefined, completed ? results.refetch() : undefined,
          ])}>刷新状态</Button>
      </Box>
    </header>
    <WorkflowError error={state.error} fallback="无法读取运行详情。" />
    {needsTarget && <WorkflowError error={target.error} fallback="无法查询当前扫描目标。" />}
    {state.isPending && <p className="wb-empty" role="status">正在读取运行详情…</p>}
    {run && <>
      {trace && <WorkflowFormulaTraceDialog client={client} run={run} initialResult={trace.result}
        onClose={() => setTrace(undefined)} />}
      <Box component="dl" sx={{ ...sectionContent, m: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
        <RunFact label="运行 ID" value={run.runId} mono />
        <RunFact label="样品 ID" value={run.sample.sampleId} mono />
        <RunFact label="已发布修订 ID" value={run.revision.revisionId} mono />
        <RunFact label="当前步骤" value={run.currentStep.title} />
        <RunFact label="当前状态" value={statusLabels[run.status]} />
      </Box>
      {displayWaits.length > 0 && <section aria-label="人工确认与复核">
        <div className="wb-section-head"><h2>人工确认与复核</h2></div>
        {displayWaits.map((wait, index) => {
          const roleLabel = manualRoleLabel(wait.role);
          const isCurrentActive = waitingForConfirm && activeWait?.waitId === wait.waitId && !wait.receipt;
          const isPreparation = wait.role !== 'review' && run.status === 'WaitingForPreparation';
          return (
            <Box
              component="section"
              aria-label={`${wait.nodeTitle} · ${roleLabel}`}
              key={wait.waitId}
              sx={{ ...sectionContent, borderTop: index > 0 ? 1 : 0, borderColor: 'divider' }}
            >
              <Typography variant="h3">
                {wait.nodeTitle} · {roleLabel}{wait.receipt ? ' · 已确认' : ''}
              </Typography>
              {isCurrentActive ? (
                <WaitActionForm
                  key={wait.waitId}
                  client={client}
                  runId={run.runId}
                  wait={wait}
                  isPreparation={isPreparation}
                  target={target.data?.target}
                  targetLoading={target.isPending || target.isError}
                />
              ) : (
                <>
                  <Typography sx={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{wait.instruction}</Typography>
                  {wait.receipt && (
                    <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
                      <RunFact label="确认阶段" value={roleLabel} />
                      <RunFact label="操作员" value={wait.receipt.operatorName} />
                      <RunFact label="确认时间" value={dateFormat.format(new Date(wait.receipt.confirmedAtUtc))} />
                      {wait.receipt.sampleInput?.fields.map(({ name, value, unit }) => (
                        <RunFact key={name} label={name} value={unit ? `${value} ${unit}` : String(value)} />
                      ))}
                    </Box>
                  )}
                </>
              )}
            </Box>
          );
        })}
      </section>}
      {(run.scan || run.status === 'PendingScan') && <section aria-label="可见光扫描">
        <div className="wb-section-head"><h2>可见光扫描</h2></div>
        {run.scan ? <ScanProgress scan={run.scan} /> : <ScanStart client={client} run={run} target={target.data?.target} />}
      </section>}
      {(run.scan?.output || completed || run.status === 'CalculationNeedsAttention' || (run.calculations?.length ?? 0) > 0) && <section aria-label="计算与登记结果">
        <div className="wb-section-head"><h2>计算与登记结果</h2></div>
        {results.data ? <RegisteredResults record={results.data} openTrace={(result) => setTrace({ result })} /> : <>
          {(run.calculations?.length ?? 0) > 0 && <CalculationSteps calculations={run.calculations!} />}
          <Box sx={sectionContent}>
            <WorkflowError error={results.error} fallback="无法读取已登记的正式结果。" />
            {run.status === 'CalculationNeedsAttention' && !(run.calculations?.some((c) => c.failureCode || c.reason))
              ? <Alert severity="warning" role="status">
                  {run.result?.reason ?? statusLabels[run.status]}
                  {run.result?.calculationId ? ` (计算 ID: ${run.result.calculationId})` : ''}
                </Alert>
              : run.status !== 'CalculationNeedsAttention' && !results.error && <Alert severity="info" role="status">
                  {completed ? '正在读取已登记结果…' : statusLabels[run.status]}
                </Alert>}
          </Box>
        </>}
      </section>}
    </>}
  </div>;
}
