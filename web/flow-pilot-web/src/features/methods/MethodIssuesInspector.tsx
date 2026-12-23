import { useId, type ReactNode, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import Typography from '@mui/material/Typography';
import { ValidationSummary, type FormIssue } from '../../shared/ui/forms/ValidationSummary';
import type { ChainKey } from './processing/processingChains';

export interface MethodEditorIssue extends FormIssue {
  /** Resolve an indexed server diagnostic to this stable editor identity before rendering it. */
  target?: {
    kind: 'row' | 'column' | 'step' | 'wavelength' | 'ramp' | 'displayColumn' | 'replicates';
    id: string;
    field: string;
  };
}

export type MethodIssueLocation = Pick<MethodEditorIssue, 'path' | 'target'>;

type Identified = { id: string };
type SampleIssueTemplate = {
  rows: readonly Identified[];
  columns: readonly Identified[];
  display?: { columns?: readonly { columnId?: string | null }[] | null } | null;
};

export function resolveMethodIssueTarget(
  path: string,
  samples: SampleIssueTemplate | null | undefined,
  processing: Record<ChainKey, readonly Identified[]> | null | undefined,
  wavelengths?: readonly Identified[],
  rampRows?: readonly Identified[],
): MethodEditorIssue['target'] {
  if (path === 'configuration.sampleTemplate.replicatesPerSample') {
    return { kind: 'replicates', id: 'replicatesPerSample', field: 'replicatesPerSample' };
  }
  const displayColumn = /^configuration\.sampleTemplate\.display\.columns\[(\d+)\](?:\.(.+))?$/u.exec(path);
  if (displayColumn) {
    const columnId = samples?.display?.columns?.[Number(displayColumn[1])]?.columnId?.trim();
    return columnId ? { kind: 'displayColumn', id: columnId, field: displayColumn[2] ?? 'columnId' } : undefined;
  }
  const ramp = /^configuration\.ramp\[(\d+)\]\.(.+)$/u.exec(path);
  if (ramp) {
    const row = rampRows?.[Number(ramp[1])];
    return row ? { kind: 'ramp', id: row.id, field: ramp[2] === 'id' ? 'startTemperatureC' : ramp[2] } : undefined;
  }
  const wavelength = /^configuration\.wavelengths\[(\d+)\](?:\.(.+))?$/u.exec(path);
  if (wavelength) {
    const row = wavelengths?.[Number(wavelength[1])];
    return row ? { kind: 'wavelength', id: row.id, field: wavelength[2] ?? 'wavelengthNm' } : undefined;
  }
  const sample = /^configuration\.sampleTemplate\.(rows|columns)\[(\d+)\](?:\.(.+))?$/u.exec(path);
  if (sample) {
    const kind = sample[1] === 'rows' ? 'rows' : 'columns';
    const item = samples?.[kind][Number(sample[2])];
    return item ? { kind: kind === 'rows' ? 'row' : 'column', id: item.id, field: sample[3] ?? '' } : undefined;
  }
  const step = /^configuration\.processing\.(preProcessChain|postProcessChain)\[(\d+)\](?:\.(.+))?$/u.exec(path);
  if (step) {
    const chain = step[1] === 'preProcessChain' ? 'preProcessChain' : 'postProcessChain';
    const item = processing?.[chain][Number(step[2])];
    return item ? { kind: 'step', id: item.id, field: step[3] ?? '' } : undefined;
  }
}

export function methodIssueAnchor(issue: Pick<MethodEditorIssue, 'target' | 'path'>): string {
  const target = issue.target;
  return target ? JSON.stringify([target.kind, target.id, target.field]) : issue.path;
}

export type SampleDockTab = 'preview' | 'inspector' | 'issues';

export function MethodIssuesInspector({
  issues,
  onLocate,
  canLocate,
  preview,
  samples,
}: {
  issues: readonly MethodEditorIssue[];
  onLocate: (issue: MethodEditorIssue) => void;
  canLocate: (issue: MethodEditorIssue) => boolean;
  preview?: ReactNode;
  samples?: { tab: SampleDockTab; onTabChange: (tab: SampleDockTab) => void; inspectorRef: Ref<HTMLDivElement> };
}) {
  const { t } = useTranslation('methods');
  const id = useId();
  const issuesLabel = t('issues.label', { count: issues.length });
  const issueList = issues.length === 0
    ? <Typography variant="body2" color="text.secondary">{t('issues.none')}</Typography>
    : <ValidationSummary issues={issues} onLocate={onLocate} canLocate={canLocate} />;

  return (
    <Box component="aside" aria-label={t('issues.inspectorLabel')} sx={{
      width: { xs: '100%', sm: 260, lg: 300 }, flexShrink: 0, minHeight: 0, overflow: samples ? 'hidden' : 'auto',
      borderInlineStart: { sm: '1px solid var(--wb-rule)' }, borderTop: { xs: '1px solid var(--wb-rule)', sm: 0 },
      bgcolor: 'var(--wb-subtle)',
      ...(samples ? { display: 'flex', flexDirection: 'column' } : { p: 'var(--wb-inset)' }),
    }}>
      {samples ? <>
        <Tabs aria-label={t('issues.sampleTabsLabel')} value={samples.tab} variant="fullWidth"
          onChange={(_, tab: SampleDockTab) => samples.onTabChange(tab)}
          sx={{ flexShrink: 0, minHeight: 36, borderBottom: '1px solid var(--wb-rule)',
            '& .MuiTab-root': { minHeight: 36, minWidth: 0, px: 1 } }}>
          <Tab id={`${id}-preview-tab`} aria-controls={`${id}-preview`} value="preview" label={t('issues.previewTab')} />
          <Tab id={`${id}-inspect-tab`} aria-controls={`${id}-inspect`} value="inspector" label={t('issues.inspectorTab')} />
          <Tab id={`${id}-issues-tab`} aria-controls={`${id}-issues`} value="issues" label={issuesLabel} />
        </Tabs>
        <Box sx={{ minHeight: 0, flex: '1 1 auto', overflow: 'auto', p: 'var(--wb-inset)' }}>
          <div id={`${id}-preview`} role="tabpanel" aria-labelledby={`${id}-preview-tab`} hidden={samples.tab !== 'preview'} tabIndex={0}>
            {samples.tab === 'preview' && (preview ?? <Typography variant="body2" color="text.secondary">{t('issues.noPreview')}</Typography>)}
          </div>
          <div id={`${id}-inspect`} role="tabpanel" aria-labelledby={`${id}-inspect-tab`}
            hidden={samples.tab !== 'inspector'} ref={samples.inspectorRef} />
          <div id={`${id}-issues`} role="tabpanel" aria-labelledby={`${id}-issues-tab`}
            hidden={samples.tab !== 'issues'}>{issueList}</div>
        </Box>
      </> : <>
        {preview}
        <Typography component="h2" variant="body2" sx={{ fontWeight: 600, mb: 1 }}>{issuesLabel}</Typography>
        {issueList}
      </>}
    </Box>
  );
}
