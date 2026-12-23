import { useState } from 'react';
import { outlinedInputClasses } from '@mui/material/OutlinedInput';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { QuantityInput } from '../../scientific-ui/quantities/QuantityInput';
import { QuantityRangeInput } from '../../scientific-ui/quantities/QuantityRangeInput';
import { ScientificValueDisplay } from '../../scientific-ui/quantities/ScientificValueDisplay';
import type { QuantityContract } from '../../scientific-ui/quantities/quantityDraft';
import { WavelengthListEditor } from '../../scientific-ui/wavelength/WavelengthListEditor';
import { NumberInput } from './NumberInput';
import { RangeInput } from './RangeInput';
import { ReadOnlyField } from './ReadOnlyField';
import { SearchSelect } from './SearchSelect';
import { shiftDecimal } from './numberDraft';

const wavelength: QuantityContract = {
  quantityKind: 'wavelength', units: [{ id: 'nm', label: 'nm' }, { id: 'um', label: 'µm' }],
  convert: (value, target) => shiftDecimal(value.magnitude, target === 'um' ? -3 : 3),
};

it('uses one border when keyboard focus reaches an input or dropdown', async () => {
  const user = userEvent.setup();
  render(<>
    <NumberInput label="Signal" value="12" onChange={vi.fn()} />
    <SearchSelect label="Mode" options={[{ value: 'a', label: 'Absorbance' }]} value="a" onChange={vi.fn()} />
  </>);

  for (const input of [screen.getByRole('textbox', { name: 'Signal' }), screen.getByRole('combobox', { name: 'Mode' })]) {
    await user.tab();
    expect(input).toHaveFocus();
    const border = input.closest(`.${outlinedInputClasses.root}`)?.querySelector(`.${outlinedInputClasses.notchedOutline}`);
    expect(border).toBeInstanceOf(HTMLElement);
    expect(border).toHaveStyle({ borderTopWidth: '2px' });
    expect(getComputedStyle(border!).outline).not.toContain('solid');
  }
});

it('keeps numeric drafts, the caret and wheel behavior and associates diagnostics with the input', async () => {
  const user = userEvent.setup();
  function Fixture() {
    const [value, setValue] = useState('');
    return <NumberInput label="Signal" required value={value} onChange={setValue} allowScientificNotation max={2} />;
  }
  render(<Fixture />);
  const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Signal' });
  await user.type(input, '1e-');
  expect(input).toHaveValue('1e-');
  expect(input).toHaveFocus();
  expect(input.selectionStart).toBe(3);
  expect(input).not.toHaveAccessibleDescription();
  fireEvent.wheel(input, { deltaY: -100 });
  await user.tab();
  expect(input).toHaveValue('1e-');
  expect(input).toHaveAccessibleDescription('Enter a complete number.');
  await user.clear(input);
  await user.paste('12.34');
  expect(input).toHaveValue('12.34');
  expect(input).toHaveAccessibleDescription('Enter a value less than or equal to 2.');
  fireEvent.compositionStart(input);
  fireEvent.change(input, { target: { value: '一' } });
  expect(input).not.toHaveAccessibleDescription();
  fireEvent.compositionEnd(input);
  expect(input).toHaveValue('一');
  expect(input).toHaveAccessibleDescription('Enter a valid number using . as the decimal point.');
});

it('keeps readonly values selectable and leaves invalid range endpoints in their entered order', () => {
  const change = vi.fn();
  render(<>
    <ReadOnlyField label="Sample" value="S000000000123" />
    <RangeInput label="Range" value={{ start: '10', end: '2' }} onChange={change} startLabel="From" endLabel="To" />
  </>);
  const sample = screen.getByRole<HTMLInputElement>('textbox', { name: 'Sample' });
  sample.select();
  expect(sample).toHaveAttribute('readonly');
  expect(sample).toBeEnabled();
  expect(sample.selectionEnd).toEqual(sample.value.length);
  expect(screen.getByRole('textbox', { name: 'From' })).toHaveValue('10');
  expect(screen.getByRole('textbox', { name: 'To' })).toHaveValue('2');
  expect(screen.getByRole('textbox', { name: 'To' })).toHaveAccessibleDescription('End value must be greater than start value.');
  expect(change).not.toHaveBeenCalled();
});

it('converts a quantity through its contract while blocking unsupported or incomplete conversions', async () => {
  const user = userEvent.setup();
  function Fixture({ contract = wavelength }: { contract?: QuantityContract }) {
    const [value, setValue] = useState({ magnitude: '546.10000000000001', unit: 'nm' });
    return <QuantityInput {...contract} label="Wavelength" value={value} onChange={setValue} />;
  }
  const { rerender } = render(<Fixture />);
  const magnitude = screen.getByRole('textbox', { name: 'Wavelength' });
  const unit = screen.getByRole('combobox', { name: 'Unit' });
  await user.selectOptions(unit, 'um');
  expect(magnitude).toHaveValue('0.54610000000000001');
  await user.clear(magnitude);
  await user.type(magnitude, '1.');
  await user.selectOptions(unit, 'nm');
  expect(magnitude).toHaveValue('1.');
  expect(unit).toHaveValue('um');
  expect(unit).toHaveAccessibleDescription('Cannot switch units while preserving the physical quantity.');
  await user.clear(magnitude);
  await user.type(magnitude, '0.6');
  rerender(<Fixture contract={{ ...wavelength, convert: undefined }} />);
  await user.selectOptions(unit, 'nm');
  expect(unit).toHaveValue('um');
});

it('compares mixed units after explicit conversion and keeps display rounding separate', () => {
  const value = { start: { magnitude: '546.10000000000001', unit: 'nm' }, end: { magnitude: '0.5461', unit: 'um' } };
  render(<>
    <QuantityRangeInput {...wavelength} value={value} onChange={vi.fn()} startLabel="From" endLabel="To" unitReadOnly />
    <ScientificValueDisplay label="Measurement" value={value.start} formatMagnitude={() => '546.10'} />
  </>);
  expect(screen.getByRole('textbox', { name: 'To' })).toHaveAccessibleDescription('End value must be greater than start value.');
  expect(screen.queryByRole('combobox', { name: 'Unit' })).toBeNull();
  expect(screen.getByText('546.10 nm')).toHaveAttribute('title', '546.10000000000001 nm');
  expect(value.start.magnitude).toBe('546.10000000000001');
});

it('preserves the selected ID while loading and identifies an unavailable reference', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  const selected = { value: 'known-id', label: 'Known resource' };
  const available = { value: 'next-id', label: 'Next resource' };
  const { rerender } = render(<SearchSelect label="Resource" options={[]} value="known-id" selectedOption={selected} onChange={onChange} loading />);
  const input = screen.getByRole('combobox', { name: 'Resource' });
  expect(input).toHaveValue('Known resource');
  expect(input).toHaveAccessibleDescription('Loading options…');
  rerender(<SearchSelect label="Resource" options={[available]} value="known-id" onChange={onChange} />);
  expect(input).toHaveValue('known-id');
  expect(input).toHaveAccessibleDescription('Selected reference is unavailable. Choose another.');
  expect(onChange).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Open options' }));
  await user.click(screen.getByRole('option', { name: 'Next resource' }));
  expect(onChange).toHaveBeenLastCalledWith('next-id');
});

it('adds, reorders and removes wavelength rows using stable ids, retaining the row error', async () => {
  const user = userEvent.setup();
  function Fixture() {
    const [rows, setRows] = useState([{ id: 'first', wavelength: '500' }, { id: 'second', wavelength: '700' }]);
    return <WavelengthListEditor label="Wavelengths" value={rows} onChange={setRows} duplicatePolicy="reject"
      errors={new Map([['second', '检查此波长。']])} />;
  }
  render(<Fixture />);
  const list = within(screen.getByRole('list', { name: 'Wavelengths' }));
  const second = list.getByRole('textbox', { name: 'Wavelength 2' });
  await user.click(list.getByRole('button', { name: 'Move row 2 up' }));
  expect(list.getByRole('textbox', { name: 'Wavelength 1' })).toBe(second);
  expect(second).toHaveAccessibleDescription('检查此波长。');
  await user.click(screen.getByRole('button', { name: 'Add row' }));
  const added = list.getByRole('textbox', { name: 'Wavelength 3' });
  await user.type(added, '500.0');
  expect(added).toHaveAccessibleDescription('Wavelengths must be unique.');
  await user.click(list.getByRole('button', { name: 'Delete row 2' }));
  expect(list.getByRole('textbox', { name: 'Wavelength 2' })).toBe(added);
  expect(added).not.toHaveAccessibleDescription();
});
