import { useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { FormCheckInputRow, FormUnitInput } from './FormControls';
import { FormNumberInput } from './FormNumberInput';

describe('FormNumberInput', () => {
  it('preserves exact decimal strings and uses text input with decimal inputMode', async () => {
    const user = userEvent.setup();
    function Fixture() {
      const [val, setVal] = useState('0.10');
      return (
        <FormNumberInput
          label="Data Interval"
          value={val}
          onValueChange={setVal}
          unit="nm"
          meta="0.1–5"
        />
      );
    }

    render(<Fixture />);
    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Data Interval' });
    expect(input).toHaveAttribute('type', 'text');
    expect(input).toHaveAttribute('inputmode', 'decimal');
    expect(input).toHaveValue('0.10');
    expect(input).toHaveStyle({ textAlign: 'right' });
    expect(screen.getByText('nm').closest('.wb-unit-slot')).toBeInTheDocument();
    expect(screen.getByText('0.1–5')).toBeInTheDocument();

    await user.clear(input);
    await user.type(input, '319.20');
    expect(input).toHaveValue('319.20');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('rejects scientific notation (e/E) on typing and paste with an immediate alert', async () => {
    const user = userEvent.setup();
    function Fixture() {
      const [val, setVal] = useState('');
      return <FormNumberInput label="Wavelength" value={val} onValueChange={setVal} unit="nm" />;
    }

    render(<Fixture />);
    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Wavelength' });

    await user.type(input, '1e5');
    expect(input).toHaveValue('1e5');
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByRole('alert')).toHaveTextContent('Scientific notation is not accepted in this field.');

    await user.clear(input);
    await user.paste('2.5E-3');
    expect(input).toHaveValue('2.5E-3');
    expect(screen.getByRole('alert')).toHaveTextContent('Scientific notation is not accepted in this field.');

    await user.clear(input);
    await user.type(input, '1e-');
    expect(input).toHaveValue('1e-');
    expect(screen.getByRole('alert')).toHaveTextContent('Scientific notation is not accepted in this field.');
  });

  it('preserves intermediate editing states without snapping back mid-edit', async () => {
    const user = userEvent.setup();
    function Fixture() {
      const [val, setVal] = useState('');
      return <FormNumberInput label="Offset" value={val} onValueChange={setVal} required />;
    }

    render(<Fixture />);
    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Offset' });

    for (const draft of ['-', '.', '0.']) {
      await user.click(input);
      await user.clear(input);
      await user.type(input, draft);
      expect(input).toHaveValue(draft);
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    }

    await user.tab();
    expect(input).toHaveValue('0.');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a complete number.');
  });

  it('validates integer, numeric inputMode, positive, min/max, and triggers onCommit', async () => {
    const user = userEvent.setup();
    const onCommit = vi.fn();
    function Fixture() {
      const [val, setVal] = useState('1');
      return (
        <FormNumberInput
          label="Cycles"
          value={val}
          onValueChange={setVal}
          onCommit={onCommit}
          integer
          positive
          min={1}
          max={10}
        />
      );
    }

    render(<Fixture />);
    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Cycles' });
    expect(input).toHaveAttribute('inputmode', 'numeric');

    await user.clear(input);
    await user.type(input, '0');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value greater than or equal to 1.');

    await user.clear(input);
    await user.type(input, '2.5');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter an integer.');

    await user.clear(input);
    await user.type(input, '12');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value less than or equal to 10.');

    await user.clear(input);
    await user.type(input, '3{Enter}');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(onCommit).toHaveBeenCalledWith('3');

    await user.tab();
    expect(onCommit).toHaveBeenLastCalledWith('3');
  });

  it('enforces positive > 0 when min is not provided', async () => {
    const user = userEvent.setup();
    function Fixture() {
      const [val, setVal] = useState('');
      return <FormNumberInput label="Integration" value={val} onValueChange={setVal} positive />;
    }

    render(<Fixture />);
    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Integration' });
    await user.type(input, '0');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value greater than 0.');
  });

  it('rejects scientific notation inside FormUnitInput and FormCheckInputRow', async () => {
    const user = userEvent.setup();
    function Fixture() {
      const [duration, setDuration] = useState('10');
      const [unit, setUnit] = useState<'min' | 'hr'>('min');
      const [checked, setChecked] = useState(true);
      const [limit, setLimit] = useState('1.5');
      return (
        <>
          <FormUnitInput
            label="Expire Time"
            value={duration}
            onValueChange={setDuration}
            unitValue={unit}
            onUnitChange={setUnit}
            unitOptions={[
              { value: 'min', label: 'min' },
              { value: 'hr', label: 'hr' },
            ]}
          />
          <FormCheckInputRow
            label="Upper Limit"
            checked={checked}
            onCheckedChange={setChecked}
            value={limit}
            onValueChange={setLimit}
            unit="Abs"
          />
        </>
      );
    }

    render(<Fixture />);
    const expire = screen.getByRole<HTMLInputElement>('textbox', { name: 'Expire Time' });
    await user.clear(expire);
    await user.type(expire, '1e2');
    expect(expire).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getAllByRole('alert')[0]).toHaveTextContent('Scientific notation is not accepted in this field.');

    const upper = screen.getByRole<HTMLInputElement>('textbox', { name: 'Upper Limit' });
    await user.clear(upper);
    await user.type(upper, '5E-1');
    expect(upper).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getAllByRole('alert')[1]).toHaveTextContent('Scientific notation is not accepted in this field.');
  });

  it('forwards composition events and suppresses transient errors during IME composition', () => {
    const onCompositionStart = vi.fn();
    const onCompositionEnd = vi.fn();
    function Fixture() {
      const [val, setVal] = useState('10');
      return (
        <FormNumberInput
          label="Start Wavelength"
          value={val}
          onValueChange={setVal}
          min={190}
          max={1100}
          onCompositionStart={onCompositionStart}
          onCompositionEnd={onCompositionEnd}
        />
      );
    }

    render(<Fixture />);
    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Start Wavelength' });
    fireEvent.focus(input);
    fireEvent.compositionStart(input);
    expect(onCompositionStart).toHaveBeenCalledTimes(1);
    fireEvent.change(input, { target: { value: '1e2' } });
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();

    fireEvent.compositionEnd(input);
    expect(onCompositionEnd).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('alert')).toHaveTextContent('Scientific notation is not accepted in this field.');
  });

  it('shows a single alert without duplicate messages on FormUnitInput blur', async () => {
    const user = userEvent.setup();
    function Fixture() {
      const [val, setVal] = useState('10');
      const [unit, setUnit] = useState<'s' | 'min'>('s');
      return (
        <FormUnitInput
          id="unit-blur"
          label="Hold Time"
          value={val}
          onValueChange={setVal}
          unitValue={unit}
          onUnitChange={setUnit}
          unitOptions={[
            { value: 's', label: 's' },
            { value: 'min', label: 'min' },
          ]}
          min={1}
        />
      );
    }

    render(<Fixture />);
    const input = screen.getByRole<HTMLInputElement>('textbox', { name: 'Hold Time' });
    await user.clear(input);
    await user.type(input, '-');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();

    await user.tab();
    const alerts = screen.getAllByRole('alert');
    expect(alerts).toHaveLength(1);
    expect(alerts[0]).toHaveTextContent('Enter a complete number.');
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input).toHaveAttribute('aria-describedby', alerts[0].id);
  });
});
