import { useLayoutEffect, useRef, useState } from 'react';
import { IconButton, Tooltip } from '@mui/material';
import { PanelLeftClose, PanelLeftOpen, PanelRightClose, PanelRightOpen } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Group, Separator, usePanelRef, type GroupProps } from 'react-resizable-panels';
import { spacing } from '../../tokens/designTokens';

const resizeTargetMinimumSize = { fine: spacing.shell.splitterHitArea, coarse: 20 };

const PREF_PREFIX = 'flow-pilot.panel.';

function readPref(key: string): string | null {
  try {
    return typeof localStorage !== 'undefined' ? localStorage.getItem(`${PREF_PREFIX}${key}`) : null;
  } catch {
    return null;
  }
}

function writePref(key: string, value: string): void {
  try {
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(`${PREF_PREFIX}${key}`, value);
    }
  } catch {
    // Ignore storage quota or private-browsing failures.
  }
}

export function ResizeGroup(props: GroupProps) {
  return <Group orientation="horizontal" resizeTargetMinimumSize={resizeTargetMinimumSize} {...props} />;
}

export function ResizeHandle() {
  return <Separator className="uv-resize-handle" />;
}

export interface PanelToggleProps {
  side: 'left' | 'right';
  name: string;
  open: boolean;
  onToggle: () => void;
}

export function PanelToggle({ side, name, open, onToggle }: PanelToggleProps) {
  const { t } = useTranslation('common');
  const label = open ? t('panelToggle.hide', { name }) : t('panelToggle.show', { name });
  const Close = side === 'left' ? PanelLeftClose : PanelRightClose;
  const Open = side === 'left' ? PanelLeftOpen : PanelRightOpen;
  const Icon = open ? Close : Open;
  return (
    <Tooltip title={label}>
      <IconButton
        aria-label={label}
        aria-expanded={open}
        onClick={onToggle}
        sx={{
          flexShrink: 0,
          color: 'var(--wb-muted)',
          '&:hover, &.Mui-focusVisible': {
            color: 'var(--wb-accent)',
            bgcolor: 'var(--wb-selection)',
          },
        }}
      >
        <Icon size={16} />
      </IconButton>
    </Tooltip>
  );
}

export type WorkspacePanelScope = 'library' | 'editor' | 'tasks' | 'format' | 'instrument';

export function useWorkspacePanels(
  workspace: WorkspacePanelScope,
  rightOpen: boolean,
  active = true,
) {
  const elementRef = useRef<HTMLDivElement>(null);
  const left = usePanelRef();
  const right = usePanelRef();
  const [leftOpen, setLeftOpen] = useState(() => readPref(`${workspace}-left-open`) !== 'false');
  const widths = useRef<Partial<Record<'left' | 'right', number>>>({});

  // Restore pixels separately so double-click still uses each panel's original defaultSize.
  useLayoutEffect(() => {
    if (!active) return;
    // The group registers newly opened panels after the layout effects run.
    const frame = requestAnimationFrame(() => {
      for (const [side, ref] of [['left', left], ['right', right]] as const) {
        const width = widths.current[side] ?? Number(readPref(`${workspace}-${side}-width`));
        if (Number.isFinite(width) && width > 0) ref.current?.resize(width);
      }
    });
    return () => cancelAnimationFrame(frame);
  }, [workspace, active, leftOpen, rightOpen, left, right]);

  const onLayoutChanged: GroupProps['onLayoutChanged'] = (layout, { isUserInteraction }) => {
    if (!isUserInteraction || !elementRef.current) return;
    // Keyboard and double-click callbacks run before the panel DOM widths update.
    const separators = Object.keys(layout).length - 1;
    const available = elementRef.current.clientWidth - separators * spacing.shell.splitterLine;
    for (const [side, ref] of [['left', left], ['right', right]] as const) {
      if (!ref.current) continue;
      widths.current[side] = Math.round((available * ref.current.getSize().asPercentage) / 100);
      writePref(`${workspace}-${side}-width`, String(widths.current[side]));
    }
  };

  function toggleLeft() {
    writePref(`${workspace}-left-open`, String(!leftOpen));
    setLeftOpen(!leftOpen);
  }

  return { left, right, leftOpen, toggleLeft, groupProps: { elementRef, onLayoutChanged } };
}
