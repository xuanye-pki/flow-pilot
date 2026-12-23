import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import NativeSelect from '@mui/material/NativeSelect';
import OutlinedInput from '@mui/material/OutlinedInput';
import { FormField } from '../../ui/forms/FormLayout';
import { formControlSx } from '../../ui/forms/formStyles';
import { NumberInput, type NumberInputProps } from '../../ui/inputs/NumberInput';
import type { FieldProps } from '../../ui/inputs/FieldProps';
import { convertQuantity, type QuantityDraft, type QuantityContract } from './quantityDraft';

export interface QuantityInputProps extends FieldProps<QuantityDraft>, QuantityContract,
  Pick<NumberInputProps, 'min' | 'max' | 'allowNegative' | 'integer' | 'allowScientificNotation'> {
  unitReadOnly?: boolean;
  unitName?: string;
  unitLabel?: string;
}

export function QuantityInput({ id, name, value, onChange, units, quantityKind, convert, unitReadOnly, unitName,
  unitLabel, helperText, error, ...field }: QuantityInputProps) {
  const { t } = useTranslation('common');
  const resolvedUnitLabel = unitLabel ?? t('quantity.unitLabel');
  const generatedId = useId();
  const controlId = id ?? generatedId;
  const [failedConversion, setFailedConversion] = useState<{ magnitude: string; unit: string }>();
  const selectedUnit = units.find((unit) => unit.id === value.unit);
  const unknownUnit = selectedUnit ? undefined : t('quantity.invalidUnit');
  const fixedUnit = field.readOnly || unitReadOnly || units.length < 2;
  const conversionFailed = failedConversion?.magnitude === value.magnitude && failedConversion?.unit === value.unit;
  const unitIssue = unknownUnit ?? (conversionFailed ? t('quantity.conversionFailed') : undefined);
  const number = <NumberInput {...field} id={controlId} name={name ? `${name}.magnitude` : undefined}
    error={error || Boolean(unknownUnit)} helperText={fixedUnit && unitIssue ? <>{helperText}{helperText ? <br /> : null}{unitIssue}</> : helperText}
    value={value.magnitude} onChange={(magnitude) => { setFailedConversion(undefined); onChange({ ...value, magnitude }); }}
    unitLabel={fixedUnit ? selectedUnit?.label ?? value.unit : undefined} />;
  if (fixedUnit) return number;
  return <Box sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'flex-start', gap: 1 }} data-quantity-kind={quantityKind}>
    <Box sx={{ flex: '3 1 9rem', minWidth: 0 }}>{number}</Box>
    <Box sx={{ flex: '1 1 6rem', minWidth: 0 }}>
      <FormField id={`${controlId}-unit`} label={resolvedUnitLabel} disabled={field.disabled} error={Boolean(unitIssue)} helperText={unitIssue}>
        {(attributes) => <NativeSelect fullWidth disabled={field.disabled} value={value.unit}
          input={<OutlinedInput size="small" error={Boolean(unitIssue)} sx={formControlSx} />}
          inputProps={{ ...attributes, name: unitName ?? (name && `${name}.unit`) }}
          onBlur={field.onBlur} onChange={(event) => {
            const next = convertQuantity(value, event.target.value, { quantityKind, units, convert }, field);
            if (next) {
              setFailedConversion(undefined);
              onChange(next);
            } else {
              setFailedConversion({ magnitude: value.magnitude, unit: value.unit });
            }
          }}>
          {unknownUnit ? <option value={value.unit} disabled>{value.unit || t('quantity.selectUnit')}</option> : null}
          {units.map((unit) => <option key={unit.id} value={unit.id}>{unit.label}</option>)}
        </NativeSelect>}
      </FormField>
    </Box>
  </Box>;
}
