import { useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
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
import type { WorkflowRun, WorkflowRunClient, WorkflowRunSummary } from './workflowRunClient';

const samplesKey = ['samples'] as const;
const revisionsKey = ['workflow', 'chianti', 'revisions'] as const;
const runsKey = ['workflow', 'chianti', 'runs'] as const;
const runKey = (runId: string) => [...runsKey, runId] as const;

const statusLabels: Record<WorkflowRun['status'], string> = {
  WaitingForPreparation: '等待制样确认',
  PendingScan: '待扫描',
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

    <section aria-label="运行记录">
      <div className="wb-section-head"><h2>运行记录</h2></div>
      <WorkflowError error={runs.error} fallback="无法加载运行记录。" />
      {loading && <p className="wb-empty" role="status">正在加载…</p>}
      {runs.data?.length ? <TableContainer>
        <Table size="small" aria-label="工作流运行记录">
          <TableHead><TableRow>{['样品', '修订', '状态', '启动时间'].map((label) =>
            <TableCell key={label} scope="col">{label}</TableCell>)}</TableRow></TableHead>
          <TableBody>{runs.data.map((run) => <TableRow key={run.runId}>
            <TableCell><button className="wb-cell-link" type="button"
              aria-label={'打开运行 ' + run.sample.name} onClick={() => open(run)}>{run.sample.name}</button></TableCell>
            <TableCell>V{run.revisionNumber}</TableCell>
            <TableCell>{statusLabels[run.status]}</TableCell>
            <TableCell>{dateFormat.format(new Date(run.startedAtUtc))}</TableCell>
          </TableRow>)}</TableBody>
        </Table>
      </TableContainer> : !runs.isPending && !runs.error ? <p className="wb-empty">暂无运行记录</p> : null}
    </section>
  </div>;
}

function RunFact({ label, value, mono = false }: { label: string; value: string; mono?: boolean }) {
  return <Box sx={{ overflowWrap: 'anywhere' }}>
    <Typography component="dt" variant="body2" color="text.secondary">{label}</Typography>
    <Typography component="dd" sx={{ m: 0, ...(mono ? typography.code : typography.bodyMd) }}>{value}</Typography>
  </Box>;
}

function PreparationForm({ client, run }: { client: WorkflowRunClient; run: WorkflowRun }) {
  const query = useQueryClient();
  const [operatorName, setOperatorName] = useState('');
  const pending = useRef<{ operatorName: string; responseKey: string } | null>(null);
  const confirmation = useMutation({
    mutationFn: ({ operatorName, responseKey }: NonNullable<typeof pending.current>) =>
      client.confirm(run.runId, run.preparation.waitId, responseKey, operatorName),
    onSettled: async () => {
      await Promise.all([
        query.invalidateQueries({ queryKey: runKey(run.runId) }),
        query.invalidateQueries({ queryKey: runsKey, exact: true }),
      ]);
    },
  });
  return <Box sx={sectionContent}>
    <Alert severity="warning" role="status">等待操作员确认制样</Alert>
    <Typography sx={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{run.preparation.instruction}</Typography>
    <Box component="form" sx={actions} onSubmit={(event) => {
      event.preventDefault();
      const name = operatorName.trim();
      if (!name || confirmation.isPending) return;
      if (pending.current?.operatorName !== name) {
        pending.current = { operatorName: name, responseKey: crypto.randomUUID() };
      }
      confirmation.mutate(pending.current);
    }}>
      <TextField label="操作员姓名" slotProps={textLimit} value={operatorName} disabled={confirmation.isPending}
        onChange={(event) => setOperatorName(event.target.value)} />
      <Button type="submit" variant="contained" disabled={!operatorName.trim() || confirmation.isPending}>确认制样</Button>
    </Box>
    <WorkflowError error={confirmation.error} fallback="未能确认提交结果，请刷新状态或重试。" />
  </Box>;
}

export function WorkflowRunDetails({ client, runId }: { client: WorkflowRunClient; runId: string }) {
  const state = useQuery({
    queryKey: runKey(runId), queryFn: ({ signal }) => client.get(runId, signal), staleTime: 0,
  });
  const run = state.data;
  const receipt = run?.preparation.receipt;

  return <div className="wb-workspace">
    <header className="wb-workspace-heading">
      <div><h1>{run?.sample.name ?? '工作流运行详情'}</h1>
        {run && <p>{run.workflowTitle} · V{run.revision.revisionNumber}</p>}
      </div>
      <Button variant="outlined" disabled={state.isFetching} onClick={() => void state.refetch()}>刷新状态</Button>
    </header>
    <WorkflowError error={state.error} fallback="无法读取运行详情。" />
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
          ? <PreparationForm key={run.preparation.waitId} client={client} run={run} />
          : <Box sx={sectionContent}>
              <Alert severity="info" role="status">{statusLabels[run.status]}</Alert>
              {receipt && <Typography color="text.secondary">
                {receipt.operatorName} · {dateFormat.format(new Date(receipt.confirmedAtUtc))} 已确认制样
              </Typography>}
            </Box>}
      </section>
    </>}
  </div>;
}
