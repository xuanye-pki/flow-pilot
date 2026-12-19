import type { ReactNode } from 'react';
import Box from '@mui/material/Box';
import Typography from '@mui/material/Typography';
import { ValidationSummary, type FormIssue } from '../../shared/ui/forms/ValidationSummary';
import type { ChainKey } from './processing/processingChains';

export interface MethodEditorIssue extends FormIssue {
  /** Resolve an indexed server diagnostic to this stable editor identity before rendering it. */
  target?: { kind: 'row' | 'column' | 'step' | 'wavelength' | 'ramp'; id: string; field: string };
}

export type MethodIssueLocation = Pick<MethodEditorIssue, 'path' | 'target'>;

type Identified = { id: string };
export function resolveMethodIssueTarget(
  path: string,
  samples: { rows: readonly Identified[]; columns: readonly Identified[] } | null | undefined,
  processing: Record<ChainKey, readonly Identified[]> | null | undefined,
  wavelengths?: readonly Identified[],
  rampRows?: readonly Identified[],
): MethodEditorIssue['target'] {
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

export function MethodIssuesInspector({
  issues,
  onLocate,
  canLocate,
  preview,
}: {
  issues: readonly MethodEditorIssue[];
  onLocate: (issue: MethodEditorIssue) => void;
  canLocate: (issue: MethodEditorIssue) => boolean;
  preview?: ReactNode;
}) {
  return (
    <Box component="aside" aria-label="方法检查器" sx={{
      width: { xs: '100%', sm: 260, lg: 300 }, flexShrink: 0, minHeight: 0, overflow: 'auto',
      borderInlineStart: { sm: '1px solid var(--wb-rule)' }, borderTop: { xs: '1px solid var(--wb-rule)', sm: 0 },
      p: 'var(--wb-inset)', bgcolor: 'var(--wb-subtle)',
    }}>
      {preview}
      <Typography component="h2" variant="body2" sx={{ fontWeight: 600, mb: 1 }}>
        问题 ({issues.length})
      </Typography>
      {issues.length === 0
        ? <Typography variant="body2" color="text.secondary">没有已发现的问题。</Typography>
        : <ValidationSummary issues={issues} onLocate={onLocate} canLocate={canLocate} />}
    </Box>
  );
}
