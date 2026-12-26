import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { FormCardGrid, FormInput, FormSectionCard, FormSelect } from '../../../shared/ui/form';
import { quantUnits } from '../domain/scanningQuantDraft';
import { normalizeWavelengthDecimal, type WavelengthDraftRow } from '../domain/wavelengthProgram';
import {
  analyticalIdPath,
  defaultWavelengthQuantSettings,
  firstBaseline,
  operandPath,
  peakOrdinate,
  type WavelengthQuantFields,
  type WavelengthQuantSettings,
} from '../domain/wavelengthQuantDraft';

type Operands = 'signalEndWavelengthId' | 'basePoint1WavelengthId' | 'basePoint2WavelengthId';

const pairGrid = {
  display: 'grid',
  gridTemplateColumns: 'minmax(0, 1fr)',
  gap: 1.25,
  '@container (min-width: 294px)': { gridTemplateColumns: 'repeat(2, minmax(0, 1fr))' },
};

const signalRow = {
  ...pairGrid,
  '& > :first-of-type': { gridColumn: '1 / -1' },
  '@container (min-width: 410px)': {
    gridTemplateColumns: 'minmax(150px, 1.4fr) repeat(2, minmax(0, 1fr))',
    '& > :first-of-type': { gridColumn: 'auto' },
  },
};

export function WavelengthQuantSection({
  value,
  rows,
  onChange,
  inputRef,
  feedback,
  readOnly = false,
  calibrationCards,
}: {
  value: WavelengthQuantFields;
  rows: readonly WavelengthDraftRow[];
  onChange: (fields: WavelengthQuantFields) => void;
  inputRef: (key: string) => (node: HTMLElement | null) => void;
  feedback: (key: string) => { error: boolean; helperText?: string };
  readOnly?: boolean;
  calibrationCards?: React.ReactNode;
}) {
  const { t } = useTranslation('methods');
  const q = value.quant ?? defaultWavelengthQuantSettings;
  const update = <K extends keyof WavelengthQuantSettings>(key: K, next: WavelengthQuantSettings[K]) =>
    onChange({ ...value, quant: { ...q, [key]: next } });
  const options = rows.map((row, index) => {
    const nm = normalizeWavelengthDecimal(row.input);
    return {
      value: row.id,
      label: nm ? `${nm} nm` : t('wavelengthQuant.rowOptionPending', { index: index + 1 }),
      disabled: !nm,
    };
  });
  const known = new Set(options.map((option) => option.value));
  const peak = peakOrdinate(q.ordinateMode);
  const metadataSelect = (key: 'concentrationUnit' | 'ordinateMode' | 'baselineMode', label: string, items: Array<{ value: string; label: string }>) => {
    const fb = feedback(operandPath(key));
    return (
      <FormSelect<string>
        key={key}
        label={label}
        value={q[key]}
        disabled={readOnly}
        options={items}
        inputRef={inputRef(operandPath(key))}
        error={fb.helperText ?? fb.error}
        onChange={(option) => update(key, option)}
      />
    );
  };
  const operand = (key: Operands | 'primary', label: string, active: boolean) => {
    const primary = key === 'primary';
    const path = primary ? analyticalIdPath : operandPath(key);
    const selected = (primary ? value.analyticalWavelengthId : q[key]) ?? '';
    const missing = selected !== '' && !known.has(selected);
    if (!active && !missing) return null;
    const fb = feedback(path);
    return (
      <FormSelect<string>
        key={key}
        label={label}
        value={selected}
        disabled={readOnly || (!active && !missing)}
        options={[
          ...options,
          ...(missing ? [{ value: selected, label: t('wavelengthQuant.missingBound'), disabled: true }] : []),
        ]}
        inputRef={inputRef(path)}
        error={fb.helperText ?? fb.error}
        onChange={(id) => {
          const next = id || null;
          if (primary) onChange({ ...value, analyticalWavelengthId: next });
          else update(key, next);
        }}
      />
    );
  };
  const nameField = operandPath('componentName');
  const nameFb = feedback(nameField);

  const signalFields = [
    metadataSelect('ordinateMode', t('beerLawQuant.ordinateMode'), [
      { value: 'Wavelength', label: t('beerLawQuant.ordinateWavelength') },
      { value: 'PeakHeight', label: t('beerLawQuant.ordinatePeakHeight') },
      { value: 'PeakArea', label: t('beerLawQuant.ordinatePeakArea') },
    ]),
    operand('primary', peak ? t('beerLawQuant.signalStart') : t('beerLawQuant.wavelength'), true),
    operand('signalEndWavelengthId', t('beerLawQuant.signalEnd'), peak),
  ].filter(Boolean);

  const baselineFields = [
    metadataSelect('baselineMode', t('beerLawQuant.baselineMode'), [
      { value: 'None', label: t('beerLawQuant.baselineNone') },
      { value: 'OnePoint', label: t('beerLawQuant.baselineOnePoint') },
      { value: 'TwoPoint', label: t('beerLawQuant.baselineTwoPoint') },
    ]),
    operand('basePoint1WavelengthId', t('beerLawQuant.basePoint1'), firstBaseline(q.baselineMode)),
    operand('basePoint2WavelengthId', t('beerLawQuant.basePoint2'), q.baselineMode === 'TwoPoint'),
  ].filter(Boolean);

  return (
    <Stack spacing={2} sx={{ maxWidth: 1080 }}>
      <Typography variant="h2" ref={inputRef('quant')} tabIndex={-1}>{t('beerLawQuant.title')}</Typography>

      <FormCardGrid sx={{ alignItems: 'start' }}>
        <FormSectionCard title={t('beerLawQuant.cardAnalyte')} contentSx={{ containerType: 'inline-size' }}>
          <Box sx={pairGrid}>
            <FormInput
              id="q-component"
              label={t('beerLawQuant.componentName')}
              required
              disabled={readOnly}
              value={q.componentName}
              inputRef={inputRef(nameField)}
              error={nameFb.helperText ?? nameFb.error}
              maxLength={200}
              onChange={(event) => update('componentName', event.target.value)}
            />
            {metadataSelect('concentrationUnit', t('beerLawQuant.concentrationUnit'), quantUnits.map((unit) => ({ value: unit, label: unit })))}
          </Box>
        </FormSectionCard>

        <FormSectionCard title={t('beerLawQuant.cardSignal')} contentSx={{ containerType: 'inline-size' }}>
          <Box sx={signalFields.length <= 2 ? pairGrid : signalRow}>
            {signalFields}
          </Box>
          <Box sx={baselineFields.length === 1 ? {} : baselineFields.length === 2 ? pairGrid : signalRow}>
            {baselineFields}
          </Box>
        </FormSectionCard>

        {calibrationCards}
      </FormCardGrid>
    </Stack>
  );
}
