import type { ReactNode } from 'react';
import { Box, IconButton, Paper, Stack, Tooltip, Typography, type SxProps, type Theme } from '@mui/material';
import { AlertCircle, HelpCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';

export interface FormFieldProps {
  label: string;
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
  children: ReactNode;
  sx?: SxProps<Theme>;
}

export function FormField({
  label,
  htmlFor,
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
  const hasError = Boolean(error);
  const errorMessage = typeof error === 'string' && error.trim() ? error : undefined;
  const labelClassName = [
    'wb-field-label',
    hasError ? 'is-error' : '',
    disabled ? 'is-disabled' : '',
  ]
    .filter(Boolean)
    .join(' ');

  return (
    <Box className="wb-field" sx={sx}>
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
          {htmlFor ? (
            <Box component="label" id={labelId} htmlFor={htmlFor} className={labelClassName}>
              <span>{label}</span>
              {required && (
                <Box component="span" aria-hidden="true" sx={{ color: 'var(--wb-danger)', fontWeight: 600 }}>
                  *
                </Box>
              )}
            </Box>
          ) : (
            <Box component="span" id={labelId} className={labelClassName} sx={{ cursor: 'default' }}>
              <span>{label}</span>
              {required && (
                <Box component="span" aria-hidden="true" sx={{ color: 'var(--wb-danger)', fontWeight: 600 }}>
                  *
                </Box>
              )}
            </Box>
          )}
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

      {children}

      {errorMessage && (
        <Stack
          id={errorId}
          role="alert"
          direction="row"
          spacing={0.5}
          sx={{ alignItems: 'center', color: 'var(--wb-danger)', mt: 0.25 }}
        >
          <AlertCircle size={12} aria-hidden="true" style={{ flexShrink: 0 }} />
          <Typography variant="caption" sx={{ color: 'inherit', fontWeight: 500 }}>
            {errorMessage}
          </Typography>
        </Stack>
      )}

      {!errorMessage && hint && (
        <Typography id={hintId} variant="caption" color="text.secondary" sx={{ mt: 0.25 }}>
          {hint}
        </Typography>
      )}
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
  return (
    <Paper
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
          <Typography variant="h3" noWrap>
            {step !== undefined && (
              <Box component="span" className="tabular-nums" sx={{ color: 'var(--wb-muted)', fontWeight: 400, mr: 1 }}>
                {String(step).padStart(2, '0')}
              </Box>
            )}
            {title}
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
