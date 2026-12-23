import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { EditableList } from '../../ui/forms/EditableList';
import { NumberInput } from '../../ui/inputs/NumberInput';
import type { NumberRules } from '../../ui/inputs/numberDraft';
import { duplicateWavelengthIds, type DuplicateWavelengths, type WavelengthRow } from './wavelengthDraft';

export function WavelengthListEditor({ id, label, value, onChange, onBlur, disabled, readOnly, duplicatePolicy, errors,
  unitLabel = 'nm', ...rules }: NumberRules & {
  id?: string;
  label: string;
  value: readonly WavelengthRow[];
  onChange: (value: WavelengthRow[]) => void;
  onBlur?: () => void;
  disabled?: boolean;
  readOnly?: boolean;
  duplicatePolicy: DuplicateWavelengths;
  errors?: ReadonlyMap<string, string>;
  unitLabel?: string;
}) {
  const { t } = useTranslation('common');
  const generatedId = useId();
  const duplicate = duplicatePolicy === 'reject' ? duplicateWavelengthIds(value, rules) : undefined;
  return <EditableList label={label} value={value} onChange={onChange} disabled={disabled} readOnly={readOnly}
    createRow={() => ({ id: crypto.randomUUID(), wavelength: '' })}
    renderRow={(row, update, { index, disabled, readOnly }) => {
      const error = errors?.get(row.id);
      const repeated = duplicate?.has(row.id) ? t('wavelength.duplicate') : undefined;
      return <NumberInput {...rules} id={`${id ?? generatedId}-${row.id}`} label={t('wavelength.indexedLabel', { index: index + 1 })}
        value={row.wavelength} onChange={(wavelength) => update({ ...row, wavelength })} onBlur={onBlur}
        disabled={disabled} readOnly={readOnly} unitLabel={unitLabel} error={Boolean(error || repeated)}
        helperText={error && repeated && error !== repeated ? <>{error}<br />{repeated}</> : error ?? repeated} />;
    }} />;
}
