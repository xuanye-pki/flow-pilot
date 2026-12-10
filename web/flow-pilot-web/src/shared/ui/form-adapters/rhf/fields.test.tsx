import { useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useForm } from 'react-hook-form';
import { expect, it } from 'vitest';
import { z } from 'zod';
import { RHFAutocomplete, RHFCheckbox, RHFNumberInput, RHFQuantityInput, RHFSelect, RHFTextField } from './fields';

const schema = z.object({
  signal: z.string().regex(/^\d+$/u, 'Enter a whole number.'),
  name: z.string(),
  unit: z.object({ magnitude: z.string(), unit: z.string() }),
  method: z.string().nullable(),
  mode: z.enum(['a', 't']),
  enabled: z.boolean(),
});

function Fixture() {
  const [parameters, setParameters] = useState(true);
  const { control, setFocus, reset, formState, watch } = useForm({
    resolver: zodResolver(schema),
    mode: 'onBlur',
    defaultValues: { signal: '1', name: 'Sample', unit: { magnitude: '520', unit: 'nm' }, method: null, mode: 'a', enabled: false },
  });
  const { isDirty, touchedFields } = formState;
  return <>
    <button onClick={() => setParameters((visible) => !visible)}>Switch section</button>
    <button onClick={() => setFocus('signal')}>Focus signal</button>
    <button onClick={() => reset()}>Reset</button>
    {parameters ? <RHFNumberInput control={control} name="signal" label="Signal" /> : null}
    <RHFTextField control={control} name="name" label="Name" />
    <RHFQuantityInput control={control} name="unit" label="Wavelength" quantityKind="wavelength" units={[{ id: 'nm', label: 'nm' }]} />
    <RHFAutocomplete control={control} name="method" label="Method" options={[{ value: 'resource-1', label: 'Scan' }]} />
    <RHFSelect control={control} name="mode" label="Mode" options={[{ value: 'a', label: 'Absorbance' }, { value: 't', label: 'Transmittance' }]} />
    <RHFCheckbox control={control} name="enabled" label="Enabled" />
    <output>{isDirty ? 'dirty' : 'clean'} / {touchedFields.signal ? 'touched' : 'untouched'}</output>
    <div>{JSON.stringify(watch())}</div>
  </>;
}

it('binds typed values and validation, supports focus and reset, and retains unmounted section drafts', async () => {
  const user = userEvent.setup();
  render(<Fixture />);
  const signal = screen.getByRole('textbox', { name: 'Signal' });
  await user.click(screen.getByRole('button', { name: 'Focus signal' }));
  expect(signal).toHaveFocus();
  await user.clear(signal);
  await user.type(signal, '1.5');
  await user.tab();
  await waitFor(() => expect(signal).toHaveAccessibleDescription('Enter a whole number.'));
  expect(screen.getByText('dirty / touched')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Switch section' }));
  expect(screen.queryByRole('textbox', { name: 'Signal' })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Switch section' }));
  expect(screen.getByRole('textbox', { name: 'Signal' })).toHaveValue('1.5');

  await user.type(screen.getByRole('textbox', { name: 'Name' }), ' A');
  const magnitude = screen.getByRole('textbox', { name: 'Wavelength' });
  await user.clear(magnitude);
  await user.type(magnitude, '520.00');
  await user.click(screen.getByRole('combobox', { name: 'Method' }));
  await user.click(screen.getByRole('option', { name: 'Scan' }));
  await user.selectOptions(screen.getByRole('combobox', { name: 'Mode' }), 't');
  await user.click(screen.getByRole('checkbox', { name: 'Enabled' }));
  expect(screen.getByText(JSON.stringify({
    signal: '1.5', name: 'Sample A', unit: { magnitude: '520.00', unit: 'nm' }, method: 'resource-1', mode: 't', enabled: true,
  }))).toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Reset' }));
  expect(screen.getByRole('textbox', { name: 'Signal' })).toHaveValue('1');
  expect(screen.getByRole('textbox', { name: 'Signal' })).not.toHaveAccessibleDescription();
  expect(screen.getByRole('checkbox', { name: 'Enabled' })).not.toBeChecked();
  expect(screen.getByText('clean / untouched')).toBeInTheDocument();
}, 15_000);
