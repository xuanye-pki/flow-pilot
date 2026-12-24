import { useId, useState, type CompositionEventHandler, type FocusEventHandler, type InputHTMLAttributes, type KeyboardEventHandler, type ReactNode, type Ref } from 'react';
import { Box, Stack, Typography, type SxProps, type Theme } from '@mui/material';
import { AlertCircle } from 'lucide-react';
import { i18n } from '../../i18n';
import { numberIssueText, parseNumberDraft, type NumberRules } from '../inputs/numberDraft';
import { FormInput } from './FormInput';

export interface NumberDraftValidationOptions {
  integer?: boolean;
  min?: number;
  max?: number;
  positive?: boolean;
  allowNegative?: boolean;
  required?: boolean;
}

export interface NumberDraftValidationState {
  editing?: boolean;
  visited?: boolean;
  composing?: boolean;
  readOnly?: boolean;
  disabled?: boolean;
}

/**
 * Validates a controlled numeric draft string while rejecting scientific notation (`e`/`E`).
 */
export function resolveNumberDraftError(
  raw: string,
  options: NumberDraftValidationOptions = {},
  state: NumberDraftValidationState = {},
): string | undefined {
  if (state.disabled || state.composing) return undefined;
  const rules: NumberRules = {
    integer: options.integer,
    min: options.min,
    max: options.max,
    required: options.required,
    allowNegative: options.positive ? false : options.allowNegative,
    // Scientific notation is intentionally forbidden across workbench numeric inputs.
    allowScientificNotation: false,
  };
  const result = parseNumberDraft(raw, rules);
  if (result.status === 'invalid') {
    if (result.issue === 'required' && !state.visited) return undefined;
    if (result.issue === 'incomplete' && (state.editing || (!state.visited && !state.readOnly))) return undefined;
    return numberIssueText(result.issue, rules);
  }
  if (result.status === 'valid' && options.positive && result.decimal.sign <= 0) {
    return i18n.t('common:number.positive');
  }
  return undefined;
}

export interface FormNumberInputProps {
  id?: string;
  name?: string;
  label?: string;
  ariaLabel?: string;
  ariaDescribedBy?: string;
  value: string | number;
  onValueChange: (raw: string) => void;
  onCommit?: (raw: string) => void;
  onFocus?: FocusEventHandler<HTMLInputElement | HTMLTextAreaElement>;
  onBlur?: FocusEventHandler<HTMLInputElement | HTMLTextAreaElement>;
  onKeyDown?: KeyboardEventHandler<HTMLInputElement | HTMLTextAreaElement>;
  onCompositionStart?: CompositionEventHandler<HTMLInputElement | HTMLTextAreaElement>;
  onCompositionEnd?: CompositionEventHandler<HTMLInputElement | HTMLTextAreaElement>;
  integer?: boolean;
  min?: number;
  max?: number;
  positive?: boolean;
  allowNegative?: boolean;
  placeholder?: string;
  inputRef?: Ref<HTMLInputElement | HTMLTextAreaElement>;
  disabled?: boolean;
  readOnly?: boolean;
  required?: boolean;
  autoFocus?: boolean;
  unit?: string;
  prefix?: string;
  startIcon?: ReactNode;
  endAction?: ReactNode;
  error?: boolean | string;
  hideErrorText?: boolean;
  hint?: string;
  tooltip?: string;
  meta?: ReactNode;
  htmlInputProps?: InputHTMLAttributes<HTMLInputElement> & Record<`data-${string}`, string | undefined>;
  fullWidth?: boolean;
  sx?: SxProps<Theme>;
  inputSx?: SxProps<Theme>;
}

/**
 * Precision numeric text input that preserves exact decimal strings, rejects scientific notation (`e`/`E`),
 * and keeps intermediate editing states (`""`, `"-"`, `"."`, `"0."`) without float snapping.
 */
export function FormNumberInput({
  id,
  name,
  label,
  ariaLabel,
  ariaDescribedBy,
  value,
  onValueChange,
  onCommit,
  onFocus,
  onBlur,
  onKeyDown,
  onCompositionStart,
  onCompositionEnd,
  integer,
  min,
  max,
  positive,
  allowNegative,
  placeholder,
  inputRef,
  disabled,
  readOnly,
  required,
  autoFocus,
  unit,
  prefix,
  startIcon,
  endAction,
  error,
  hideErrorText,
  hint,
  tooltip,
  meta,
  htmlInputProps,
  fullWidth = true,
  sx,
  inputSx,
}: FormNumberInputProps) {
  const autoId = useId();
  const inputId = id ?? autoId;
  const errorId = `${inputId}-error`;
  const [editing, setEditing] = useState(false);
  const [visited, setVisited] = useState(false);
  const [composing, setComposing] = useState(false);

  const rawValue = typeof value === 'string' ? value : String(value);
  const localError = resolveNumberDraftError(
    rawValue,
    { integer, min, max, positive, allowNegative, required },
    { editing, visited, composing, readOnly, disabled },
  );
  const externalErrorMessage = typeof error === 'string' && error.trim() ? error : undefined;
  const effectiveError = externalErrorMessage ?? (error === true ? true : localError);
  const effectiveErrorMessage = typeof effectiveError === 'string' && effectiveError.trim() ? effectiveError : undefined;

  const effectiveAllowNegative = positive ? false : allowNegative;
  const inputMode = integer && effectiveAllowNegative === false ? 'numeric' : 'decimal';

  const input = (
    <FormInput
      id={inputId}
      name={name}
      label={label}
      ariaLabel={ariaLabel}
      ariaDescribedBy={ariaDescribedBy ?? (!label && effectiveErrorMessage && !hideErrorText ? errorId : undefined)}
      type="text"
      inputMode={inputMode}
      numeric
      value={rawValue}
      onChange={(event) => onValueChange(event.target.value)}
      onFocus={(event) => {
        setEditing(true);
        onFocus?.(event);
      }}
      onBlur={(event) => {
        setEditing(false);
        setVisited(true);
        setComposing(false);
        onCommit?.(rawValue);
        onBlur?.(event);
      }}
      onKeyDown={(event) => {
        if (event.key === 'Enter' && !composing) {
          onCommit?.(rawValue);
        }
        onKeyDown?.(event);
      }}
      onCompositionStart={(event) => {
        setComposing(true);
        onCompositionStart?.(event);
      }}
      onCompositionEnd={(event) => {
        setComposing(false);
        onCompositionEnd?.(event);
      }}
      placeholder={placeholder}
      inputRef={inputRef}
      disabled={disabled}
      readOnly={readOnly}
      required={required}
      autoFocus={autoFocus}
      unit={unit}
      prefix={prefix}
      startIcon={startIcon}
      endAction={endAction}
      error={hideErrorText ? Boolean(effectiveError) : effectiveError}
      hint={hint}
      tooltip={tooltip}
      meta={meta}
      htmlInputProps={htmlInputProps}
      fullWidth={fullWidth}
      sx={label ? sx : undefined}
      inputSx={inputSx}
    />
  );

  if (label || hideErrorText) {
    return input;
  }

  return (
    <Box sx={[{ display: 'flex', flexDirection: 'column', minWidth: 0 }, ...(Array.isArray(sx) ? sx : sx ? [sx] : [])]}>
      {input}
      {effectiveErrorMessage && (
        <Stack
          id={errorId}
          role="alert"
          direction="row"
          spacing={0.5}
          sx={{ alignItems: 'center', color: 'var(--wb-danger)', mt: 0.25 }}
        >
          <AlertCircle size={12} aria-hidden="true" style={{ flexShrink: 0 }} />
          <Typography variant="caption" sx={{ color: 'inherit', fontWeight: 500 }}>
            {effectiveErrorMessage}
          </Typography>
        </Stack>
      )}
    </Box>
  );
}
