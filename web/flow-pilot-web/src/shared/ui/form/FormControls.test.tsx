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
} from './index';

describe('precision form primitives', () => {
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
});
