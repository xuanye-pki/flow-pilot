import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import Autocomplete, { autocompleteClasses } from '@mui/material/Autocomplete';
import Box from '@mui/material/Box';
import TextField from '@mui/material/TextField';
import { FormField } from '../forms/FormLayout';
import { formControlSx } from '../forms/formStyles';
import type { FieldProps } from './FieldProps';

export interface SelectOption<T extends string = string> {
  value: T;
  label: string;
  disabled?: boolean;
  disabledReason?: string;
}

export interface SearchSelectProps<T extends string> extends FieldProps<T | null> {
  options: readonly SelectOption<T>[];
  selectedOption?: SelectOption<T>;
  loading?: boolean;
  clearable?: boolean;
  onSearchChange?: (query: string) => void;
}

export function SearchSelect<T extends string>({
  id, name, label, value, onChange, onBlur, inputRef, required, disabled, readOnly, error, helperText, warning, pending,
  options, selectedOption, loading = false, clearable = true, onSearchChange,
}: SearchSelectProps<T>) {
  const { t } = useTranslation('common');
  const generatedId = useId();
  const controlId = id ?? generatedId;
  const current = options.find((option) => option.value === value);
  const known = current ?? (selectedOption?.value === value ? selectedOption : undefined);
  const unavailable = value !== null && !known;
  const selected = value === null ? null : known ?? { value, label: value, disabled: true };
  const choices = selected && !current ? [selected, ...options] : options;
  const unavailableText = loading ? undefined : unavailable ? t('select.unavailable')
    : known?.disabled ? known.disabledReason ?? t('select.disabled') : undefined;
  const invalid = Boolean(error || unavailableText);
  return <FormField id={controlId} label={label} required={required} disabled={disabled} error={invalid} warning={warning}
    pending={pending ?? (loading ? t('select.loading') : undefined)}
    helperText={unavailableText && helperText ? <>{helperText}<br />{unavailableText}</> : unavailableText ?? helperText}>
    {(attributes) => <Autocomplete<SelectOption<T>, false, boolean, false>
      id={controlId} size="small" options={choices} value={selected} disabled={disabled} readOnly={readOnly}
      loading={loading} loadingText={t('select.loading')} noOptionsText={t('select.noOptions')}
      openText={t('select.open')} closeText={t('select.close')} clearText={t('select.clear')} disabledItemsFocusable
      disableClearable={!clearable} isOptionEqualToValue={(option, selected) => option.value === selected.value}
      getOptionKey={(option) => option.value} getOptionDisabled={(option) => Boolean(option.disabled)}
      onChange={(_, option) => onChange(option?.value ?? null)} onBlur={onBlur}
      filterOptions={onSearchChange ? (items) => items : undefined}
      onInputChange={(_, query, reason) => {
        if (reason === 'input' || reason === 'clear') onSearchChange?.(query);
      }}
      renderOption={({ key, ...optionProps }, option) => (
        <Box component="li" key={key} {...optionProps} sx={{ overflowWrap: 'anywhere' }}>
          <div>{option.label}{option.disabledReason ? <Box sx={{ typography: 'caption' }}>{option.disabledReason}</Box> : null}</div>
        </Box>
      )}
      renderInput={(params) => <TextField {...params} name={name} inputRef={inputRef} error={invalid}
        sx={[formControlSx, { [`&& .${autocompleteClasses.inputRoot}`]: { paddingBlock: 0, paddingInlineStart: 0 } }]} slotProps={{
          ...params.slotProps,
          htmlInput: { ...params.slotProps.htmlInput, ...attributes, 'aria-required': required },
        }} />}
    />}
  </FormField>;
}
