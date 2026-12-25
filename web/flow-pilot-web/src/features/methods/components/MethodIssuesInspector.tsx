import { useId, type ReactNode, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import Typography from '@mui/material/Typography';
import { AlertCircle, CheckCircle2 } from 'lucide-react';
import type { FormIssue } from '../../../shared/ui/forms/ValidationSummary';
import { FormInput } from '../../../shared/ui/form';
import type { MethodSopSettings } from '../api/methodApi';
import type { ChainKey } from '../processing/processingChains';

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

export type SampleDockTab = 'preview' | 'inspector' | 'sop' | 'issues';

export interface MethodIssuesInspectorProps {
  issues: readonly MethodEditorIssue[];
  onLocate: (issue: MethodEditorIssue) => void;
  canLocate: (issue: MethodEditorIssue) => boolean;
  preview?: ReactNode;
  fallbackPreview?: ReactNode;
  tab: SampleDockTab;
  onTabChange: (tab: SampleDockTab) => void;
  inspectorRef?: Ref<HTMLDivElement>;
  inspectorActive?: boolean;
  inspectorFallback?: ReactNode;
  processingPreviewRef?: Ref<HTMLDivElement>;
  processingPreviewActive?: boolean;
  sop?: MethodSopSettings | null;
  onSopChange?: (next: MethodSopSettings | null) => void;
  readOnly?: boolean;
  /** Back-compat optional wrapper used by callers passing sample-specific dock state. */
  samples?: { tab: SampleDockTab; onTabChange: (tab: SampleDockTab) => void; inspectorRef: Ref<HTMLDivElement> };
}

export function MethodIssuesInspector({
  issues,
  onLocate,
  canLocate,
  preview,
  fallbackPreview,
  tab,
  onTabChange,
  inspectorRef,
  inspectorActive = false,
  inspectorFallback,
  processingPreviewRef,
  processingPreviewActive = false,
  sop,
  onSopChange,
  readOnly = false,
  samples,
}: MethodIssuesInspectorProps) {
  const { t } = useTranslation('methods');
  const id = useId();
  const activeTab = samples?.tab ?? tab;
  const handleTabChange = samples?.onTabChange ?? onTabChange;
  const portalRef = samples?.inspectorRef ?? inspectorRef;
  const isSamplesInspector = Boolean(samples) || inspectorActive;
  const issuesLabel = t('rightDock.tabs.issues', { count: issues.length });

  const sopTitle = sop?.title ?? '';
  const sopContent = sop?.content ?? '';

  const updateSop = (patch: Partial<MethodSopSettings>) => {
    if (!onSopChange) return;
    const nextTitle = patch.title !== undefined ? patch.title : sopTitle;
    const nextContent = patch.content !== undefined ? patch.content : sopContent;
    if (!nextTitle && !nextContent) {
      onSopChange(null);
      return;
    }
    onSopChange({
      title: nextTitle || null,
      content: nextContent || null,
    });
  };

  const issueList = (
    <Stack spacing={1.25}>
      <Typography variant="subtitle2">
        {t('rightDock.validation.heading', { count: issues.length })}
      </Typography>
      {issues.length === 0 ? (
        <Alert icon={<CheckCircle2 size={16} />} severity="success">
          {t('rightDock.validation.allPassed')}
        </Alert>
      ) : (
        issues.map((issue, idx) => {
          const locatable = canLocate(issue);
          const isWarning = issue.severity === 'warning' || issue.severity === 'info';
          const accentColor = isWarning ? 'var(--wb-warning)' : 'var(--wb-danger)';
          const bgColor = isWarning ? 'var(--wb-warning-bg)' : 'var(--wb-danger-bg)';
          return (
            <Paper
              key={`${issue.path}_${idx}`}
              variant="outlined"
              component={locatable ? 'button' : 'div'}
              type={locatable ? 'button' : undefined}
              onClick={locatable ? () => onLocate(issue) : undefined}
              sx={{
                p: 'var(--wb-inset)',
                width: '100%',
                cursor: locatable ? 'pointer' : 'default',
                textAlign: 'left',
                borderColor: accentColor,
                bgcolor: bgColor,
                font: 'inherit',
                '&:hover': locatable ? { borderColor: accentColor } : undefined,
              }}
            >
              <Stack direction="row" spacing={0.75} sx={{ alignItems: 'flex-start' }}>
                <AlertCircle
                  size={15}
                  style={{ color: accentColor, marginTop: 2, flexShrink: 0 }}
                  aria-hidden="true"
                />
                <Box sx={{ minWidth: 0 }}>
                  <Typography variant="body2" sx={{ color: accentColor, fontWeight: 500, overflowWrap: 'anywhere' }}>
                    {issue.message}
                  </Typography>
                  {locatable && (
                    <Typography variant="caption" color="text.secondary">
                      {t('rightDock.validation.jumpToField')}
                    </Typography>
                  )}
                </Box>
              </Stack>
            </Paper>
          );
        })
      )}
    </Stack>
  );

  return (
    <Box
      component="aside"
      aria-label={t('issues.inspectorLabel')}
      sx={{
        height: '100%',
        width: '100%',
        minHeight: 0,
        bgcolor: 'var(--wb-surface)',
        display: 'flex',
        flexDirection: 'column',
        overflow: 'hidden',
      }}
    >
      <Box sx={{ borderBottom: '1px solid var(--wb-rule-header)', bgcolor: 'var(--wb-subtle)', px: 0.25, flexShrink: 0 }}>
        <Tabs
          aria-label={t('issues.sampleTabsLabel')}
          value={activeTab}
          onChange={(_, next: SampleDockTab) => handleTabChange(next)}
          variant="fullWidth"
          sx={{
            minHeight: 36,
            '& .MuiTab-root': { minHeight: 36, minWidth: 0, px: 0.75, py: 0.5, fontSize: 12 },
          }}
        >
          <Tab id={`${id}-preview-tab`} aria-controls={`${id}-preview`} value="preview" label={t('rightDock.tabs.preview')} />
          <Tab id={`${id}-inspect-tab`} aria-controls={`${id}-inspect`} value="inspector" label={t('rightDock.tabs.inspector')} />
          <Tab id={`${id}-sop-tab`} aria-controls={`${id}-sop`} value="sop" label={t('rightDock.tabs.sop')} />
          <Tab id={`${id}-issues-tab`} aria-controls={`${id}-issues`} value="issues" label={issuesLabel} />
        </Tabs>
      </Box>

      <Box sx={{ flex: 1, minHeight: 0, overflowY: 'auto', p: 'var(--wb-inset)' }}>
        <div
          id={`${id}-preview`}
          role="tabpanel"
          aria-labelledby={`${id}-preview-tab`}
          hidden={activeTab !== 'preview'}
          tabIndex={0}
        >
          <div ref={processingPreviewRef} hidden={!processingPreviewActive} />
          {activeTab === 'preview' && !processingPreviewActive && (
            preview ?? fallbackPreview ?? (
              <Typography variant="body2" color="text.secondary">
                {t('issues.noPreview')}
              </Typography>
            )
          )}
        </div>

        <div
          id={`${id}-inspect`}
          role="tabpanel"
          aria-labelledby={`${id}-inspect-tab`}
          hidden={activeTab !== 'inspector'}
        >
          <div ref={portalRef} hidden={!isSamplesInspector} />
          {!isSamplesInspector && activeTab === 'inspector' && (
            <Stack spacing={1.25}>
              <Typography variant="h3">{t('rightDock.sampleInspector.heading')}</Typography>
              {inspectorFallback ?? (
                <Typography variant="body2" color="text.secondary">
                  {t('rightDock.sampleInspector.selectInSampleInfo')}
                </Typography>
              )}
            </Stack>
          )}
        </div>

        <div
          id={`${id}-sop`}
          role="tabpanel"
          aria-labelledby={`${id}-sop-tab`}
          hidden={activeTab !== 'sop'}
        >
          {activeTab === 'sop' && (
            <Stack spacing={1.5}>
              <Typography variant="h3">{t('rightDock.sop.heading')}</Typography>
              <FormInput
                label={t('rightDock.sop.titleLabel')}
                name="sopTitle"
                value={sopTitle}
                disabled={readOnly || !onSopChange}
                maxLength={200}
                onChange={(event) => updateSop({ title: event.target.value })}
              />
              <FormInput
                label={t('rightDock.sop.contentLabel')}
                name="sopContent"
                value={sopContent}
                disabled={readOnly || !onSopChange}
                multiline
                minRows={6}
                maxRows={16}
                onChange={(event) => updateSop({ content: event.target.value })}
              />
              <Typography variant="caption" color="text.secondary">
                {t('rightDock.sop.draftOnlyNote')}
              </Typography>
            </Stack>
          )}
        </div>

        <div
          id={`${id}-issues`}
          role="tabpanel"
          aria-labelledby={`${id}-issues-tab`}
          hidden={activeTab !== 'issues'}
        >
          {activeTab === 'issues' && issueList}
        </div>
      </Box>
    </Box>
  );
}
