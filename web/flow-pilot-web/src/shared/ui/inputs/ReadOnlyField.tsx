import OutlinedInput from '@mui/material/OutlinedInput';
import { FormField, type FormFieldProps } from '../forms/FormLayout';
import { formControlSx } from '../forms/formStyles';

export function ReadOnlyField({ value, name, ...field }: Omit<FormFieldProps, 'children' | 'required'> & { value: string; name?: string }) {
  return <FormField {...field}>
    {({ id, ...attributes }) => <OutlinedInput id={id} name={name} size="small" value={value} disabled={field.disabled} error={field.error}
      inputProps={attributes} readOnly fullWidth sx={formControlSx} />}
  </FormField>;
}
