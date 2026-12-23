import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import { FormGrid } from '../../ui/forms/FormLayout';
import { rangeOrderIssue, type RangeDraft, type RangeOrder } from '../../ui/inputs/rangeDraft';
import { parseNumberDraft } from '../../ui/inputs/numberDraft';
import type { FieldProps } from '../../ui/inputs/FieldProps';
import { QuantityInput, type QuantityInputProps } from './QuantityInput';
import { compareQuantities, hasQuantityUnit, type QuantityDraft } from './quantityDraft';

export interface QuantityRangeInputProps extends FieldProps<RangeDraft<QuantityDraft>>,
  Pick<QuantityInputProps, 'quantityKind' | 'units' | 'convert' | 'unitReadOnly' | 'min' | 'max' | 'allowNegative' | 'integer' | 'allowScientificNotation'> {
  startLabel?: ReactNode;
  endLabel?: ReactNode;
  startError?: string;
  endError?: string;
  order?: RangeOrder;
}

export function QuantityRangeInput({ id, name, label, value, onChange, inputRef, error, helperText, warning, pending,
  order, startLabel, endLabel, startError, endError, ...field }: QuantityRangeInputProps) {
  const { t } = useTranslation('common');
  const resolvedStartLabel = startLabel ?? t('range.startLabel');
  const resolvedEndLabel = endLabel ?? t('range.endLabel');
  const generatedId = useId();
  const baseId = id ?? generatedId;
  const comparison = compareQuantities(value.start, value.end, field, field);
  const validEndpoints = [value.start, value.end].every(({ magnitude, unit }) => (
    hasQuantityUnit(unit, field) && parseNumberDraft(magnitude, field).status === 'valid'
  ));
  const issue = comparison === undefined && validEndpoints ? t('quantity.rangeConversionFailed') : rangeOrderIssue(comparison, order);
  const endHelp = endError ?? helperText;
  return <Box role="group" aria-labelledby={label ? `${baseId}-label` : undefined}>
    {label ? <Box id={`${baseId}-label`} sx={{ typography: 'caption', mb: 0.5 }}>{label}</Box> : null}
    <FormGrid>
      <QuantityInput {...field} label={resolvedStartLabel} id={baseId} name={name && `${name}.start`} inputRef={inputRef}
        value={value.start} error={Boolean(startError)} helperText={startError} onChange={(start) => onChange({ ...value, start })} />
      <QuantityInput {...field} label={resolvedEndLabel} id={`${baseId}-end`} name={name && `${name}.end`}
        value={value.end} onChange={(end) => onChange({ ...value, end })} error={error || Boolean(issue || endError)} warning={warning}
        pending={pending} helperText={issue && endHelp && endHelp !== issue ? <>{endHelp}<br />{issue}</> : issue ?? endHelp} />
    </FormGrid>
  </Box>;
}
