import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import TextField, { type TextFieldProps } from '@mui/material/TextField';
import { useController, type Control, type FieldPath, type FieldPathByValue, type FieldPathValue, type FieldValues } from 'react-hook-form';
import { QuantityInput, type QuantityInputProps } from '../../../scientific-ui/quantities/QuantityInput';
import type { QuantityDraft } from '../../../scientific-ui/quantities/quantityDraft';
import { FormField } from '../../forms/FormLayout';
import { formControlSx } from '../../forms/formStyles';
import { NumberInput, type NumberInputProps } from '../../inputs/NumberInput';
import { SearchSelect, type SelectOption, type SearchSelectProps } from '../../inputs/SearchSelect';

type Managed = 'value' | 'onChange' | 'onBlur' | 'inputRef' | 'name';
type Binding<T extends FieldValues, N extends FieldPath<T>> = { control: Control<T>; name: N };
type NullableStringPath<T extends FieldValues> = {
  [N in FieldPathByValue<T, string | null>]: null extends FieldPathValue<T, N> ? N : never;
}[FieldPathByValue<T, string | null>];

export function RHFTextField<T extends FieldValues>({ control, name, label, id, required, disabled, readOnly, error, helperText, sx,
  ...textField }: Binding<T, FieldPathByValue<T, string>> & Omit<TextFieldProps, Managed | 'defaultValue' | 'select'> & { readOnly?: boolean }) {
  const { field, fieldState } = useController({ control, name });
  const invalid = Boolean(error || fieldState.error);
  return <FormField id={id} label={label} disabled={disabled || field.disabled} required={required}
    helperText={fieldState.error?.message ?? helperText} error={invalid}>
    {(attributes) => <TextField {...textField} id={attributes.id} name={field.name} value={field.value} onChange={field.onChange}
      onBlur={field.onBlur} inputRef={field.ref} disabled={disabled || field.disabled} required={required} error={invalid}
      fullWidth sx={[formControlSx, ...(Array.isArray(sx) ? sx : sx ? [sx] : [])]} slotProps={{
        ...textField.slotProps,
        input: (ownerState) => ({
          ...(typeof textField.slotProps?.input === 'function' ? textField.slotProps.input(ownerState) : textField.slotProps?.input),
          readOnly,
        }),
        htmlInput: (ownerState) => ({
          ...(typeof textField.slotProps?.htmlInput === 'function' ? textField.slotProps.htmlInput(ownerState) : textField.slotProps?.htmlInput),
          ...attributes,
        }),
      }} />}
  </FormField>;
}

export function RHFSelect<T extends FieldValues, N extends FieldPathByValue<T, string>>({ control, name, id, label,
  required, disabled, readOnly, helperText, options }: Binding<T, N> & {
  id?: string; label: ReactNode; required?: boolean; disabled?: boolean; readOnly?: boolean; helperText?: ReactNode;
  options: readonly SelectOption<Extract<FieldPathValue<T, N>, string>>[];
}) {
  const { t } = useTranslation('common');
  const { field, fieldState } = useController({ control, name });
  const selected = options.find((option) => option.value === field.value);
  const missing = !selected && Boolean(field.value);
  const invalid = Boolean(fieldState.error || missing);
  const message = fieldState.error?.message ?? (missing ? t('select.unavailable') : helperText);
  return <FormField id={id} label={label} disabled={disabled || field.disabled} required={required} error={invalid} helperText={message}>
    {(attributes) => readOnly ? <TextField id={attributes.id} value={selected?.label ?? field.value} name={field.name}
      inputRef={field.ref} onBlur={field.onBlur} disabled={disabled || field.disabled} error={invalid} fullWidth
      slotProps={{ input: { readOnly: true }, htmlInput: attributes }} sx={formControlSx} /> : (
      <TextField id={attributes.id} name={field.name} value={field.value} onChange={field.onChange} onBlur={field.onBlur}
        inputRef={field.ref} required={required} disabled={disabled || field.disabled} error={invalid} fullWidth select
        slotProps={{ select: { native: true, inputProps: attributes } }} sx={formControlSx}>
        {selected ? null : <option value={field.value || ''} disabled>{field.value || t('select.placeholder')}</option>}
        {options.map((option) => <option key={option.value} value={option.value} disabled={option.disabled}>
          {option.disabledReason ? `${option.label} · ${option.disabledReason}` : option.label}
        </option>)}
      </TextField>
    )}
  </FormField>;
}

export function RHFNumberInput<T extends FieldValues>({ control, name, ...props }:
  Binding<T, FieldPathByValue<T, string>> & Omit<NumberInputProps, Managed>) {
  const { field: { ref, ...field }, fieldState } = useController({ name, control });
  return <NumberInput {...props} {...field} inputRef={ref} error={Boolean(fieldState.error) || props.error}
    helperText={fieldState.error?.message ?? props.helperText} disabled={props.disabled || field.disabled} />;
}

export function RHFQuantityInput<T extends FieldValues>({ control, name, ...props }:
  Binding<T, FieldPathByValue<T, QuantityDraft>> & Omit<QuantityInputProps, Managed>) {
  const { field: { ref, ...field }, fieldState } = useController({ name, control });
  return <QuantityInput {...props} {...field} inputRef={ref} error={Boolean(fieldState.error) || props.error}
    helperText={fieldState.error?.message ?? props.helperText} disabled={props.disabled || field.disabled} />;
}

export function RHFAutocomplete<T extends FieldValues, N extends NullableStringPath<T>>({ control, name, ...props }:
  Binding<T, N> & Omit<SearchSelectProps<Extract<FieldPathValue<T, N>, string>>, Managed>) {
  const { field: { ref, ...field }, fieldState } = useController({ name, control });
  return <SearchSelect {...props} {...field} value={field.value as Extract<FieldPathValue<T, N>, string> | null}
    inputRef={ref} error={Boolean(fieldState.error) || props.error}
    helperText={fieldState.error?.message ?? props.helperText} disabled={props.disabled || field.disabled} />;
}

export function RHFCheckbox<T extends FieldValues>({ control, name, id, label, disabled, readOnly, required, helperText }:
  Binding<T, FieldPathByValue<T, boolean>> & { id?: string; label: ReactNode; disabled?: boolean; readOnly?: boolean; required?: boolean; helperText?: ReactNode }) {
  const generatedId = useId();
  const { field, fieldState } = useController({ name, control });
  return <FormField id={id ?? generatedId} disabled={disabled || field.disabled} error={Boolean(fieldState.error)}
    helperText={fieldState.error?.message ?? helperText}>
    {(attributes) => <FormControlLabel label={label} required={required} disabled={disabled || field.disabled}
      control={<Checkbox name={field.name} checked={field.value} size="small" onBlur={field.onBlur}
        onClick={readOnly ? (event) => event.preventDefault() : undefined}
        onChange={(_, checked) => { if (!readOnly) field.onChange(checked); }}
        slotProps={{ input: { ...attributes, ref: field.ref, 'aria-readonly': readOnly } }} />} />}
  </FormField>;
}
