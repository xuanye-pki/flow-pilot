import { useId, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Divider from '@mui/material/Divider';
import Typography from '@mui/material/Typography';
import { spacing } from '../../tokens/designTokens';
import { formSizes } from './formStyles';

export function FormGrid({ children, columns = 2 }: { children: ReactNode; columns?: 1 | 2 }) {
  return <Box sx={{ containerType: 'inline-size', minWidth: 0 }}>
    <Box sx={(theme) => ({
      display: 'grid',
      gridTemplateColumns: 'minmax(0, 1fr)',
      gap: `${formSizes(theme).formGap}px ${spacing.lg}px`,
      alignItems: 'start',
      '@container (min-width: 30rem)': columns === 2 ? { gridTemplateColumns: 'repeat(2, minmax(0, 1fr))' } : {},
    })}>{children}</Box>
  </Box>;
}

export function FormRow({ label, children, unit, actions }: { label?: ReactNode; children: ReactNode; unit?: ReactNode; actions?: ReactNode }) {
  return <Box sx={(theme) => ({ display: 'flex', alignItems: 'baseline', flexWrap: 'wrap', gap: `${formSizes(theme).formGap}px` })}>
    {label == null ? null : <Box sx={{ flex: '1 1 9rem', minWidth: 0 }}>{label}</Box>}
    <Box sx={{ flex: '3 1 14rem', minWidth: 0 }}>{children}</Box>
    {unit == null ? null : <Typography variant="body2" sx={{ overflowWrap: 'anywhere', minWidth: 0 }}>{unit}</Typography>}
    {actions}
  </Box>;
}

interface FormSectionProps {
  id?: string;
  title: ReactNode;
  description?: ReactNode;
  disabledReason?: string;
  collapsible?: boolean;
  children: ReactNode;
}

export function FormSection({ id, title, description, disabledReason, collapsible, children }: FormSectionProps) {
  const { t } = useTranslation('common');
  const generatedId = useId();
  const sectionId = id ?? generatedId;
  const [open, setOpen] = useState(true);
  const sectionName = typeof title === 'string' ? title : t('section.parametersFallback');
  return <Box component="section" id={sectionId} tabIndex={-1} aria-labelledby={`${sectionId}-title`} sx={{ minWidth: 0 }}>
    <Box sx={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
      <Typography variant="h3" component="h2" id={`${sectionId}-title`}>{title}</Typography>
      {collapsible ? (
        <Button type="button" aria-expanded={open} aria-controls={`${sectionId}-fields`}
          aria-label={open ? t('section.collapseNamed', { name: sectionName }) : t('section.expandNamed', { name: sectionName })}
          onClick={() => setOpen((value) => !value)}>{open ? t('section.collapse') : t('section.expand')}</Button>
      ) : null}
    </Box>
    <Divider sx={{ my: 1 }} />
    {description ? <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>{description}</Typography> : null}
    {disabledReason ? <Typography variant="body2" color="warning.main" id={`${sectionId}-disabled`} sx={{ mb: 1 }}>{disabledReason}</Typography> : null}
    <Box component="fieldset" id={`${sectionId}-fields`} hidden={collapsible && !open}
      disabled={Boolean(disabledReason)} aria-labelledby={`${sectionId}-title`}
      aria-describedby={disabledReason ? `${sectionId}-disabled` : undefined}
      sx={{ border: 0, p: 0, m: 0, minWidth: 0 }}>{children}</Box>
  </Box>;
}
