import { useRef, useState } from 'react';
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
import type { WorkflowColourResult, WorkflowRun, WorkflowRunClient, WorkflowRunSummary, WorkflowScanTarget } from './workflowRunClient';

const samplesKey = ['samples'] as const;
const revisionsKey = ['workflow', 'chianti', 'revisions'] as const;
const runsKey = ['workflow', 'chianti', 'runs'] as const;
const runKey = (runId: string) => [...runsKey, runId] as const;
const resultKey = (runId: string) => [...runKey(runId), 'result'] as const;
const scanTargetKey = ['workflow', 'chianti', 'scan-target'] as const;

const statusLabels: Record<WorkflowRun['status'], string> = {
  WaitingForPreparation: '等待制样确认',
  PendingScan: '扫描步骤',
  ScanNeedsAttention: '扫描待处置',
  PendingCalculation: '正在计算色强',
  CalculationNeedsAttention: '色强待处置',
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
        <Table size="small" aria-label={history ? '色强结果历史' : '工作流运行记录'}>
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

function PreparationForm({ client, run, target, targetLoading }: {
  client: WorkflowRunClient;
  run: WorkflowRun;
  target: WorkflowScanTarget | null | undefined;
  targetLoading: boolean;
}) {
  const query = useQueryClient();
  const [operatorName, setOperatorName] = useState('');
  const pending = useRef<{ operatorName: string; responseKey: string } | null>(null);
  const confirmation = useMutation({
    mutationFn: ({ operatorName, responseKey, instrumentId }: NonNullable<typeof pending.current> & { instrumentId?: string }) =>
      client.confirm(run.runId, run.preparation.waitId, responseKey, operatorName, instrumentId),
    onSettled: async () => {
      await Promise.all([
        query.invalidateQueries({ queryKey: runKey(run.runId) }),
        query.invalidateQueries({ queryKey: runsKey, exact: true }),
        query.invalidateQueries({ queryKey: scanTargetKey }),
      ]);
    },
  });
  return <Box sx={sectionContent}>
    <Alert severity="warning" role="status">等待操作员确认制样</Alert>
    <Typography sx={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{run.preparation.instruction}</Typography>
    {targetLoading ? <Typography>正在查询扫描目标…</Typography> : <InstrumentLabel target={target} />}
    <Box component="form" sx={actions} onSubmit={(event) => {
      event.preventDefault();
      const name = operatorName.trim();
      if (!name || targetLoading || confirmation.isPending) return;
      if (pending.current?.operatorName !== name) {
        pending.current = { operatorName: name, responseKey: crypto.randomUUID() };
      }
      confirmation.mutate({ ...pending.current, instrumentId: target?.instrumentId });
    }}>
      <TextField label="操作员姓名" slotProps={textLimit} value={operatorName} disabled={confirmation.isPending}
        onChange={(event) => setOperatorName(event.target.value)} />
      <Button type="submit" variant="contained" disabled={!operatorName.trim() || targetLoading || confirmation.isPending}>
        {target ? '确认制样并扫描' : '确认制样'}
      </Button>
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
  return <Box sx={sectionContent}>
    <Alert severity="info" role="status">等待确认扫描目标</Alert>
    <InstrumentLabel target={target} />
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
      <RunFact label="扫描参数" value={`${parameters.startNm} → ${parameters.endNm} nm · 间隔 ${parameters.intervalNm} nm · 速度码 ${parameters.speedCode}`} />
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

function ColourResult({ result }: { result: WorkflowColourResult }) {
  const { input } = result;
  return <Box sx={sectionContent}>
    <Alert severity="success" role="status">已登记色强结果</Alert>
    <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
      <RunFact label="色强（未舍入）" value={String(result.value)} mono />
      <RunFact label="实际光程" value={input.pathLengthMm + ' mm'} />
      <RunFact label="归一化光程" value={result.referencePathLengthMm + ' mm'} />
      <RunFact label="算法版本" value={result.algorithmVersion} mono />
      <RunFact label="计算 ID" value={result.calculationId} mono />
      <RunFact label="输入原谱 Artifact ID" value={input.artifactId} mono />
      <RunFact label="输入原谱 SHA-256" value={input.contentSha256} mono />
    </Box>
    <TableContainer>
      <Table size="small" aria-label="计算使用的吸光度">
        <TableHead><TableRow>
          <TableCell scope="col">波长（nm）</TableCell>
          <TableCell scope="col" align="right">吸光度</TableCell>
          <TableCell scope="col" align="right">归一化吸光度</TableCell>
        </TableRow></TableHead>
        <TableBody>{result.readings.map((reading) => <TableRow key={reading.wavelengthNm}>
          <TableCell component="th" scope="row">{reading.wavelengthNm}</TableCell>
          <TableCell align="right" sx={typography.code}>{String(reading.absorbance)}</TableCell>
          <TableCell align="right" sx={typography.code}>{String(reading.normalizedAbsorbance)}</TableCell>
        </TableRow>)}</TableBody>
      </Table>
    </TableContainer>
  </Box>;
}

export function WorkflowRunDetails({ client, runId }: { client: WorkflowRunClient; runId: string }) {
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
  const receipt = run?.preparation.receipt;
  const completed = run?.status === 'Completed';
  const result = useQuery({
    queryKey: resultKey(runId), queryFn: ({ signal }) => client.getResult(runId, signal),
    enabled: completed, staleTime: Infinity,
  });
  const needsTarget = !!run && !run.scan && (run.status === 'WaitingForPreparation' || run.status === 'PendingScan');
  const target = useQuery({
    queryKey: scanTargetKey,
    queryFn: ({ signal }) => client.getScanTarget(signal),
    enabled: needsTarget,
    refetchInterval: needsTarget ? 2000 : false,
  });

  return <div className="wb-workspace">
    <header className="wb-workspace-heading">
      <div><h1>{run?.sample.name ?? '工作流运行详情'}</h1>
        {run && <p>{run.workflowTitle} · V{run.revision.revisionNumber}</p>}
      </div>
      <Button variant="outlined" disabled={state.isFetching || result.isFetching}
        onClick={() => void Promise.all([
          state.refetch(), needsTarget ? target.refetch() : undefined, completed ? result.refetch() : undefined,
        ])}>刷新状态</Button>
    </header>
    <WorkflowError error={state.error} fallback="无法读取运行详情。" />
    {needsTarget && <WorkflowError error={target.error} fallback="无法查询当前扫描目标。" />}
    {state.isPending && <p className="wb-empty" role="status">正在读取运行详情…</p>}
    {run && <>
      <Box component="dl" sx={{ ...sectionContent, m: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
        <RunFact label="运行 ID" value={run.runId} mono />
        <RunFact label="样品 ID" value={run.sample.sampleId} mono />
        <RunFact label="已发布修订 ID" value={run.revision.revisionId} mono />
        <RunFact label="当前步骤" value={run.currentStep.title} />
      </Box>
      <section aria-label="制样确认">
        <div className="wb-section-head"><h2>制样确认</h2></div>
        {run.status === 'WaitingForPreparation'
          ? <PreparationForm key={run.preparation.waitId} client={client} run={run}
              target={target.data?.target} targetLoading={target.isPending || target.isError} />
          : <Box sx={sectionContent}>
              {receipt && <Typography color="text.secondary">
                {receipt.operatorName} · {dateFormat.format(new Date(receipt.confirmedAtUtc))} 已确认制样
              </Typography>}
            </Box>}
      </section>
      {(run.scan || run.status === 'PendingScan') && <section aria-label="可见光扫描">
        <div className="wb-section-head"><h2>可见光扫描</h2></div>
        {run.scan ? <ScanProgress scan={run.scan} /> : <ScanStart client={client} run={run} target={target.data?.target} />}
      </section>}
      {run.scan?.output && <section aria-label="色强结果">
        <div className="wb-section-head"><h2>色强结果</h2></div>
        {result.data ? <ColourResult result={result.data} /> : <Box sx={sectionContent}>
          <WorkflowError error={result.error} fallback="无法读取已登记的色强结果。" />
          {run.status === 'CalculationNeedsAttention'
            ? <Alert severity="warning" role="status">{run.result?.reason ?? statusLabels[run.status]}</Alert>
            : !result.error && <Alert severity="info" role="status">
                {completed ? '正在读取已登记结果…' : statusLabels[run.status]}
              </Alert>}
        </Box>}
      </section>}
    </>}
  </div>;
}
