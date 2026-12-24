import { useId } from 'react';
import TextField, { type TextFieldProps } from '@mui/material/TextField';
import { mergeSlotProps } from '@mui/material/utils';
import { FormField } from './FormField';

export function FormTextField(props: Omit<TextFieldProps<'outlined'>, 'variant'>) {
  const generatedId = useId();
  const { label, helperText, id = generatedId, sx, slotProps, ...control } = props;
  if (label == null && !helperText) return <TextField variant="outlined" {...props} />;

  const customSelect = control.select && !(typeof slotProps?.select === 'object' && slotProps.select.native);
  const labelId = customSelect ? `${id}-label` : undefined;
  return (
    <FormField id={id} label={label} labelId={labelId} helperText={helperText}
      required={control.required} disabled={control.disabled} error={control.error}
      sx={[{ width: control.fullWidth ? '100%' : undefined }, ...(Array.isArray(sx) ? sx : sx ? [sx] : [])]}>
      {({ 'aria-describedby': description }) => (
        <TextField variant="outlined" {...control} id={id} fullWidth slotProps={{
          ...slotProps,
          input: mergeSlotProps(slotProps?.input, { 'aria-describedby': description }),
          select: mergeSlotProps(slotProps?.select, { labelId, 'aria-describedby': description }),
        }} />
      )}
    </FormField>
  );
}
