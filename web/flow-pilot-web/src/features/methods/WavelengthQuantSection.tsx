import { useTranslation } from 'react-i18next';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { FormField, FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { SearchSelect, type SelectOption } from '../../shared/ui/inputs/SearchSelect';
import { quantUnits } from './scanningQuantDraft';
import { normalizeWavelengthDecimal, type WavelengthDraftRow } from './wavelengthProgram';
import {
  analyticalIdPath, defaultWavelengthQuantSettings, firstBaseline, operandPath, peakOrdinate,
  type WavelengthQuantFields, type WavelengthQuantSettings,
} from './wavelengthQuantDraft';

type Operands = 'signalEndWavelengthId' | 'basePoint1WavelengthId' | 'basePoint2WavelengthId';

export function WavelengthQuantSection({ value, rows, onChange, inputRef, feedback }: {
  value: WavelengthQuantFields;
  rows: readonly WavelengthDraftRow[];
  onChange: (fields: WavelengthQuantFields) => void;
  inputRef: (key: string) => (node: HTMLElement | null) => void;
  feedback: (key: string) => { error: boolean; helperText?: string };
}) {
  const { t } = useTranslation('methods');
  const q = value.quant ?? defaultWavelengthQuantSettings;
  const update = <K extends keyof WavelengthQuantSettings>(key: K, next: WavelengthQuantSettings[K]) =>
    onChange({ ...value, quant: { ...q, [key]: next } });
  const options: SelectOption[] = rows.map((row, index) => {
    const nm = normalizeWavelengthDecimal(row.input);
    return { value: row.id, label: nm ? t('wavelengthQuant.rowOptionValid', { index: index + 1, wavelength: nm }) : t('wavelengthQuant.rowOptionPending', { index: index + 1 }),
      disabled: !nm, disabledReason: !nm ? t('wavelengthQuant.rowOptionDisabled') : undefined };
  });
  const known = new Set(options.map(option => option.value));
  const peak = peakOrdinate(q.ordinateMode);
  const metadataSelect = (key: 'concentrationUnit' | 'ordinateMode' | 'baselineMode', label: string, items: SelectOption[]) =>
    <SearchSelect label={label} value={q[key]} required clearable={false} options={items}
      inputRef={inputRef(operandPath(key))} {...feedback(operandPath(key))}
      onChange={option => { if (option !== null) update(key, option); }} />;
  const operand = (key: Operands | 'primary', label: string, active: boolean) => {
    const primary = key === 'primary';
    const path = primary ? analyticalIdPath : operandPath(key);
    const selected = (primary ? value.analyticalWavelengthId : q[key]) ?? null;
    const missing = selected !== null && !known.has(selected);
    return <SearchSelect label={label} value={selected} required={active} disabled={!active && !missing}
      options={options} inputRef={inputRef(path)} {...feedback(path)}
      selectedOption={missing ? { value: selected, label: t('wavelengthQuant.missingBound'), disabled: true, disabledReason: t('wavelengthQuant.missingBoundReason') } : undefined}
      onChange={id => { if (primary) onChange({ ...value, analyticalWavelengthId: id }); else update(key, id); }} />;
  };
  const nameField = operandPath('componentName');
  return <Stack spacing={1.5}>
    <Typography variant="h2" ref={inputRef('quant')} tabIndex={-1}>{t('scanningQuant.sectionTitle')}</Typography>
    <FormSection title={t('scanningQuant.analyteSection')}>
      <FormGrid>
        <FormField label={t('scanningQuant.componentName')} {...feedback(nameField)}>
          {({ id, ...attributes }) => <TextField id={id} size="small" fullWidth value={q.componentName}
            inputRef={inputRef(nameField)} onChange={event => update('componentName', event.target.value)}
            error={feedback(nameField).error} slotProps={{ htmlInput: { ...attributes, maxLength: 200 } }} />}
        </FormField>
        {metadataSelect('concentrationUnit', t('scanningQuant.concentrationUnit'), quantUnits.map(unit => ({ value: unit, label: unit })))}
      </FormGrid>
    </FormSection>
    <FormSection title={t('scanningQuant.signalSection')}>
      <FormGrid>
        {metadataSelect('ordinateMode', t('scanningQuant.ordinateMode'), [{ value: 'Wavelength', label: t('scanningQuant.ordinateWavelength') },
          { value: 'PeakHeight', label: t('scanningQuant.ordinatePeakHeight') }, { value: 'PeakArea', label: t('scanningQuant.ordinatePeakArea') }])}
        {operand('primary', peak ? t('scanningQuant.signalStart') : t('scanningQuant.quantWavelength'), true)}
        {operand('signalEndWavelengthId', t('scanningQuant.signalEnd'), peak)}
      </FormGrid>
    </FormSection>
    <FormSection title={t('scanningQuant.baselineSection')}>
      <FormGrid>
        {metadataSelect('baselineMode', t('scanningQuant.baselineMode'), [{ value: 'None', label: t('scanningQuant.baselineNone') },
          { value: 'OnePoint', label: t('scanningQuant.baselineOnePoint') }, { value: 'TwoPoint', label: t('scanningQuant.baselineTwoPoint') }])}
        {operand('basePoint1WavelengthId', t('scanningQuant.basePoint1'), firstBaseline(q.baselineMode))}
        {operand('basePoint2WavelengthId', t('scanningQuant.basePoint2'), q.baselineMode === 'TwoPoint')}
      </FormGrid>
    </FormSection>
  </Stack>;
}
