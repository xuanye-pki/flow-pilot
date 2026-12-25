import { useId, type ReactNode } from 'react';
import { Box, IconButton, Paper, FormLabel, FormHelperText, Tooltip, Typography, type SxProps, type Theme } from '@mui/material';
import { HelpCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { FormRow } from '../forms/FormLayout';
import { formSizes } from '../forms/formStyles';

interface ControlAttributes {
  id: string;
  'aria-describedby'?: string;
  'aria-invalid'?: true;
  'aria-busy'?: true;
}

export interface FormFieldProps {
  id?: string;
  label?: ReactNode;
  helperText?: ReactNode;
  warning?: ReactNode;
  pending?: ReactNode;
  layout?: 'vertical' | 'horizontal';
  htmlFor?: string;
  labelId?: string;
  required?: boolean;
  disabled?: boolean;
  tooltip?: string;
  meta?: ReactNode;
  error?: boolean | string;
  errorId?: string;
  hint?: string;
  hintId?: string;
  children: ReactNode | ((attributes: ControlAttributes) => ReactNode);
  sx?: SxProps<Theme>;
}

export function FormField({
  id,
  label,
  htmlFor,
  helperText,
  warning,
  pending,
  layout,
  labelId,
  required,
  disabled,
  tooltip,
  meta,
  error,
  errorId,
  hint,
  hintId,
  children,
  sx,
}: FormFieldProps) {
  const { t } = useTranslation('common');
  const generatedId = useId();
  const controlId = id ?? htmlFor ?? generatedId;
  const target = htmlFor ?? (typeof children === 'function' && !labelId ? controlId : undefined);
  const hasError = Boolean(error);
  const errorMessage = typeof error === 'string' && error.trim() ? error : undefined;
  const message = errorMessage ?? helperText ?? hint;
  const hasFeedback = Boolean(message || warning || pending);
  const feedbackId = (errorMessage ? errorId : hintId) ?? `${controlId}-help`;
  const header = label == null ? null : (
    <Box
      sx={{
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        gap: 1,
        minHeight: 18,
      }}
    >
      <Box sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.5, minWidth: 0 }}>
        <FormLabel component={target ? 'label' : 'span'} id={labelId} htmlFor={target}
          error={hasError} disabled={disabled} required={required}
          sx={{ cursor: target && !disabled ? 'pointer' : 'default' }}>
          {label}
        </FormLabel>
        {tooltip && (
          <Tooltip title={tooltip} placement="top">
            <IconButton
              size="small"
              type="button"
              aria-label={t('form.aboutLabel', { label })}
              sx={{ p: 0.125, width: 18, height: 18, color: 'var(--wb-muted)' }}
            >
              <HelpCircle size={13} />
            </IconButton>
          </Tooltip>
        )}
      </Box>
      {meta !== undefined && (
        <Box
          className="tabular-nums"
          sx={{
            fontSize: 12,
            lineHeight: '16px',
            color: 'var(--wb-muted)',
            flexShrink: 0,
          }}
        >
          {meta}
        </Box>
      )}
    </Box>
  );
  const content = (
    <>
      {typeof children === 'function' ? children({
        id: controlId,
        'aria-describedby': hasFeedback ? feedbackId : undefined,
        'aria-invalid': hasError || undefined,
        'aria-busy': pending ? true : undefined,
      }) : children}
      {hasFeedback && (
        <FormHelperText component="div" id={feedbackId} error={hasError} disabled={disabled}
          role={hasError ? 'alert' : undefined} sx={{ mt: 0 }}>
          {message}
          {warning && <Box sx={{ color: 'warning.main' }}>{warning}</Box>}
          {pending && <div role="status">{pending}</div>}
        </FormHelperText>
      )}
    </>
  );
  const fieldStyle = (theme: Theme) => ({
    display: 'flex', flexDirection: 'column', minWidth: 0, gap: `${formSizes(theme).labelGap}px`,
  });
  return (
    <Box className="wb-field" sx={[fieldStyle, ...(Array.isArray(sx) ? sx : sx ? [sx] : [])]}>
      {layout === 'horizontal' && header
        ? <FormRow label={header}><Box sx={fieldStyle}>{content}</Box></FormRow>
        : <>{header}{content}</>}
    </Box>
  );
}

export interface FormSectionCardProps {
  step?: number;
  title: string;
  meta?: ReactNode;
  tooltip?: string;
  children: ReactNode;
  sx?: SxProps<Theme>;
  contentSx?: SxProps<Theme>;
}

export function FormSectionCard({ step, title, meta, tooltip, children, sx, contentSx }: FormSectionCardProps) {
  const { t } = useTranslation('common');
  const titleId = useId();
  return (
    <Paper
      component="section"
      aria-labelledby={titleId}
      variant="outlined"
      sx={[
        {
          borderColor: 'var(--wb-rule)',
          bgcolor: 'var(--wb-surface)',
          display: 'flex',
          flexDirection: 'column',
          overflow: 'hidden',
        },
        ...(Array.isArray(sx) ? sx : sx ? [sx] : []),
      ]}
    >
      <Box
        sx={{
          minHeight: 'var(--wb-panel-header)',
          px: 'var(--wb-card-pad)',
          py: 0.75,
          borderBottom: '1px solid var(--wb-rule)',
          bgcolor: 'var(--wb-subtle)',
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          gap: 1,
        }}
      >
        <Box sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.5, minWidth: 0 }}>
          <Typography variant="h3" sx={{ lineHeight: 1.35 }}>
            {step !== undefined && (
              <Box component="span" className="tabular-nums" sx={{ color: 'var(--wb-muted)', fontWeight: 400, mr: 1 }}>
                {String(step).padStart(2, '0')}
              </Box>
            )}
            <Box component="span" id={titleId}>{title}</Box>
          </Typography>
          {tooltip && (
            <Tooltip title={tooltip} placement="top">
              <IconButton
                size="small"
                type="button"
                aria-label={t('form.aboutLabel', { label: title })}
                sx={{ p: 0.25, color: 'var(--wb-muted)' }}
              >
                <HelpCircle size={13} />
              </IconButton>
            </Tooltip>
          )}
        </Box>
        {meta !== undefined && (
          <Typography variant="caption" className="tabular-nums" sx={{ flexShrink: 0, fontWeight: 400, color: 'var(--wb-muted)' }}>
            {meta}
          </Typography>
        )}
      </Box>

      <Box
        sx={[
          {
            p: 'var(--wb-card-pad)',
            display: 'flex',
            flexDirection: 'column',
            gap: 'var(--wb-field-gap)',
          },
          ...(Array.isArray(contentSx) ? contentSx : contentSx ? [contentSx] : []),
        ]}
      >
        {children}
      </Box>
    </Paper>
  );
}

export interface FormCardGridProps {
  children: ReactNode;
  minTwoColWidth?: number;
  sx?: SxProps<Theme>;
}

export function FormCardGrid({ children, minTwoColWidth = 740, sx }: FormCardGridProps) {
  return (
    <Box sx={{ containerType: 'inline-size', width: '100%' }}>
      <Box
        sx={[
          {
            display: 'grid',
            gridTemplateColumns: 'minmax(0, 1fr)',
            gap: 2,
            [`@container (min-width: ${minTwoColWidth}px)`]: {
              gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
            },
          },
          ...(Array.isArray(sx) ? sx : sx ? [sx] : []),
        ]}
      >
        {children}
      </Box>
    </Box>
  );
}
