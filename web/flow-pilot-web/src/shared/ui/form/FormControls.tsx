import { useId, useState, type FocusEventHandler, type ReactNode, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import {
  Box,
  Checkbox,
  FormControlLabel,
  IconButton,
  Paper,
  Radio,
  RadioGroup,
  Slider,
  Stack,
  Switch,
  ToggleButton,
  ToggleButtonGroup,
  Tooltip,
  type SxProps,
  type Theme,
} from '@mui/material';
import { HelpCircle } from 'lucide-react';
import { FormField } from './FormField';
import { FormNumberInput, resolveNumberDraftError } from './FormNumberInput';
import { FormSelect, type SelectOption } from './FormSelect';

export interface SegmentedOption<T extends string | number = string> {
  value: T;
  label: ReactNode;
  disabled?: boolean;
}

export interface FormSegmentedProps<T extends string | number = string> {
  label: string;
  value: T;
  onChange: (value: T) => void;
  options: Array<SegmentedOption<T>>;
  disabled?: boolean;
  numeric?: boolean;
  inputRef?: Ref<HTMLElement>;
  compactSymbols?: boolean;
  allowNumericWindowPresets?: boolean;
  tooltip?: string;
  meta?: ReactNode;
  fullWidth?: boolean;
  error?: boolean | string;
  hint?: string;
  sx?: SxProps<Theme>;
}

export function FormSegmented<T extends string | number = string>({
  label,
  value,
  onChange,
  options,
  disabled,
  numeric,
  inputRef,
  tooltip,
  meta,
  fullWidth = true,
  compactSymbols = false,
  allowNumericWindowPresets = false,
  error,
  hint,
  sx,
}: FormSegmentedProps<T>) {
  const labelId = useId();
  const errorId = `${labelId}-error`;
  const hasError = Boolean(error);
  const errorText = typeof error === 'string' && error.trim() ? error : undefined;
  const maxSegmented = allowNumericWindowPresets ? 7 : compactSymbols ? 5 : 4;

  if (options.length > maxSegmented) {
    return (
      <FormSelect label={label} value={value} onChange={onChange} options={options}
        disabled={disabled} numeric={numeric} inputRef={inputRef} tooltip={tooltip}
        meta={meta} fullWidth={fullWidth} error={error} hint={hint} sx={sx} />
    );
  }

  return (
    <FormField label={label} labelId={labelId} disabled={disabled} tooltip={tooltip} meta={meta} error={error} errorId={errorId} hint={hint} sx={sx}>
      <ToggleButtonGroup
        exclusive
        fullWidth={fullWidth}
        size="small"
        disabled={disabled}
        value={value}
        aria-labelledby={labelId}
        onChange={(_, val: T | null) => {
          if (val !== null) onChange(val);
        }}
        onKeyDown={(event) => {
          if (event.key !== 'ArrowRight' && event.key !== 'ArrowLeft') return;
          const buttons = Array.from(event.currentTarget.querySelectorAll<HTMLButtonElement>('button:not(:disabled)'));
          const currentIndex = buttons.indexOf(document.activeElement as HTMLButtonElement);
          if (currentIndex === -1 || buttons.length < 2) return;
          event.preventDefault();
          const delta = event.key === 'ArrowRight' ? 1 : -1;
          buttons[(currentIndex + delta + buttons.length) % buttons.length]?.focus();
        }}
        sx={allowNumericWindowPresets ? {
          display: 'flex',
          flexWrap: 'wrap',
          '& .MuiToggleButton-root': {
            flex: '1 1 0',
            minWidth: 30,
            px: 0.5,
          },
        } : undefined}
      >
        {options.map((opt, index) => (
          <ToggleButton
            key={String(opt.value)}
            ref={index === 0 ? (node: HTMLButtonElement | null) => {
              if (typeof inputRef === 'function') return inputRef(node);
              if (inputRef) inputRef.current = node;
            } : undefined}
            value={opt.value}
            disabled={opt.disabled}
            aria-invalid={hasError ? 'true' : undefined}
            aria-describedby={errorText ? errorId : undefined}
            className={numeric ? 'tabular-nums' : undefined}
          >
            {opt.label}
          </ToggleButton>
        ))}
      </ToggleButtonGroup>
    </FormField>
  );
}

export interface FormUnitInputProps<U extends string = string> {
  id?: string;
  label: string;
  value: number | string;
  onValueChange: (raw: string) => void;
  onCommit?: (raw: string) => void;
  unitValue: U;
  onUnitChange: (unit: U) => void;
  unitOptions: Array<SelectOption<U>>;
  unitAriaLabel?: string;
  unitWidth?: number;
  disabled?: boolean;
  required?: boolean;
  integer?: boolean;
  positive?: boolean;
  allowNegative?: boolean;
  min?: number;
  max?: number;
  onFocus?: FocusEventHandler<HTMLInputElement | HTMLTextAreaElement>;
  onBlur?: FocusEventHandler<HTMLInputElement | HTMLTextAreaElement>;
  inputRef?: Ref<HTMLInputElement | HTMLTextAreaElement>;
  unitInputRef?: Ref<HTMLElement>;
  error?: boolean | string;
  tooltip?: string;
  sx?: SxProps<Theme>;
}

export function FormUnitInput<U extends string = string>({
  id,
  label,
  value,
  onValueChange,
  onCommit,
  unitValue,
  onUnitChange,
  unitOptions,
  unitAriaLabel,
  unitWidth = 104,
  disabled,
  required,
  integer,
  positive,
  allowNegative,
  min,
  max,
  onFocus,
  onBlur,
  inputRef,
  unitInputRef,
  error,
  tooltip,
  sx,
}: FormUnitInputProps<U>) {
  const { t } = useTranslation('common');
  const autoId = useId();
  const inputId = id ?? autoId;
  const errorId = `${inputId}-error`;
  const [editing, setEditing] = useState(false);
  const [visited, setVisited] = useState(false);
  const [composing, setComposing] = useState(false);
  const rawValue = typeof value === 'string' ? value : String(value);
  // Keep validation state in sync with FormNumberInput so blur/IME errors render once on FormField.
  const localError = resolveNumberDraftError(
    rawValue,
    { integer, positive, allowNegative, min, max, required },
    { editing, visited, composing, disabled },
  );
  const effectiveError = typeof error === 'string' && error.trim() ? error : error === true ? true : localError;
  const errorMessage = typeof effectiveError === 'string' && effectiveError.trim() ? effectiveError : undefined;

  return (
    <FormField
      label={label}
      htmlFor={inputId}
      required={required}
      disabled={disabled}
      tooltip={tooltip}
      error={effectiveError}
      errorId={errorId}
      sx={sx}
    >
      <Box className="wb-compound-group">
        <Box className="wb-compound-primary" sx={{ flex: 1, minWidth: 0 }}>
          <FormNumberInput
            id={inputId}
            inputRef={inputRef}
            ariaDescribedBy={errorMessage ? errorId : undefined}
            value={rawValue}
            onValueChange={onValueChange}
            onCommit={onCommit}
            onFocus={(event) => {
              setEditing(true);
              onFocus?.(event);
            }}
            onBlur={(event) => {
              setEditing(false);
              setVisited(true);
              setComposing(false);
              onBlur?.(event);
            }}
            onCompositionStart={() => setComposing(true)}
            onCompositionEnd={() => setComposing(false)}
            disabled={disabled}
            required={required}
            integer={integer}
            positive={positive}
            allowNegative={allowNegative}
            min={min}
            max={max}
            error={effectiveError}
            hideErrorText
          />
        </Box>
        <Box className="wb-compound-addon" sx={{ width: unitWidth, flexShrink: 0 }}>
          <FormSelect<U>
            ariaLabel={unitAriaLabel ?? t('form.unitLabel', { label })}
            inputRef={unitInputRef}
            value={unitValue}
            onChange={onUnitChange}
            options={unitOptions}
            disabled={disabled}
          />
        </Box>
      </Box>
    </FormField>
  );
}

export interface FormSliderProps {
  label: string;
  value: number;
  onChange: (value: number) => void;
  valueText: string;
  min: number;
  max: number;
  step?: number;
  disabled?: boolean;
  tooltip?: string;
  sx?: SxProps<Theme>;
}

export function FormSlider({
  label,
  value,
  onChange,
  valueText,
  min,
  max,
  step = 1,
  disabled,
  tooltip,
  sx,
}: FormSliderProps) {
  const labelId = useId();

  return (
    <FormField
      label={label}
      labelId={labelId}
      disabled={disabled}
      tooltip={tooltip}
      meta={
        <Box
          component="span"
          sx={{
            fontWeight: 600,
            color: disabled ? 'var(--wb-muted)' : 'var(--wb-text)',
          }}
        >
          {valueText}
        </Box>
      }
      sx={sx}
    >
      <Slider
        size="small"
        min={min}
        max={max}
        step={step}
        disabled={disabled}
        value={value}
        aria-labelledby={labelId}
        onChange={(_, val) => onChange(val as number)}
      />
    </FormField>
  );
}

export interface FormRadioOption<T extends string = string> {
  value: T;
  label: string;
  disabled?: boolean;
}

export interface FormRadioGroupProps<T extends string = string> {
  label?: string;
  value: T;
  onChange: (value: T) => void;
  options: Array<FormRadioOption<T>>;
  disabled?: boolean;
  row?: boolean;
  tooltip?: string;
  sx?: SxProps<Theme>;
}

export function FormRadioGroup<T extends string = string>({
  label,
  value,
  onChange,
  options,
  disabled,
  row = true,
  tooltip,
  sx,
}: FormRadioGroupProps<T>) {
  const labelId = useId();
  const group = (
    <RadioGroup
      row={row}
      value={value}
      aria-labelledby={label ? labelId : undefined}
      onChange={(e) => onChange(e.target.value as T)}
      sx={{ gap: row ? 2 : 0.5, minHeight: row ? 'var(--wb-control)' : undefined, alignItems: row ? 'center' : undefined }}
    >
      {options.map((opt) => (
        <FormControlLabel
          key={opt.value}
          value={opt.value}
          disabled={disabled || opt.disabled}
          control={<Radio />}
          label={opt.label}
        />
      ))}
    </RadioGroup>
  );

  if (!label) return group;

  return (
    <FormField label={label} labelId={labelId} disabled={disabled} tooltip={tooltip} sx={sx}>
      {group}
    </FormField>
  );
}

export interface FormCheckInputRowProps {
  id?: string;
  label: string;
  checked: boolean;
  onCheckedChange: (checked: boolean) => void;
  value: number | string;
  onValueChange: (raw: string) => void;
  onCommit?: (raw: string) => void;
  disabled?: boolean;
  prefix?: string;
  unit?: string;
  integer?: boolean;
  positive?: boolean;
  allowNegative?: boolean;
  min?: number;
  max?: number;
  error?: boolean | string;
  inputWidth?: number;
}

export function FormCheckInputRow({
  id,
  label,
  checked,
  onCheckedChange,
  value,
  onValueChange,
  onCommit,
  disabled,
  prefix,
  unit,
  integer,
  positive,
  allowNegative,
  min,
  max,
  error,
  inputWidth = 116,
}: FormCheckInputRowProps) {
  return (
    <Box
      sx={{
        display: 'flex',
        alignItems: 'flex-start',
        justifyContent: 'space-between',
        gap: 1.5,
        minHeight: 'var(--wb-control)',
        py: 0.25,
      }}
    >
      <FormControlLabel
        control={<Checkbox disabled={disabled} checked={checked} onChange={(e) => onCheckedChange(e.target.checked)} />}
        label={label}
        sx={{ flex: 1, minWidth: 0, minHeight: 'var(--wb-control)' }}
      />
      <Box sx={{ width: inputWidth, flexShrink: 0 }}>
        <FormNumberInput
          id={id}
          ariaLabel={label}
          disabled={disabled || !checked}
          value={value}
          onValueChange={onValueChange}
          onCommit={onCommit}
          prefix={prefix}
          unit={unit}
          integer={integer}
          positive={positive}
          allowNegative={allowNegative}
          min={min}
          max={max}
          error={checked ? error : false}
        />
      </Box>
    </Box>
  );
}

export interface FormSwitchRowProps {
  label: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
  disabled?: boolean;
  tooltip?: string;
}

export function FormSwitchRow({ label, checked, onChange, disabled, tooltip }: FormSwitchRowProps) {
  const { t } = useTranslation('common');
  const switchId = useId();
  return (
    <Paper
      variant="outlined"
      sx={{
        px: 'var(--wb-card-pad)',
        py: 1,
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        gap: 2,
        borderColor: checked ? 'var(--wb-selection-border)' : 'var(--wb-rule)',
        bgcolor: 'var(--wb-surface)',
        transition: 'border-color 100ms ease-out',
      }}
    >
      <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center', minWidth: 0 }}>
        <Box
          component="label"
          htmlFor={switchId}
          sx={{
            fontSize: 13,
            fontWeight: 500,
            color: disabled ? 'var(--wb-muted)' : 'var(--wb-text)',
            cursor: disabled ? 'default' : 'pointer',
            userSelect: 'none',
          }}
        >
          {label}
        </Box>
        {tooltip && (
          <Tooltip title={tooltip} placement="top">
            <IconButton
              size="small"
              type="button"
              aria-label={t('form.aboutLabel', { label })}
              sx={{ p: 0.25, color: 'var(--wb-muted)' }}
            >
              <HelpCircle size={13} />
            </IconButton>
          </Tooltip>
        )}
      </Stack>
      <Switch
        id={switchId}
        disabled={disabled}
        checked={checked}
        onChange={(e) => onChange(e.target.checked)}
      />
    </Paper>
  );
}
