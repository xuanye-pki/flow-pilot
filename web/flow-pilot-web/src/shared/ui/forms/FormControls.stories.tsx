import { useState } from 'react';
import Box from '@mui/material/Box';
import OutlinedInput from '@mui/material/OutlinedInput';
import Stack from '@mui/material/Stack';
import type { Meta, StoryObj } from '@storybook/react-vite';
import { QuantityInput } from '../../scientific-ui/quantities/QuantityInput';
import { QuantityRangeInput } from '../../scientific-ui/quantities/QuantityRangeInput';
import { ScientificValueDisplay } from '../../scientific-ui/quantities/ScientificValueDisplay';
import type { QuantityContract, QuantityDraft } from '../../scientific-ui/quantities/quantityDraft';
import { WavelengthListEditor } from '../../scientific-ui/wavelength/WavelengthListEditor';
import type { WavelengthRow } from '../../scientific-ui/wavelength/wavelengthDraft';
import { IntegerInput, NumberInput } from '../inputs/NumberInput';
import { RangeInput } from '../inputs/RangeInput';
import type { RangeDraft } from '../inputs/rangeDraft';
import { ReadOnlyField } from '../inputs/ReadOnlyField';
import { SearchSelect, type SelectOption } from '../inputs/SearchSelect';
import { shiftDecimal } from '../inputs/numberDraft';
import { EditableList } from './EditableList';
import { FormField, FormGrid, FormSection } from './FormLayout';
import { ValidationSummary } from './ValidationSummary';
import { formControlSx } from './formStyles';

const modes = [{ value: 'a', label: 'Absorbance (A)' }, { value: 't', label: 'Transmittance (%T)' },
  { value: 'e', label: 'Energy (E)', disabled: true, disabledReason: 'No energy channel in this configuration.' }] as const satisfies readonly SelectOption[];

const wavelengthContract: QuantityContract = {
  quantityKind: 'wavelength',
  units: [{ id: 'nm', label: 'nm' }, { id: 'µm', label: 'µm' }],
  convert: ({ magnitude, unit }, toUnit) => shiftDecimal(magnitude, unit === 'nm' && toUnit === 'µm' ? -3 : 3),
};

type State = 'default' | 'filled' | 'disabled' | 'readOnly' | 'error' | 'required';

function Gallery({ state }: { state: State }) {
  const filled = state === 'filled' || state === 'readOnly' || state === 'disabled';
  const disabled = state === 'disabled';
  const readOnly = state === 'readOnly';
  const required = state === 'required';
  const error = state === 'error';
  const [number, setNumber] = useState(filled ? '-1.25e-3' : error ? '12nm' : '');
  const [integer, setInteger] = useState(filled ? '6' : error ? '2.5' : '');
  const [range, setRange] = useState<RangeDraft>({ start: filled || error ? '1' : '', end: error ? '0' : filled ? '2' : '' });
  const [mode, setMode] = useState<string | null>(filled ? 'a' : error ? 'retired' : null);
  const [quantity, setQuantity] = useState<QuantityDraft>({ magnitude: filled ? '546.10000000000001' : error ? '1.2e-' : '', unit: 'nm' });
  const [band, setBand] = useState<RangeDraft<QuantityDraft>>({
    start: { magnitude: filled || error ? '420' : '', unit: 'nm' }, end: { magnitude: error ? '390' : filled ? '670' : '', unit: 'nm' },
  });
  const [rows, setRows] = useState<WavelengthRow[]>(filled || error ? [
    { id: 'row-a', wavelength: '420' }, { id: 'row-b', wavelength: error ? '420.0' : '520' },
  ] : []);
  const [labels, setLabels] = useState(filled ? [{ id: 'label-a', name: 'Blank' }] : []);
  const flags = { disabled, readOnly, required };

  return <Stack spacing={2}>
    <FormSection title="Common fields" collapsible disabledReason={disabled ? 'This form is currently read-only.' : undefined}>
      <FormGrid>
        <FormField label="Sample name" id="sample-name" required={required} disabled={disabled} error={error}
          helperText={error ? 'A sample with this name already exists.' : undefined}>
          {({ id, ...attributes }) => <OutlinedInput id={id} size="small" fullWidth inputProps={attributes} sx={formControlSx}
            required={required} defaultValue={filled || error ? 'Sample A' : ''} disabled={disabled} readOnly={readOnly} error={error} />}
        </FormField>
        <Box sx={{ gridColumn: '1 / -1' }}>
          <ReadOnlyField label="Reference range" value={filled ? '400–700 nm' : '—'} disabled={disabled} layout="horizontal" />
        </Box>
        <NumberInput {...flags} id="sample-signal" label="Signal" value={number} onChange={setNumber} allowScientificNotation unitLabel="A" />
        <IntegerInput {...flags} label="Replicates" value={integer} onChange={setInteger} min={1} max={20} allowNegative={false} />
        <SearchSelect {...flags} label="Signal mode" options={modes} value={mode} onChange={setMode} />
        <Box sx={{ gridColumn: '1 / -1' }}>
          <RangeInput {...flags} label="Display range" value={range} onChange={setRange} />
        </Box>
        <Box sx={{ gridColumn: '1 / -1' }}>
          <EditableList label="Sample list" value={labels} onChange={setLabels} disabled={disabled} readOnly={readOnly}
            createRow={() => ({ id: crypto.randomUUID(), name: '' })}
            renderRow={(row, update, { index, disabled, readOnly }) => <FormField label={`Sample ${index + 1}`} disabled={disabled}>
              {({ id, ...attributes }) => <OutlinedInput id={id} inputProps={attributes} value={row.name} size="small" fullWidth
                disabled={disabled} readOnly={readOnly} onChange={(event) => update({ ...row, name: event.target.value })} />}
            </FormField>} />
        </Box>
      </FormGrid>
    </FormSection>
    <FormSection title="Scientific parameters">
      <FormGrid>
        <QuantityInput {...flags} {...wavelengthContract} label="Wavelength" value={quantity} onChange={setQuantity}
          allowScientificNotation error={error} helperText={error ? 'Enter a complete number.' : undefined} />
        <ScientificValueDisplay label="Measured wavelength" value={filled ? { magnitude: '546.1000000003', unit: 'nm' } : null}
          formatMagnitude={(magnitude) => Number(magnitude).toFixed(3)} />
        <Box sx={{ gridColumn: '1 / -1' }}>
          <QuantityRangeInput {...flags} {...wavelengthContract} label="Band" value={band} onChange={setBand} unitReadOnly />
        </Box>
        <Box sx={{ gridColumn: '1 / -1' }}>
          <WavelengthListEditor {...flags} label="Wavelength list" value={rows} onChange={setRows} duplicatePolicy="reject" />
        </Box>
      </FormGrid>
    </FormSection>
    {error ? <ValidationSummary issues={[{ path: 'sample-signal', sectionId: 'sample', message: 'Signal format is invalid.', severity: 'error' }]}
      onLocate={({ path }) => document.getElementById(path)?.focus()} /> : null}
  </Stack>;
}

const meta = { title: 'Form controls/Gallery', component: Gallery } satisfies Meta<typeof Gallery>;
export default meta;
type Story = StoryObj<typeof meta>;

export const Default: Story = { args: { state: 'default' } };
export const Filled: Story = { args: { state: 'filled' } };
export const Disabled: Story = { args: { state: 'disabled' } };
export const ReadOnly: Story = { args: { state: 'readOnly' } };
export const Error: Story = { args: { state: 'error' } };
export const Required: Story = { args: { state: 'required' } };
