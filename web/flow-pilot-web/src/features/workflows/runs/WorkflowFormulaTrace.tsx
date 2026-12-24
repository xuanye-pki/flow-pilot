import { FormTextField } from '../../../shared/ui/form';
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
import Typography from '@mui/material/Typography';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError, ProtocolError } from '../../../infrastructure/http/apiError';
import { i18n } from '../../../shared/i18n';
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
const statusKey = (status: string) => {
  switch (status) {
    case 'Pending': return 'trace.status.Pending' as const;
    case 'PendingCalculation': return 'trace.status.PendingCalculation' as const;
    case 'Completed': return 'trace.status.Completed' as const;
    case 'NeedsAttention': return 'trace.status.NeedsAttention' as const;
    case 'Failed': return 'trace.status.Failed' as const;
    default: return undefined;
  }
};

function TraceError({ error, title, retry }: { error: unknown; title: string; retry: () => void }) {
  const { t } = useTranslation('workflows');
  return <Alert severity="error" action={<Button color="inherit" size="small" onClick={retry}>{t('trace.retry')}</Button>}>
    {error instanceof ApiError || error instanceof ProtocolError
      ? t('trace.errorWithDetail', { title, message: error.message })
      : t('trace.errorFallback', { title })}
  </Alert>;
}

function VersionFacts({ version }: { version: WorkflowFormulaTrace['frozenVersion'] }) {
  const { t } = useTranslation('workflows');
  return <Box component="dl" sx={factsStyle}>
    <dt>{t('trace.processor')}</dt><dd>{version.processorId} · {version.processorVersion}</dd>
    <dt>{t('trace.parser')}</dt><dd>{version.parserVersion}</dd>
    <dt>{t('trace.semantics')}</dt><dd>{version.expressionSemanticsVersion}</dd>
    <dt>{t('trace.functions')}</dt><dd>{version.functions.length === 0 ? '—' :
      version.functions.map(({ name, arity, version: functionVersion }) => (
        <div key={`${name}/${arity}`}>{name}/{arity} · {functionVersion}</div>
      ))}</dd>
  </Box>;
}

function TraceEvidence({ trace, selectedStep }: {
  trace: WorkflowExecutionFormulaTrace; selectedStep?: number;
}) {
  const { t } = useTranslation('workflows');
  const { spectrum } = trace;
  const actualInputs = new Map(trace.actualInputs?.map((input) => [input.name, input]));
  const traceStatusKey = statusKey(trace.status);

  return <>
    <Box component="dl" sx={factsStyle}>
      <dt>{t('trace.node')}</dt><dd>{trace.nodeId}</dd>
      <dt>{t('trace.nodeStatus')}</dt><dd>{traceStatusKey ? t(traceStatusKey) : trace.status}</dd>
    </Box>
    <section>
      <Typography variant="h2">{t('trace.inputsHeading')}</Typography>
      <TableContainer role="region" aria-label={t('trace.inputsRegionAria')} tabIndex={0} sx={tableContainerStyle}>
        <Table size="small" aria-label={t('trace.inputsTableAria')} sx={tableStyle}>
          <TableHead><TableRow>
            <TableCell scope="col">{t('trace.colVariable')}</TableCell>
            <TableCell scope="col">{t('trace.colType')}</TableCell>
            <TableCell scope="col">{t('trace.colSource')}</TableCell>
            <TableCell scope="col">{t('trace.colUnit')}</TableCell>
            <TableCell scope="col" align="right">{t('trace.colActualValue')}</TableCell>
          </TableRow></TableHead>
          <TableBody>
            <TableRow>
              <TableCell component="th" scope="row">[{spectrum.name}]</TableCell>
              <TableCell>{spectrum.type === 'spectrum' ? t('trace.typeSpectrum') : spectrum.type}</TableCell>
              <TableCell>{t('trace.sourceNode')}<code>{spectrum.sourceNodeId}</code><br />{t('trace.sourcePort')}<code>{spectrum.sourcePortId}</code></TableCell>
              <TableCell>{spectrum.unit}</TableCell>
              <TableCell align="right">—</TableCell>
            </TableRow>
            {trace.sampleFields.map((field) => {
              const actual = actualInputs.get(field.name);
              return <TableRow key={field.name}>
                <TableCell component="th" scope="row">[{field.name}]</TableCell>
                <TableCell>{field.type === 'number' ? t('trace.typeNumber') : field.type}</TableCell>
                <TableCell>{field.source === 'sampleRow' ? t('trace.sourceSampleRow') : field.source} · {field.fieldName}</TableCell>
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
        <Typography color="text.secondary">{t('trace.inputsNotAccepted')}</Typography>}
    </section>
    <section>
      <Typography variant="h2">{t('trace.stepsHeading')}</Typography>
      <TableContainer role="region" aria-label={t('trace.stepsRegionAria')} tabIndex={0} sx={tableContainerStyle}>
        <Table size="small" aria-label={t('trace.stepsTableAria')} sx={tableStyle}>
          <TableHead><TableRow>
            <TableCell scope="col" align="right">{t('trace.colStep')}</TableCell>
            <TableCell scope="col">{t('trace.colName')}</TableCell>
            <TableCell scope="col">{t('trace.colExpression')}</TableCell>
            <TableCell scope="col">{t('trace.colStepUnit')}</TableCell>
            <TableCell scope="col">{t('trace.colPurpose')}</TableCell>
          </TableRow></TableHead>
          <TableBody>{trace.steps.map((step, index) => (
            <TableRow key={step.name} selected={selectedStep === index + 1}
              aria-current={selectedStep === index + 1 ? 'true' : undefined}>
              <TableCell align="right">{index + 1}</TableCell>
              <TableCell component="th" scope="row" sx={typography.code}>{step.name}</TableCell>
              <TableCell sx={{ ...typography.code, whiteSpace: 'pre-wrap' }}>{step.expression}</TableCell>
              <TableCell>{!step.unit || (trace.formatVersion === 1 && step.unit === '1') ? '—' : step.unit}</TableCell>
              <TableCell>{selectedStep === index + 1 ? t('trace.purposeSelectedResult') : step.registerResult ? t('trace.purposeRegistered') : t('trace.purposeIntermediate')}</TableCell>
            </TableRow>
          ))}</TableBody>
        </Table>
      </TableContainer>
    </section>
    <section>
      <Typography variant="h2">{t('trace.versionHeading')}</Typography>
      <Box component="dl" sx={factsStyle}>
        <dt>FormulaRevision</dt><dd>{trace.formulaRevision}</dd>
        <dt>{t('trace.snapshotFormat')}</dt><dd>{trace.formatVersion}</dd>
        <dt>{t('trace.numericPolicy')}</dt><dd>{trace.numericPolicy}</dd>
      </Box>
      <Typography variant="h3" sx={{ mt: 1 }}>{t('trace.frozenVersion')}</Typography>
      <VersionFacts version={trace.frozenVersion} />
      <Typography variant="h3" sx={{ mt: 1 }}>{t('trace.executedVersions')}</Typography>
      {trace.executedVersions?.length ? trace.executedVersions.map((version, index) => (
        <Box key={index} sx={{ mt: 1, borderTop: 1, borderColor: 'divider' }}>
          <Typography variant="subtitle2">{t('trace.executedStep', { index: index + 1, name: trace.steps[index]?.name })}</Typography>
          <VersionFacts version={version} />
        </Box>
      )) : <Typography color="text.secondary">{t('trace.noExecutedVersions')}</Typography>}
    </section>
  </>;
}

const nodeKey = (id: string) => `node:${id}`;
const resultKey = ({ calculationId, stepNumber }: WorkflowRegisteredStep) => `result:${calculationId}:${stepNumber}`;

export function WorkflowFormulaTraceDialog({ client, run, initialResult, onClose }: {
  client: WorkflowRunClient; run: WorkflowRun; initialResult?: WorkflowRegisteredStep; onClose: () => void;
}) {
  const { t } = useTranslation('workflows');
  const titleId = useId();
  const selectorId = useId();
  const [selected, setSelected] = useState(() => initialResult ? resultKey(initialResult) : undefined);
  const revisionId = run.revision.revisionId;
  const revision = useQuery({
    queryKey: ['workflow', 'chianti', 'formula-trace-nodes', revisionId],
    queryFn: async ({ signal }) => {
      const published = await client.getRevision(revisionId, signal);
      if (published.revisionId !== revisionId) throw new ProtocolError(i18n.t('workflows:trace.revisionMismatch'));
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
          throw new ProtocolError(i18n.t('workflows:trace.resultMismatch'));
        }
        return evidence;
      }
      if (!node) throw new ProtocolError(i18n.t('workflows:trace.noTargetSelected'));
      const evidence = await client.getNodeFormulaTrace(run.runId, node.id, signal);
      if (evidence.nodeId !== node.id) throw new ProtocolError(i18n.t('workflows:trace.nodeMismatch'));
      return evidence;
    },
    retry: false,
    refetchInterval: node && run.status !== 'Completed' ? 2000 : false,
  });

  return <Dialog open onClose={onClose} aria-labelledby={titleId} maxWidth="md" fullWidth>
    <DialogTitle id={titleId}>{t('trace.dialogTitle')}</DialogTitle>
    <DialogContent dividers sx={{ display: 'grid', gridTemplateColumns: 'minmax(0, 1fr)', gap: `${spacing.panelPadding}px` }}>
      {revision.isPending && <Typography role="status">{t('trace.loadingNodes')}</Typography>}
      {revision.isError && <TraceError error={revision.error} title={t('trace.loadNodesError')}
        retry={() => void revision.refetch()} />}
      {revision.isSuccess && nodes.length === 0 && results.length === 0 && <Typography>{t('trace.noNodes')}</Typography>}
      {(nodes.length > 0 || results.length > 0) && <FormTextField id={selectorId} select label={t('trace.targetLabel')}
        value={node || result ? selection : ''}
        slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}
        onChange={(event) => setSelected(event.target.value)}>
        <option value="">{t('trace.targetPlaceholder')}</option>
        {nodes.length > 0 && <optgroup label={t('trace.groupNodes')}>
          {nodes.map(({ id, title }) => <option key={id} value={nodeKey(id)}>{title} · {id}</option>)}
        </optgroup>}
        {results.length > 0 && <optgroup label={t('trace.groupResults')}>
          {results.map((item) => <option key={resultKey(item)} value={resultKey(item)}>
            {t('trace.resultOption', {
              name: item.variableName,
              nodeId: item.calculationNodeId,
              step: item.stepNumber,
              calculationId: item.calculationId,
            })}
          </option>)}
        </optgroup>}
      </FormTextField>}
      {(result || (node && !revision.isError)) && (trace.isError ?
        <TraceError error={trace.error} title={t('trace.traceUnavailable')} retry={() => void trace.refetch()} /> :
        trace.isPending ? <Typography role="status">{t('trace.loadingTrace')}</Typography> :
        <TraceEvidence trace={trace.data} selectedStep={result?.stepNumber} />)}
    </DialogContent>
    <DialogActions><Button onClick={onClose}>{t('trace.close')}</Button></DialogActions>
  </Dialog>;
}
