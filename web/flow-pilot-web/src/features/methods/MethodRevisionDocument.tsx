import { useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { getActiveLocale } from '../../shared/i18n';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Chip from '@mui/material/Chip';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableRow from '@mui/material/TableRow';
import Typography from '@mui/material/Typography';
import { useQuery } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import { typography } from '../../shared/tokens/designTokens';
import type { MethodApiClient } from './methodApi';
import { MethodSampleDisplayWorkspace } from './MethodSampleDisplayWorkspace';
import { MethodSampleInfoSection } from './MethodSampleInfoSection';
import { methodTypeLabel } from './methodTypes';

const formatRevisionDate = (value: string) =>
  new Intl.DateTimeFormat(getActiveLocale(), { dateStyle: 'short', timeStyle: 'medium' }).format(new Date(value));

export interface MethodRevisionDocumentProps {
  revisionId: string;
  api: MethodApiClient;
}

export function MethodRevisionDocument({ revisionId, api }: MethodRevisionDocumentProps) {
  const { t } = useTranslation('methods');
  const revQuery = useQuery({
    queryKey: ['methods', 'revision', revisionId],
    queryFn: () => api.getRevision(revisionId),
  });
  const [formatRevisionId, setFormatRevisionId] = useState<string>();
  const formatButton = useRef<HTMLButtonElement>(null);
  const restoreFormatFocus = useRef(false);

  useLayoutEffect(() => {
    if (restoreFormatFocus.current && !formatRevisionId && !revQuery.isPending) {
      restoreFormatFocus.current = false;
      formatButton.current?.focus();
    }
  }, [formatRevisionId, revQuery.isPending]);

  if (revQuery.isPending) {
    return (
      <Box sx={{ p: 'var(--wb-workspace-inset)' }}>
        <Typography role="status" color="text.secondary">
          {t('revision.loading')}
        </Typography>
      </Box>
    );
  }

  if (revQuery.isError || !revQuery.data) {
    return (
      <Stack spacing={1.5} sx={{ p: 'var(--wb-workspace-inset)', alignItems: 'flex-start' }}>
        <Alert severity="error">
          {t('revision.loadError', { message: revQuery.error instanceof ApiError ? revQuery.error.message : t('revision.serverUnreachable') })}
        </Alert>
        <Button variant="outlined" onClick={() => void revQuery.refetch()}>
          {t('common.retry')}
        </Button>
      </Stack>
    );
  }

  const revision = revQuery.data;
  const p = revision.parameters;
  const publication = revision.publication;
  const configuration = revision.configuration ?? publication?.configuration;
  const sampleTemplate = configuration?.sampleTemplate;
  const changer = configuration?.accessories?.linearCellChanger;
  const cellSlots = changer?.enabled ? changer.enabledSlots : undefined;

  if (sampleTemplate && formatRevisionId === revisionId) {
    return <MethodSampleDisplayWorkspace key={revisionId} active frozenRevision={revision.revisionNumber}
      methodName={revision.methodName} methodType={configuration.methodType}
      template={sampleTemplate} cellSlots={cellSlots}
      onClose={() => { restoreFormatFocus.current = true; setFormatRevisionId(undefined); }} />;
  }

  const speedDisplay = !p ? '' : `${p.scanSpeedCode} · ${revision.scanSpeedNmPerMin} nm/min`;
  const modeDisplay = !p ? '' : p.measurementMode === 'Absorbance'
    ? t('revision.modeAbsorbance')
    : p.measurementMode === 'PercentTransmittance'
      ? t('revision.modeTransmittance')
      : p.measurementMode;

  const formatProcessingSummary = (processing: typeof configuration extends infer T ? T extends { processing?: infer P } ? P : never : never): string => {
    if (!processing || typeof processing !== 'object') return String(processing ?? '');
    const summarizeChain = (title: string, steps: ReadonlyArray<Record<string, unknown>> | undefined) => {
      if (!steps?.length) return [];
      return steps.map((step, index) => {
        const type = String(step.type ?? '');
        const name = typeof step.name === 'string' && step.name.trim() ? step.name.trim() : type;
        const status = step.enabled === false ? 'disabled' : 'enabled';
        const eq = step.equation as {
          text?: string;
          equationResult?: { columnName?: string; unit?: string | null; decimalSetting?: { mode?: string; significantFigure?: number; decimalPlace?: number } | null } | null;
          condition?: { targetVariable?: string | null; operator?: string; value1?: string | null; value2?: string | null; trueAction?: { actionType?: string; extra?: string | null; fillColor?: string | null }; falseAction?: { actionType?: string; extra?: string | null; fillColor?: string | null } } | null;
        } | undefined;
        const parts = [`${title} #${index + 1}: ${name} (${status})`];
        if (eq?.text) parts.push(`Formula: ${eq.text}`);
        if (eq?.equationResult?.columnName) {
          const ds = eq.equationResult.decimalSetting;
          const precision = ds
            ? ds.mode === 'SignificantFigure' ? `${ds.significantFigure} sf` : `${ds.decimalPlace} dp`
            : '';
          parts.push(`Column: ${eq.equationResult.columnName}${eq.equationResult.unit ? ` (${eq.equationResult.unit})` : ''}${precision ? `, ${precision}` : ''}`);
        }
        if (eq?.condition?.targetVariable) {
          const rangeText = eq.condition.operator === 'Between' || eq.condition.operator === 'NotBetween'
            ? `${eq.condition.value1 ?? ''}..${eq.condition.value2 ?? ''}`
            : (eq.condition.value1 ?? '');
          const trueAct = eq.condition.trueAction?.actionType && eq.condition.trueAction.actionType !== 'None'
            ? ` → ${eq.condition.trueAction.actionType}${eq.condition.trueAction.extra ? `(${eq.condition.trueAction.extra})` : ''}`
            : '';
          parts.push(`If ${eq.condition.targetVariable} ${eq.condition.operator} ${rangeText}${trueAct}`);
        }
        return parts.join(' | ');
      });
    };
    const pObj = processing as { preProcessChain?: Array<Record<string, unknown>>; postProcessChain?: Array<Record<string, unknown>> };
    const lines = [
      ...summarizeChain('Pre', pObj.preProcessChain),
      ...summarizeChain('Post', pObj.postProcessChain),
    ];
    return lines.length > 0 ? lines.join('\n') : 'None';
  };

  const rows: Array<{ label: string; value: string; mono?: boolean }> = !p || !revision.resultUnit ? [
    { label: t('revision.fields.schemaVersion'), value: String(configuration?.schemaVersion ?? t('common.unrecorded')) },
    ...Object.entries(configuration ?? {}).filter(([key]) => key !== 'schemaVersion').map(([label, value]) => ({
      label,
      value: label === 'processing'
        ? formatProcessingSummary(value as typeof configuration extends { processing?: infer P } ? P : never)
        : typeof value === 'object' ? JSON.stringify(value) : String(value),
      mono: label !== 'processing',
    })),
  ] : [
    { label: t('revision.fields.startWavelength'), value: `${p.startWavelengthNm} nm`, mono: true },
    { label: t('revision.fields.endWavelength'), value: `${p.endWavelengthNm} nm`, mono: true },
    { label: t('revision.fields.interval'), value: `${p.intervalNm} nm`, mono: true },
    { label: t('revision.fields.scanSpeed'), value: speedDisplay, mono: true },
    { label: t('revision.fields.measurementMode'), value: modeDisplay },
    { label: t('revision.fields.resultUnit'), value: revision.resultUnit },
    { label: t('revision.fields.slitBandwidth'), value: `${p.slitBandwidthNm} nm`, mono: true },
    { label: t('revision.fields.uvLamp'), value: p.uvLampEnabled ? t('revision.lampEnabled') : t('revision.lampDisabled') },
    { label: t('revision.fields.visibleLamp'), value: p.visibleLampEnabled ? t('revision.lampEnabled') : t('revision.lampDisabled') },
    { label: t('revision.fields.configuredLampSwitch'), value: p.lampSwitchWavelengthNm == null ? t('revision.notConfigured') : `${p.lampSwitchWavelengthNm} nm`, mono: p.lampSwitchWavelengthNm != null },
    {
      label: t('revision.fields.effectiveLampSwitch'),
      value: revision.effectiveLampSwitchWavelengthNm !== null && revision.effectiveLampSwitchWavelengthNm !== undefined
        ? `${revision.effectiveLampSwitchWavelengthNm} nm`
        : t('revision.singleLampInactive'),
      mono: revision.effectiveLampSwitchWavelengthNm !== null && revision.effectiveLampSwitchWavelengthNm !== undefined,
    },
    ...(publication ? [
      { label: t('revision.fields.schemaVersion'), value: String(publication.configuration.schemaVersion) },
      { label: t('revision.fields.capabilityVersion'), value: publication.capabilityVersion, mono: true },
      { label: t('revision.fields.validationVersion'), value: publication.validationVersion, mono: true },
      { label: t('revision.fields.publishedBy'), value: publication.publishedBy ?? t('common.unrecorded') },
    ] : [{ label: t('revision.fields.provenance'), value: t('revision.legacyNoProvenance') }]),
  ];

  return (
    <Box className="wb-workspace">
      <header className="wb-workspace-heading">
        <div>
          <h1>
            {revision.methodName}
            <Chip size="small" label={revision.methodCode} sx={{ ...typography.code }} />
            <Chip size="small" color="primary" variant="outlined" label={`V${revision.revisionNumber}`} />
            <Chip size="small" variant="outlined" label={t('revision.readOnlyBadge')} />
          </h1>
          <p>
            {methodTypeLabel(revision.methodType)} · {configuration?.instrumentModel ?? t('common.unrecorded')}
            <span>·</span>
            {t('revision.publishedAt', { date: formatRevisionDate(revision.publishedAtUtc) })}
            <span>·</span>
            {revision.expectedPointCount != null && t('revision.expectedPoints', { count: revision.expectedPointCount })}
          </p>
        </div>
      </header>

      <Box sx={{ flex: 1, overflow: 'auto', p: 'var(--wb-workspace-inset)', bgcolor: 'background.paper' }}>
        <Stack spacing={2} sx={{ maxWidth: 720 }}>
          <Alert severity="info">
            {t('revision.frozenNotice', { revision: revision.revisionNumber, draftVersion: revision.draftVersion })}
          </Alert>

          {revision.methodDescription && (
            <Box sx={{ p: 1.5, border: '1px solid var(--wb-rule)', borderRadius: '2px' }}>
              <Typography variant="caption" color="text.secondary">
                {t('revision.descriptionLabel')}
              </Typography>
              <Typography variant="body1">{revision.methodDescription}</Typography>
            </Box>
          )}

          <Table size="small" aria-label={t('revision.tableLabel')} sx={{ border: '1px solid var(--wb-rule)' }}>
            <TableBody>
              {rows.map((row) => (
                <TableRow key={row.label}>
                  <TableCell sx={{ width: 220, color: 'text.secondary', fontWeight: 500 }}>
                    {row.label}
                  </TableCell>
                  <TableCell sx={row.mono ? { ...typography.code } : undefined}>
                    {row.value}
                  </TableCell>
                </TableRow>
              ))}
              <TableRow>
                <TableCell sx={{ width: 220, color: 'text.secondary', fontWeight: 500 }}>
                  {t('revision.semanticDigest')}
                </TableCell>
                <TableCell sx={{ ...typography.code, wordBreak: 'break-all' }}>
                  {revision.semanticDigest}
                </TableCell>
              </TableRow>
            </TableBody>
          </Table>
        </Stack>
        {sampleTemplate && (
          <Box sx={{ mt: 2.5 }}>
            <MethodSampleInfoSection value={sampleTemplate} cellSlots={cellSlots}
              methodType={configuration.methodType} formatButtonRef={formatButton}
              onOpenFormat={() => setFormatRevisionId(revisionId)} />
          </Box>
        )}
      </Box>
    </Box>
  );
}
