import { Box } from '@mui/material';
import {
  CheckCircle2,
  FileEdit,
  Lock,
  ShieldCheck,
  Unlock,
  type LucideIcon,
} from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { methodTypeLabel } from '../domain/methodTypes';

// Purple is reserved for interactive accent; status uses icon + label + semantic tone.
export const METHOD_STATUS_STYLES = {
  draft: { icon: FileEdit, tone: 'warning' },
  unlocked: { icon: Unlock, tone: 'info' },
  locked: { icon: Lock, tone: 'neutral' },
  reviewed: { icon: CheckCircle2, tone: 'info' },
  approved: { icon: ShieldCheck, tone: 'good' },
} as const satisfies Record<string, { icon: LucideIcon; tone: 'warning' | 'info' | 'neutral' | 'good' }>;

export type MethodLifecycleStatusKey = keyof typeof METHOD_STATUS_STYLES;

export const METHOD_STATUS_KEYS = Object.keys(METHOD_STATUS_STYLES) as MethodLifecycleStatusKey[];

export function isMethodLifecycleStatus(status: string): status is MethodLifecycleStatusKey {
  return Object.hasOwn(METHOD_STATUS_STYLES, status);
}

export interface MethodStatusBadgeProps {
  status?: string;
}

export function MethodStatusBadge({ status = 'draft' }: MethodStatusBadgeProps) {
  const { t } = useTranslation('common');
  if (!isMethodLifecycleStatus(status)) {
    return <span>{status}</span>;
  }
  const { icon: Icon, tone } = METHOD_STATUS_STYLES[status];
  return (
    <Box
      component="span"
      sx={{
        display: 'inline-flex',
        alignItems: 'center',
        gap: '4px',
        px: '6px',
        height: 20,
        borderRadius: 'var(--wb-radius)',
        bgcolor: `var(--wb-${tone}-bg)`,
        color: `var(--wb-${tone})`,
        border: '1px solid',
        borderColor: 'color-mix(in srgb, currentColor 28%, transparent)',
        fontSize: 12,
        lineHeight: '16px',
        fontWeight: 500,
        whiteSpace: 'nowrap',
        verticalAlign: 'middle',
      }}
    >
      <Icon size={12} aria-hidden="true" />
      <span>{t(`methodStatus.${status}`)}</span>
    </Box>
  );
}

export interface MethodTypeBadgeProps {
  type?: string;
}

export function MethodTypeBadge({ type }: MethodTypeBadgeProps) {
  return (
    <Box
      component="span"
      sx={{
        display: 'inline-flex',
        alignItems: 'center',
        px: '6px',
        height: 20,
        borderRadius: 'var(--wb-radius)',
        bgcolor: 'var(--wb-subtle)',
        color: 'var(--wb-muted)',
        border: '1px solid var(--wb-rule)',
        fontSize: 12,
        lineHeight: '16px',
        fontWeight: 500,
        whiteSpace: 'nowrap',
        verticalAlign: 'middle',
      }}
    >
      {methodTypeLabel(type)}
    </Box>
  );
}
