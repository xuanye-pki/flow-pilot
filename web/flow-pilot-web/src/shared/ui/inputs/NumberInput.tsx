import { useState } from 'react';
import InputAdornment from '@mui/material/InputAdornment';
import OutlinedInput, { outlinedInputClasses } from '@mui/material/OutlinedInput';
import { typography } from '../../tokens/designTokens';
import { FormField } from '../forms/FormLayout';
import { formControlSx } from '../forms/formStyles';
import type { FieldProps } from './FieldProps';
import { numberIssueText, parseNumberDraft, type NumberRules } from './numberDraft';

export interface NumberInputProps extends FieldProps<string>, NumberRules {
  unitLabel?: string;
}

export function NumberInput({
  id, name, label, value, onChange, onBlur, inputRef, disabled, readOnly, error, helperText, warning, pending, unitLabel, ...rules
}: NumberInputProps) {
  const [editing, setEditing] = useState(false);
  const [visited, setVisited] = useState(false);
  const [composing, setComposing] = useState(false);
  const result = parseNumberDraft(value, rules);
  const syntax = result.status === 'invalid' && !composing && !disabled
    && (result.issue !== 'required' || visited)
    && (result.issue !== 'incomplete' || (!editing && (visited || readOnly)))
    ? numberIssueText(result.issue, rules) : undefined;
  const invalid = Boolean(error || syntax);
  return <FormField id={id} label={label} required={rules.required} disabled={disabled} error={invalid}
    helperText={syntax && helperText && syntax !== helperText ? <>{helperText}<br />{syntax}</> : syntax ?? helperText}
    warning={warning} pending={pending}>
    {(attributes) => (
      <OutlinedInput
        id={attributes.id} name={name} value={value} inputRef={inputRef} size="small" fullWidth type="text"
        required={rules.required} disabled={disabled} readOnly={readOnly} error={invalid}
        onChange={(event) => onChange(event.target.value)} onFocus={() => setEditing(true)} onBlur={() => {
          setEditing(false);
          setVisited(true);
          setComposing(false);
          onBlur?.();
        }}
        inputProps={{
          'aria-describedby': attributes['aria-describedby'], 'aria-busy': attributes['aria-busy'],
          inputMode: rules.allowScientificNotation ? 'text' : rules.integer && rules.allowNegative === false ? 'numeric' : 'decimal',
          onCompositionStart: () => setComposing(true), onCompositionEnd: () => setComposing(false),
        }}
        endAdornment={unitLabel ? <InputAdornment position="end"
          sx={{ maxHeight: 'none', flexShrink: 0, maxWidth: '40%', whiteSpace: 'normal', overflowWrap: 'anywhere' }}>{unitLabel}</InputAdornment> : undefined}
        sx={[formControlSx, { [`& input.${outlinedInputClasses.input}`]: { textAlign: 'end', fontFeatureSettings: typography.scientificNumber.fontFeatureSettings } }]}
      />
    )}
  </FormField>;
}

export function IntegerInput(props: Omit<NumberInputProps, 'integer'>) {
  return <NumberInput {...props} integer />;
}
