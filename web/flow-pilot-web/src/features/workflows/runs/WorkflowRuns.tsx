import { FormTextField } from '../../../shared/ui/form';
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
import Typography from '@mui/material/Typography';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../../infrastructure/http/apiError';
import { getActiveLocale, i18n } from '../../../shared/i18n';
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

const statusKeys = {
  WaitingForPreparation: 'runs.status.WaitingForPreparation',
  WaitingForReview: 'runs.status.WaitingForReview',
  PendingScan: 'runs.status.PendingScan',
  ScanNeedsAttention: 'runs.status.ScanNeedsAttention',
  PendingCalculation: 'runs.status.PendingCalculation',
  CalculationNeedsAttention: 'runs.status.CalculationNeedsAttention',
  PendingRegistration: 'runs.status.PendingRegistration',
  Completed: 'runs.status.Completed',
} as const satisfies Record<WorkflowRun['status'], string>;
const scanPhaseKeys = {
  Submitting: 'runs.scanPhase.Submitting',
  Acquiring: 'runs.scanPhase.Acquiring',
  AwaitingArtifact: 'runs.scanPhase.AwaitingArtifact',
  NeedsAttention: 'runs.scanPhase.NeedsAttention',
  HandedOff: 'runs.scanPhase.HandedOff',
} as const satisfies Record<NonNullable<WorkflowRun['scan']>['phase'], string>;
function acquisitionStateKey(state: string) {
  switch (state) {
    case 'Accepted': return 'runs.acquisitionState.Accepted' as const;
    case 'Armed': return 'runs.acquisitionState.Armed' as const;
    case 'Running': return 'runs.acquisitionState.Running' as const;
    case 'Completing': return 'runs.acquisitionState.Completing' as const;
    case 'Completed': return 'runs.acquisitionState.Completed' as const;
    case 'Interrupted': return 'runs.acquisitionState.Interrupted' as const;
    case 'Failed': return 'runs.acquisitionState.Failed' as const;
    case 'Unknown': return 'runs.acquisitionState.Unknown' as const;
    case 'Rejected': return 'runs.acquisitionState.Rejected' as const;
    default: return undefined;
  }
}
const formatDate = (value: string) => new Intl.DateTimeFormat(getActiveLocale(), { dateStyle: 'short', timeStyle: 'medium' }).format(new Date(value));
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
  const { t } = useTranslation('workflows');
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
      <h1>{t('runs.list.heading')}</h1>
      <Button variant="outlined" disabled={samples.isFetching || revisions.isFetching || runs.isFetching}
        onClick={() => void Promise.all([samples.refetch(), revisions.refetch(), runs.refetch()])}>{t('runs.list.refresh')}</Button>
    </header>

    <section aria-label={t('runs.list.startSection')}>
      <div className="wb-section-head"><h2>{t('runs.list.startSection')}</h2></div>
      <Box sx={sectionContent}>
        <Box component="form" sx={actions} onSubmit={(event) => {
          event.preventDefault();
          const name = sampleName.trim();
          if (name && !createSample.isPending) createSample.mutate(name);
        }}>
          <FormTextField label={t('runs.list.newSampleName')} value={sampleName} slotProps={textLimit}
            onChange={(event) => setSampleName(event.target.value)} />
          <Button type="submit" variant="outlined" disabled={!sampleName.trim() || createSample.isPending}>{t('runs.list.createSample')}</Button>
        </Box>
        <WorkflowError error={createSample.error} fallback={t('runs.list.createSampleError')} />
        <Box component="form" sx={actions} onSubmit={(event) => {
          event.preventDefault();
          if (selectedSample && selectedRevision && !start.isPending) {
            start.mutate({ sample: selectedSample.sampleId, revision: selectedRevision.revisionId });
          }
        }}>
          <FormTextField select label={t('runs.list.selectSample')} slotProps={nativeSelect} value={selectedSample?.sampleId ?? ''}
            onChange={(event) => setSampleId(event.target.value)}>
            <option value="">{t('runs.list.selectPlaceholder')}</option>
            {samples.data?.map((sample) => <option key={sample.sampleId} value={sample.sampleId}>
              {sample.name} · {sample.sampleId.slice(-8)}
            </option>)}
          </FormTextField>
          <FormTextField select label={t('runs.list.selectRevision')} slotProps={nativeSelect} value={selectedRevision?.revisionId ?? ''}
            onChange={(event) => setRevisionId(event.target.value)}>
            {!selectedRevision && <option value="">{t('runs.list.noRevisionOption')}</option>}
            {revisions.data?.map((revision) => <option key={revision.revisionId} value={revision.revisionId}>
              V{revision.revisionNumber} · {formatDate(revision.publishedAtUtc)}
            </option>)}
          </FormTextField>
          <Button type="submit" variant="contained"
            disabled={!selectedSample || !selectedRevision || start.isPending}>{t('runs.list.startRun')}</Button>
        </Box>
        {!revisions.isPending && !revisions.error && !selectedRevision &&
          <Alert severity="info">{t('runs.list.publishFirstInfo')}</Alert>}
        <WorkflowError error={samples.error} fallback={t('runs.list.loadSamplesError')} />
        <WorkflowError error={revisions.error} fallback={t('runs.list.loadRevisionsError')} />
        <WorkflowError error={start.error} fallback={t('runs.list.startRunError')} />
      </Box>
    </section>

    <section aria-label={history ? t('runs.list.resultsHistory') : t('runs.list.runsHistory')}>
      <Tabs value={history ? 'results' : 'runs'} aria-label={t('runs.list.tabsAria')}
        onChange={(_, value: string) => {
          setHistory(value === 'results');
          void runs.refetch();
        }}>
        <Tab value="runs" label={t('runs.list.runsHistory')} id="chianti-runs-tab" aria-controls="chianti-runs-panel" />
        <Tab value="results" label={t('runs.list.resultsHistory')} id="chianti-results-tab" aria-controls="chianti-runs-panel" />
      </Tabs>
      <div role="tabpanel" id="chianti-runs-panel" aria-labelledby={history ? 'chianti-results-tab' : 'chianti-runs-tab'}>
      <WorkflowError error={runs.error} fallback={t('runs.list.loadRunsError')} />
      {loading && <p className="wb-empty" role="status">{t('runs.list.loading')}</p>}
      {rows?.length ? <TableContainer>
        <Table size="small" aria-label={history ? t('runs.list.resultsHistory') : t('runs.list.tableRunsAria')}>
          <TableHead><TableRow>{[t('runs.list.colSample'), t('runs.list.colRevision'), t('runs.list.colStatus'), t('runs.list.colStartedAt')].map((label) =>
            <TableCell key={label} scope="col">{label}</TableCell>)}</TableRow></TableHead>
          <TableBody>{rows.map((run) => <TableRow key={run.runId}>
            <TableCell><button className="wb-cell-link" type="button"
              aria-label={history ? t('runs.list.openResultAria', { name: run.sample.name }) : t('runs.list.openRunAria', { name: run.sample.name })} onClick={() => open(run)}>{run.sample.name}</button></TableCell>
            <TableCell>V{run.revisionNumber}</TableCell>
            <TableCell>{t(statusKeys[run.status])}</TableCell>
            <TableCell>{formatDate(run.startedAtUtc)}</TableCell>
          </TableRow>)}</TableBody>
        </Table>
      </TableContainer> : !runs.isPending && !runs.error ? <p className="wb-empty">{history ? t('runs.list.emptyResults') : t('runs.list.emptyRuns')}</p> : null}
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
  const { t } = useTranslation('workflows');
  return <Typography>
    {t('runs.instrument.label')} {target
      ? <>{target.displayName ?? target.instrumentId} · {target.serialNumber}{target.isSimulated ? ` · ${t('runs.instrument.simulated')}` : ''}</>
      : t('runs.instrument.disconnected')}
  </Typography>;
}

function manualRoleLabel(role: string) {
  return role === 'review' ? i18n.t('workflows:runs.role.review') : i18n.t('workflows:runs.role.preparation');
}

function validateSampleValue(raw: string) {
  const text = raw.trim();
  if (!text) return i18n.t('workflows:runs.validation.required');
  const number = Number(text);
  if (!/^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?$/i.test(text) || !Number.isFinite(number) || number <= 0) {
    return i18n.t('workflows:runs.validation.positiveFinite');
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
  const { t } = useTranslation('workflows');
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
      {isPreparation ? t('runs.wait.waitingPreparation') : t('runs.wait.waitingReview')}
    </Alert>
    <Typography sx={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{wait.instruction}</Typography>
    {isPreparation && (targetLoading ? <Typography>{t('runs.wait.loadingTarget')}</Typography> : <InstrumentLabel target={target} />)}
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
            <FormTextField key={name} label={unit ? `${name} (${unit})` : name}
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
        <FormTextField label={t('runs.wait.operatorName')} slotProps={textLimit} value={operatorName} disabled={confirmation.isPending}
          onChange={(event) => setOperatorName(event.target.value)} />
        <Button type="submit" variant="contained" loading={confirmation.isPending}
          disabled={!operatorName.trim() || (isPreparation && targetLoading) || confirmation.isPending}>
          {isPreparation ? (target ? t('runs.wait.confirmAndScan') : t('runs.wait.confirmPreparation')) : t('runs.wait.confirmReview')}
        </Button>
      </Box>
    </Box>
    <WorkflowError error={confirmation.error} fallback={t('runs.wait.submitError')} />
  </Box>;
}

function ScanStart({ client, run, target }: {
  client: WorkflowRunClient;
  run: WorkflowRun;
  target: WorkflowScanTarget | null | undefined;
}) {
  const { t } = useTranslation('workflows');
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
    <Alert severity="info" role="status">{t('runs.scanStart.waitingTarget')}</Alert>
    <InstrumentLabel target={target} />
    {frozenMethod && (
      <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
        <RunFact label={t('runs.scanStart.frozenMethod')} value={`${frozenMethod.methodName} · V${frozenMethod.methodRevisionNumber} (${frozenMethod.methodCode})`} />
        <RunFact label={t('runs.scanStart.methodRevisionId')} value={frozenMethod.methodRevisionId} mono />
        <RunFact label={t('runs.scanStart.parameters')} value={t('runs.scanStart.parametersValue', {
          start: frozenMethod.startNm,
          end: frozenMethod.endNm,
          interval: frozenMethod.intervalNm,
          mode: frozenMethod.measurementMode,
          unit: frozenMethod.resultUnit,
        })} />
      </Box>
    )}
    {target && <Box sx={actions}>
      <Button variant="contained" disabled={scan.isPending} onClick={() => scan.mutate(target.instrumentId)}>
        {t('runs.scanStart.start')}
      </Button>
    </Box>}
    <WorkflowError error={scan.error} fallback={t('runs.scanStart.error')} />
  </Box>;
}

function isAwaitingPartialSpectrum(scan: WorkflowRun['scan']) {
  return scan?.phase === 'NeedsAttention' && scan.evidence?.coverageState === 'Partial' &&
    !scan.evidence.artifactId && scan.failureCode !== 'SpectrumIntegrityError' &&
    scan.failureCode !== 'ScanEvidenceMismatch';
}

function ScanProgress({ scan }: { scan: NonNullable<WorkflowRun['scan']> }) {
  const { t } = useTranslation('workflows');
  const { evidence, output, parameters, phase, target } = scan;
  const partialSpectrum = phase === 'NeedsAttention' && evidence?.coverageState === 'Partial' && evidence.artifactId
    ? evidence : null;
  const spectrum = output ?? partialSpectrum;
  const acqStateKey = evidence ? acquisitionStateKey(evidence.acquisitionState) : undefined;
  return <Box sx={sectionContent}>
    <Alert severity={phase === 'NeedsAttention' ? 'warning' : phase === 'HandedOff' ? 'success' : 'info'} role="status">
      {t(scanPhaseKeys[phase])}{scan.reason ? ' · ' + scan.reason : ''}
    </Alert>
    <InstrumentLabel target={target} />
    <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
      <RunFact label={t('runs.scanProgress.instrumentId')} value={target.instrumentId} mono />
      <RunFact label={t('runs.scanProgress.frozenMethod')} value={`${parameters.methodName} · V${parameters.methodRevisionNumber} (${parameters.methodCode})`} />
      <RunFact label={t('runs.scanProgress.methodRevisionId')} value={parameters.methodRevisionId} mono />
      <RunFact label={t('runs.scanProgress.parameters')} value={t('runs.scanProgress.parametersValue', {
        start: parameters.startNm,
        end: parameters.endNm,
        interval: parameters.intervalNm,
        speed: parameters.speedCode,
        mode: parameters.measurementMode,
        unit: parameters.resultUnit,
      })} />
      <RunFact label={t('runs.scanProgress.idempotencyKey')} value={scan.idempotencyKey} mono />
      {evidence && <>
        <RunFact label={t('runs.scanProgress.acquisitionId')} value={evidence.acquisitionId} mono />
        <RunFact label={t('runs.scanProgress.acquisitionState')} value={acqStateKey ? t(acqStateKey) : evidence.acquisitionState} />
        <RunFact label={t('runs.scanProgress.pointCoverage')} value={`${evidence.receivedPointCount} / ${evidence.expectedPointCount}`} />
        {evidence.operationId && <RunFact label={t('runs.scanProgress.operationId')} value={evidence.operationId} mono />}
      </>}
      {spectrum?.artifactId && <RunFact label={t('runs.scanProgress.artifactId')} value={spectrum.artifactId} mono />}
    </Box>
    {isAwaitingPartialSpectrum(scan) && <Typography color="text.secondary">{t('runs.scanProgress.verifyingPartial')}</Typography>}
    {spectrum && <Box sx={actions}>
      <Button component="a" variant="outlined" download href={`/api/acquisitions/${encodeURIComponent(spectrum.acquisitionId)}/sp`}>
        {output ? t('runs.scanProgress.downloadFull') : t('runs.scanProgress.downloadPartial')}
      </Button>
    </Box>}
  </Box>;
}

function CalculationSteps({ calculations }: { calculations: NonNullable<WorkflowRun['calculations']> }) {
  const { t } = useTranslation('workflows');
  return <Box sx={sectionContent}>
    {calculations.map((calc) => (
      <Box key={calc.nodeId} sx={{ borderTop: 1, borderColor: 'divider', pt: 1.5, '&:first-of-type': { borderTop: 0, pt: 0 } }}>
        <Typography variant="h3" sx={{ mb: 1 }}>
          {calc.nodeTitle} · {calc.status === 'Completed' ? t('runs.calculations.completed') : t('runs.calculations.needsAttention')}
        </Typography>
        <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
          <RunFact label={t('runs.calculations.config')} value={calc.configId} mono />
          {calc.pathLengthMm != null && <RunFact label={t('runs.calculations.actualPathlength')} value={`${calc.pathLengthMm} mm`} />}
          <RunFact label={t('runs.calculations.sourceNode')} value={calc.sourceNodeId} mono />
          {calc.calculationId && <RunFact label={t('runs.calculations.calculationId')} value={calc.calculationId} mono />}
        </Box>
        {(calc.failureCode || calc.reason) && (
          <Alert severity="warning" role="status" sx={{ mt: 1 }}>
            {calc.failureCode ? `${calc.failureCode} · ` : ''}{calc.reason ?? t('runs.calculations.fallbackReason')}
          </Alert>
        )}
        {calc.status === 'Completed' && calc.calculationId && (
          <Box sx={{ ...actions, mt: 1 }}>
            <Button component="a" variant="outlined" size="small" download
              href={`/api/scientific-calculations/${encodeURIComponent(calc.calculationId)}/artifact`}>
              {t('runs.calculations.downloadArtifact')}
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
  const { t } = useTranslation('workflows');
  return <Box sx={sectionContent}>
    <Alert severity="success" role="status">
      {t('runs.results.completedAlert', { count: record.results.length, time: formatDate(record.registeredAtUtc) })}
    </Alert>
    {record.confirmations.length > 0 && (
      <Box component="section" aria-label={t('runs.results.confirmationsHeading')} sx={{ borderTop: 1, borderColor: 'divider', pt: 1.5 }}>
        <Typography variant="h3" sx={{ mb: 1 }}>{t('runs.results.confirmationsHeading')}</Typography>
        <Box sx={{ display: 'grid', gap: 'var(--wb-inset)' }}>
          {record.confirmations.map((item) => (
            <Box key={item.waitId} sx={{ borderTop: 1, borderColor: 'divider', pt: 1, '&:first-of-type': { borderTop: 0, pt: 0 } }}>
              <Typography variant="subtitle2" sx={{ mb: 0.75 }}>
                {item.nodeTitle} · {manualRoleLabel(item.role)}
              </Typography>
              <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
                <RunFact label={t('runs.results.stage')} value={manualRoleLabel(item.role)} />
                <RunFact label={t('runs.results.operator')} value={item.operatorName} />
                <RunFact label={t('runs.results.confirmedAt')} value={formatDate(item.confirmedAtUtc)} />
                <RunFact label={t('runs.results.instruction')} value={item.instruction} />
                <RunFact label={t('runs.results.waitId')} value={item.waitId} mono />
                <RunFact label={t('runs.results.responseKey')} value={item.responseKey} mono />
              </Box>
            </Box>
          ))}
        </Box>
      </Box>
    )}
    {record.acquisitions.map((acq) => (
      <Box key={acq.acquisitionId} sx={{ borderTop: 1, borderColor: 'divider', pt: 1.5 }}>
        <Typography variant="h3" sx={{ mb: 1 }}>{t('runs.results.acquisitionHeading', { title: acq.scanNodeTitle })}</Typography>
        <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
          <RunFact label={t('runs.results.method')} value={`${acq.methodSnapshot.methodName ?? '-'} · V${acq.methodSnapshot.methodRevisionNumber ?? '-'}`} />
          <RunFact label={t('runs.results.methodRevisionId')} value={acq.methodSnapshot.methodRevisionId ?? '-'} mono />
          <RunFact label={t('runs.results.spectrumRange')} value={t('runs.results.spectrumRangeValue', {
            start: acq.methodSnapshot.startWavelengthNm,
            end: acq.methodSnapshot.endWavelengthNm,
            interval: acq.methodSnapshot.intervalNm,
          })} />
          <RunFact label={t('runs.results.modeAndSlit')} value={t('runs.results.modeAndSlitValue', {
            mode: acq.methodSnapshot.measurementMode,
            unit: acq.methodSnapshot.resultUnit,
            slit: acq.methodSnapshot.slitBandwidthNm ?? '-',
          })} />
          <RunFact label={t('runs.results.acquisitionId')} value={acq.acquisitionId} mono />
          <RunFact label={t('runs.results.artifactId')} value={acq.artifactId ?? '-'} mono />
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
            {t('runs.results.viewFormulaTrace', { name: variableName })}
          </Button>
        )}
        <Box component="dl" sx={{ ...sectionContent, m: 0, p: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
          <RunFact label={t('runs.results.resultValue')} value={item.result.unit && (item.result.unit !== '1' || item.stepNumber != null)
            ? `${item.result.value} ${item.result.unit}` : String(item.result.value)} mono />
          <RunFact label={t('runs.results.processingConfig')} value={`${item.config.configId} (${item.config.formulaRevision})`} mono />
          {item.input.pathLengthMm != null && item.config.referencePathLengthMm != null &&
            <RunFact label={t('runs.results.pathlengthPair')} value={`${item.input.pathLengthMm} mm / ${item.config.referencePathLengthMm} mm`} />}
          <RunFact label={t('runs.results.calculationId')} value={item.calculationId} mono />
          <RunFact label={t('runs.results.inputArtifactId')} value={item.input.artifactId} mono />
          <RunFact label={t('runs.results.inputSha')} value={item.input.contentSha256} mono />
          <RunFact label={t('runs.results.resultArtifactId')} value={item.resultManifest.artifactId} mono />
          <RunFact label={t('runs.results.resultSha')} value={item.resultManifest.contentSha256} mono />
          {item.provenance && <RunFact label={t('runs.results.attemptId')} value={item.provenance.attemptId} mono />}
        </Box>
        {item.result.readings.length > 0 && <TableContainer sx={{ mt: 1 }}>
          <Table size="small" aria-label={t('runs.results.readingsAria', { title: item.calculationNodeTitle })}>
            <TableHead><TableRow>
              <TableCell scope="col">{t('runs.results.colWavelength')}</TableCell>
              <TableCell scope="col" align="right">{t('runs.results.colAbsorbance')}</TableCell>
              <TableCell scope="col" align="right">{t('runs.results.colNormalized')}</TableCell>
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
  const { t } = useTranslation('workflows');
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
      <div><h1>{run?.sample.name ?? t('runs.details.fallbackTitle')}</h1>
        {run && <p>{run.workflowTitle} · V{run.revision.revisionNumber} · {t(statusKeys[run.status])}</p>}
      </div>
      <Box sx={actions}>
        {run && <Button variant="outlined" onClick={() => setTrace({})}>{t('runs.details.viewFormulaTrace')}</Button>}
        <Button variant="outlined" disabled={state.isFetching || results.isFetching}
          onClick={() => void Promise.all([
            state.refetch(), needsTarget ? target.refetch() : undefined, completed ? results.refetch() : undefined,
          ])}>{t('runs.details.refresh')}</Button>
      </Box>
    </header>
    <WorkflowError error={state.error} fallback={t('runs.details.loadError')} />
    {needsTarget && <WorkflowError error={target.error} fallback={t('runs.details.loadTargetError')} />}
    {state.isPending && <p className="wb-empty" role="status">{t('runs.details.loading')}</p>}
    {run && <>
      {trace && <WorkflowFormulaTraceDialog client={client} run={run} initialResult={trace.result}
        onClose={() => setTrace(undefined)} />}
      <Box component="dl" sx={{ ...sectionContent, m: 0, gridTemplateColumns: { sm: 'repeat(2, minmax(0, 1fr))' } }}>
        <RunFact label={t('runs.details.runId')} value={run.runId} mono />
        <RunFact label={t('runs.details.sampleId')} value={run.sample.sampleId} mono />
        <RunFact label={t('runs.details.revisionId')} value={run.revision.revisionId} mono />
        <RunFact label={t('runs.details.currentStep')} value={run.currentStep.title} />
        <RunFact label={t('runs.details.currentStatus')} value={t(statusKeys[run.status])} />
      </Box>
      {displayWaits.length > 0 && <section aria-label={t('runs.details.confirmationsSection')}>
        <div className="wb-section-head"><h2>{t('runs.details.confirmationsSection')}</h2></div>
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
                {wait.nodeTitle} · {roleLabel}{wait.receipt ? ` · ${t('runs.details.confirmedBadge')}` : ''}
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
                      <RunFact label={t('runs.details.stage')} value={roleLabel} />
                      <RunFact label={t('runs.details.operator')} value={wait.receipt.operatorName} />
                      <RunFact label={t('runs.details.confirmedAt')} value={formatDate(wait.receipt.confirmedAtUtc)} />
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
      {(run.scan || run.status === 'PendingScan') && <section aria-label={t('runs.details.scanSection')}>
        <div className="wb-section-head"><h2>{t('runs.details.scanSection')}</h2></div>
        {run.scan ? <ScanProgress scan={run.scan} /> : <ScanStart client={client} run={run} target={target.data?.target} />}
      </section>}
      {(run.scan?.output || completed || run.status === 'CalculationNeedsAttention' || (run.calculations?.length ?? 0) > 0) && <section aria-label={t('runs.details.resultsSection')}>
        <div className="wb-section-head"><h2>{t('runs.details.resultsSection')}</h2></div>
        {results.data ? <RegisteredResults record={results.data} openTrace={(result) => setTrace({ result })} /> : <>
          {(run.calculations?.length ?? 0) > 0 && <CalculationSteps calculations={run.calculations!} />}
          <Box sx={sectionContent}>
            <WorkflowError error={results.error} fallback={t('runs.details.loadResultsError')} />
            {run.status === 'CalculationNeedsAttention' && !(run.calculations?.some((c) => c.failureCode || c.reason))
              ? <Alert severity="warning" role="status">
                  {run.result?.reason ?? t(statusKeys[run.status])}
                  {run.result?.calculationId ? t('runs.details.calculationIdSuffix', { id: run.result.calculationId }) : ''}
                </Alert>
              : run.status !== 'CalculationNeedsAttention' && !results.error && <Alert severity="info" role="status">
                  {completed ? t('runs.details.loadingResults') : t(statusKeys[run.status])}
                </Alert>}
          </Box>
        </>}
      </section>}
    </>}
  </div>;
}
