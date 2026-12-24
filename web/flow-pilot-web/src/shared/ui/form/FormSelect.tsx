import { useCallback, useId, type HTMLAttributes, type ReactNode, type Ref } from 'react';
import { MenuItem, OutlinedInput, Select, type SelectChangeEvent, type SxProps, type Theme } from '@mui/material';
import { ChevronDown } from 'lucide-react';
import { FormField } from './FormField';

export interface SelectOption<T extends string | number = string> {
  value: T;
  label: ReactNode;
  disabled?: boolean;
}

export interface FormSelectProps<T extends string | number = string> {
  id?: string;
  name?: string;
  label?: string;
  ariaLabel?: string;
  value: T;
  onChange: (value: T) => void;
  options?: Array<SelectOption<T>>;
  children?: ReactNode;
  disabled?: boolean;
  required?: boolean;
  numeric?: boolean;
  inputRef?: Ref<HTMLElement>;
  error?: boolean | string;
  hint?: string;
  tooltip?: string;
  meta?: ReactNode;
  displayEmpty?: boolean;
  selectDisplayProps?: HTMLAttributes<HTMLDivElement> & Record<`data-${string}`, string | undefined>;
  fullWidth?: boolean;
  sx?: SxProps<Theme>;
  selectSx?: SxProps<Theme>;
}

function SelectChevronIcon(props: { className?: string }) {
  return <ChevronDown size={14} aria-hidden="true" className={props.className} style={{ pointerEvents: 'none' }} />;
}

export function FormSelect<T extends string | number = string>({
  id,
  name,
  label,
  ariaLabel,
  value,
  onChange,
  options,
  children,
  disabled,
  required,
  numeric,
  inputRef,
  error,
  hint,
  tooltip,
  meta,
  displayEmpty,
  selectDisplayProps,
  fullWidth = true,
  sx,
  selectSx,
}: FormSelectProps<T>) {
  const autoId = useId();
  const selectId = id ?? autoId;
  const labelId = `${selectId}-label`;
  const errorId = `${selectId}-error`;
  const hintId = `${selectId}-hint`;

  const hasError = Boolean(error);
  const errorMessage = typeof error === 'string' && error.trim() ? error : undefined;
  const describedBy = errorMessage ? errorId : hint ? hintId : undefined;

  const assignComboRef = useCallback((node: HTMLDivElement | null) => {
    if (!inputRef) return;
    const target = node?.querySelector<HTMLElement>('[role="combobox"]') ?? node;
    if (typeof inputRef === 'function') {
      inputRef(target);
    } else if ('current' in inputRef) {
      (inputRef as { current: HTMLElement | null }).current = target;
    }
  }, [inputRef]);

  const handleChange = (e: SelectChangeEvent<T>) => {
    onChange(e.target.value as T);
  };

  const selectControl = (
    <Select<T>
      ref={inputRef ? assignComboRef : undefined}
      id={selectId}
      name={name}
      labelId={label ? labelId : undefined}
      size="small"
      fullWidth={fullWidth}
      value={value}
      disabled={disabled}
      required={required}
      error={hasError}
      onChange={handleChange}
      IconComponent={SelectChevronIcon}
      input={<OutlinedInput notched={false} />}
      displayEmpty={displayEmpty}
      SelectDisplayProps={selectDisplayProps}
      className={numeric ? 'tabular-nums' : undefined}
      inputProps={{
        'aria-label': !label ? ariaLabel : undefined,
        'aria-invalid': hasError || undefined,
        'aria-describedby': describedBy,
      }}
      sx={[
        {
          '& .MuiSelect-icon': {
            top: 'calc(50% - 7px)',
            right: 8,
            transition: 'transform 100ms ease-out',
          },
          '& .MuiSelect-iconOpen': {
            transform: 'rotate(180deg)',
          },
        },
        ...(Array.isArray(selectSx) ? selectSx : selectSx ? [selectSx] : []),
        ...(!label ? (Array.isArray(sx) ? sx : sx ? [sx] : []) : []),
      ]}
    >
      {options
        ? options.map((opt) => (
            <MenuItem
              key={String(opt.value)}
              value={opt.value}
              disabled={opt.disabled}
              className={numeric ? 'tabular-nums' : undefined}
            >
              {opt.label}
            </MenuItem>
          ))
        : children}
    </Select>
  );

  if (!label) {
    return selectControl;
  }

  return (
    <FormField
      label={label}
      labelId={labelId}
      required={required}
      disabled={disabled}
      tooltip={tooltip}
      meta={meta}
      error={error}
      errorId={errorId}
      hint={hint}
      hintId={hintId}
      sx={sx}
    >
      {selectControl}
    </FormField>
  );
}
