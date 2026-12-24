import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import {
  FormCardGrid,
  FormField,
  FormInput,
  FormRadioGroup,
  FormSectionCard,
  FormSegmented,
  FormSelect,
  FormSlider,
  FormSwitchRow,
  FormUnitInput,
} from './index';

describe('precision form primitives', () => {
  it('links field feedback to the same control as validation changes', () => {
    const field = (invalid: boolean) => (
      <FormField label="Name" error={invalid} helperText={invalid ? 'Required' : undefined}
        warning={!invalid && 'Duplicate'} pending={!invalid && 'Checking'}>
        {attributes => <input {...attributes} />}
      </FormField>
    );
    const { rerender } = render(field(true));
    const input = screen.getByRole('textbox', { name: 'Name' });
    expect(input).toBeInvalid();
    expect(input).toHaveAccessibleDescription('Required');
    expect(screen.getByRole('alert')).toHaveTextContent('Required');
    rerender(field(false));
    expect(input).toBeValid();
    expect(input).toHaveAttribute('aria-busy', 'true');
    expect(input).toHaveAccessibleDescription('Duplicate Checking');
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('uses a dropdown beyond four choices and preserves numeric values and disabled options', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const options = [1, 2, 3, 4, 5].map(value => ({ value, label: String(value), disabled: value === 3 }));
    const { rerender } = render(
      <FormSegmented label="Speed" value={1} options={options.slice(0, 4)} onChange={onChange} />,
    );
    expect(screen.getByRole('button', { name: '3' })).toBeDisabled();
    rerender(<FormSegmented label="Speed" value={1} options={options} onChange={onChange} />);
    await user.click(screen.getByRole('combobox', { name: /Speed/ }));
    expect(screen.getByRole('option', { name: '3' })).toHaveAttribute('aria-disabled', 'true');
    await user.click(screen.getByRole('option', { name: '5' }));
    expect(onChange).toHaveBeenCalledWith(5);
  });

  it('supports compactSymbols up to 5 and allowNumericWindowPresets up to 7 before falling back to FormSelect', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const five = ['A', '%T', '%R', 'E1', 'E2'].map(value => ({ value, label: value }));
    const seven = [5, 9, 13, 19, 25, 37, 49].map(value => ({ value, label: String(value) }));
    const eight = [...seven, { value: 61, label: '61' }];

    const { rerender } = render(
      <FormSegmented label="Mode" value="A" options={five} compactSymbols onChange={onChange} />,
    );
    expect(screen.getAllByRole('button')).toHaveLength(5);

    rerender(
      <FormSegmented label="Window width" value={9} options={seven} numeric allowNumericWindowPresets onChange={onChange} />,
    );
    const widthButtons = screen.getAllByRole('button');
    expect(widthButtons).toHaveLength(7);
    expect(widthButtons[0]).toHaveClass('tabular-nums');
    await user.click(screen.getByRole('button', { name: '37' }));
    expect(onChange).toHaveBeenCalledWith(37);

    rerender(
      <FormSegmented label="Window width" value={9} options={eight} numeric allowNumericWindowPresets onChange={onChange} />,
    );
    expect(screen.getByRole('combobox', { name: /Window width/ })).toBeInTheDocument();
  });

  it('renders FormSectionCard with step badge, meta, tooltip button, and FormCardGrid', () => {
    render(
      <FormCardGrid>
        <FormSectionCard step={1} title="General" meta="Scan" tooltip="Method metadata">
          <FormField label="Name" htmlFor="m-name" required tooltip="Display name" error="Required">
            <input id="m-name" />
          </FormField>
        </FormSectionCard>
      </FormCardGrid>,
    );

    expect(screen.getByText('01')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: /General/ })).toBeInTheDocument();
    expect(screen.getByText('Scan')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'About General' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'About Name' })).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('Required');
  });

  it('renders FormInput with prefix and unit slots', async () => {
    const user = userEvent.setup();
    function Fixture() {
      const [val, setVal] = useState('UV-1');
      return <FormInput label="Code" value={val} onChange={(e) => setVal(e.target.value)} prefix="ID" unit="txt" />;
    }

    render(<Fixture />);
    expect(screen.getByText('ID').closest('.wb-prefix-slot')).toBeInTheDocument();
    expect(screen.getByText('txt').closest('.wb-unit-slot')).toBeInTheDocument();
    const input = screen.getByRole('textbox', { name: 'Code' });
    await user.type(input, '9');
    expect(input).toHaveValue('UV-19');
  });

  it('supports FormSegmented, FormSelect, FormRadioGroup, FormSlider, and FormSwitchRow', async () => {
    const user = userEvent.setup();
    const onSelect = vi.fn();
    const onSeg = vi.fn();
    const onRadio = vi.fn();
    const onSlide = vi.fn();
    const onSwitch = vi.fn();

    render(
      <>
        <FormSegmented
          label="Scan Mode"
          value="A"
          onChange={onSeg}
          options={[
            { value: 'A', label: 'Absorbance' },
            { value: 'T', label: 'Transmittance' },
          ]}
        />
        <FormSelect
          label="Lamp"
          value="deuterium"
          onChange={onSelect}
          options={[
            { value: 'deuterium', label: 'Deuterium' },
            { value: 'tungsten', label: 'Tungsten' },
          ]}
        />
        <FormRadioGroup
          label="Baseline"
          value="none"
          onChange={onRadio}
          options={[
            { value: 'none', label: 'None' },
            { value: 'auto', label: 'Auto' },
          ]}
        />
        <FormSlider label="Gain" value={2} valueText="2x" min={1} max={4} onChange={onSlide} />
        <FormSwitchRow label="Save to DB" checked={false} onChange={onSwitch} tooltip="Persist raw data" />
      </>,
    );

    await user.click(screen.getByRole('button', { name: 'Transmittance' }));
    expect(onSeg).toHaveBeenCalledWith('T');

    await user.click(screen.getByRole('combobox', { name: 'Lamp' }));
    await user.click(screen.getByRole('option', { name: 'Tungsten' }));
    expect(onSelect).toHaveBeenCalledWith('tungsten');

    await user.click(screen.getByRole('radio', { name: 'Auto' }));
    expect(onRadio).toHaveBeenCalledWith('auto');

    expect(screen.getByText('2x')).toBeInTheDocument();
    await user.click(screen.getByRole('switch', { name: 'Save to DB' }));
    expect(onSwitch).toHaveBeenCalledWith(true);
    expect(screen.getByRole('button', { name: 'About Save to DB' })).toBeInTheDocument();
  });

  it('keeps FormUnitInput validation synced across typing, blur, unit switch, keyboard path, and single alert', async () => {
    const user = userEvent.setup();
    const onCommit = vi.fn();

    function Fixture() {
      const [val, setVal] = useState('10');
      const [unit, setUnit] = useState<'s' | 'min'>('s');
      return (
        <FormUnitInput
          id="cycle-int"
          label="Cycle Interval"
          value={val}
          onValueChange={setVal}
          onCommit={onCommit}
          unitValue={unit}
          onUnitChange={setUnit}
          unitOptions={[
            { value: 's', label: 's' },
            { value: 'min', label: 'min' },
          ]}
          required
          min={1}
          max={120}
        />
      );
    }

    render(<Fixture />);
    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Cycle Interval' });
    const unitSelect = screen.getByRole('combobox', { name: 'Cycle Interval unit' });

    // Keyboard path: focus input -> clear -> empty is quiet while editing, required alert on Tab to unit select.
    await user.clear(input);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(input).not.toHaveAttribute('aria-invalid');

    await user.tab();
    expect(unitSelect).toHaveFocus();
    expect(onCommit).toHaveBeenCalledWith('');
    const emptyAlerts = screen.getAllByRole('alert');
    expect(emptyAlerts).toHaveLength(1);
    expect(emptyAlerts[0]).toHaveTextContent('Enter a number.');
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input).toHaveAttribute('aria-describedby', emptyAlerts[0].id);

    // Incomplete decimal is silent while typing, then renders exactly one alert on blur without rewriting draft.
    await user.tab({ shift: true });
    expect(input).toHaveFocus();
    await user.type(input, '0.');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(input).not.toHaveAttribute('aria-invalid');

    await user.tab();
    expect(unitSelect).toHaveFocus();
    expect(input).toHaveValue('0.');
    const incompleteAlerts = screen.getAllByRole('alert');
    expect(incompleteAlerts).toHaveLength(1);
    expect(incompleteAlerts[0]).toHaveTextContent('Enter a complete number.');
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input).toHaveAttribute('aria-describedby', incompleteAlerts[0].id);

    // Switching unit via keyboard preserves raw draft and returns focus to unit combobox.
    await user.keyboard('{ArrowDown}');
    const minOption = await screen.findByRole('option', { name: 'min' });
    await user.click(minOption);
    expect(unitSelect).toHaveTextContent('min');
    expect(unitSelect).toHaveFocus();
    expect(input).toHaveValue('0.');
    expect(screen.getAllByRole('alert')).toHaveLength(1);

    // 0, negative, decimal, out-of-range, and scientific notation behavior.
    await user.clear(input);
    await user.type(input, '0');
    expect(screen.getAllByRole('alert')).toHaveLength(1);
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value greater than or equal to 1.');

    await user.clear(input);
    await user.type(input, '-5');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value greater than or equal to 1.');

    await user.clear(input);
    await user.type(input, '12.50{Enter}');
    expect(input).toHaveValue('12.50');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(onCommit).toHaveBeenLastCalledWith('12.50');

    await user.clear(input);
    await user.type(input, '200');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value less than or equal to 120.');

    await user.clear(input);
    await user.type(input, '1e2');
    expect(screen.getByRole('alert')).toHaveTextContent('Scientific notation is not accepted in this field.');
  });

  it('disables both controls and suppresses local validation errors when FormUnitInput is disabled', () => {
    render(
      <FormUnitInput
        id="disabled-unit"
        label="Expire Time"
        value="1e2"
        onValueChange={() => undefined}
        unitValue="hours"
        onUnitChange={() => undefined}
        unitOptions={[{ value: 'hours', label: 'hours' }]}
        disabled
        min={1}
      />,
    );

    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Expire Time' });
    const unit = screen.getByRole('combobox', { name: 'Expire Time unit' });
    expect(input).toBeDisabled();
    expect(unit).toHaveAttribute('aria-disabled', 'true');
    expect(input).not.toHaveAttribute('aria-invalid');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
