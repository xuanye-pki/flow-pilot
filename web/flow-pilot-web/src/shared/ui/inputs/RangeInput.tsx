import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import { FormGrid } from '../forms/FormLayout';
import type { FieldProps } from './FieldProps';
import { NumberInput } from './NumberInput';
import { compareNumberDrafts, type NumberRules } from './numberDraft';
import { rangeOrderIssue, type RangeDraft, type RangeOrder } from './rangeDraft';

export interface RangeInputProps extends FieldProps<RangeDraft>, NumberRules {
  startLabel?: ReactNode;
  endLabel?: ReactNode;
  order?: RangeOrder;
  unitLabel?: string;
}

export function RangeInput({ id, name, label, value, onChange, onBlur, inputRef, disabled, readOnly, error, helperText,
  warning, pending, startLabel, endLabel, order, unitLabel, ...rules }: RangeInputProps) {
  const { t } = useTranslation('common');
  const resolvedStartLabel = startLabel ?? t('range.startLabel');
  const resolvedEndLabel = endLabel ?? t('range.endLabel');
  const generatedId = useId();
  const baseId = id ?? generatedId;
  const orderIssue = rangeOrderIssue(compareNumberDrafts(value.start, value.end, rules), order);
  return <Box role="group" aria-labelledby={label ? `${baseId}-label` : undefined}>
    {label ? <Box id={`${baseId}-label`} sx={{ typography: 'caption', mb: 0.5 }}>{label}</Box> : null}
    <FormGrid>
      <NumberInput {...rules} label={resolvedStartLabel} id={baseId} name={name && `${name}.start`} inputRef={inputRef}
        value={value.start} onChange={(start) => onChange({ ...value, start })} onBlur={onBlur}
        disabled={disabled} readOnly={readOnly} unitLabel={unitLabel} />
      <NumberInput {...rules} label={resolvedEndLabel} id={`${baseId}-end`} name={name && `${name}.end`}
        value={value.end} onChange={(end) => onChange({ ...value, end })} onBlur={onBlur}
        disabled={disabled} readOnly={readOnly} unitLabel={unitLabel} error={error || Boolean(orderIssue)} warning={warning}
        pending={pending} helperText={orderIssue && helperText && helperText !== orderIssue ? <>{helperText}<br />{orderIssue}</> : orderIssue ?? helperText} />
    </FormGrid>
  </Box>;
}
