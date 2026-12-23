import { useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { calibrationFields } from './calibrationDraft';
import { CalibrationModel, MethodCalibrationSection } from './MethodCalibrationSection';

function WorkingCalibration() {
  const [value, onChange] = useState(calibrationFields);
  return <CalibrationModel value={value} onChange={onChange} inputRef={() => () => {}} feedback={() => ({ error: false })} />;
}

const fields = [
  ['Require periodic recalibration', 'Recalibration interval', '7'],
  ['Check R²', 'R² limit', '0.995'],
  ['Check standard tolerance', 'Standard tolerance', '5'],
  ['Check control tolerance', 'Control tolerance', '10'],
] as const;

describe('Calibration method settings', () => {
  it.each(fields)('disables a valid inactive %s input without changing its value', async (toggleName, inputName, value) => {
    const user = userEvent.setup();
    render(<WorkingCalibration />);
    const toggle = screen.getByRole('checkbox', { name: toggleName });
    const input = screen.getByRole('textbox', { name: inputName });
    expect(toggle).toBeChecked();
    expect(input).toBeEnabled();
    await user.click(toggle);
    expect(input).toBeDisabled();
    expect(input).toHaveValue(value);
    await user.click(toggle);
    expect(input).toBeEnabled();
    expect(input).toHaveValue(value);
  });

  it('keeps invalid inactive input focusable, allows a keyboard repair, and disables it only on leaving the valid input', async () => {
    const user = userEvent.setup();
    render(<WorkingCalibration />);
    const toggle = screen.getByRole('checkbox', { name: 'Check R²' });
    const input = screen.getByRole('textbox', { name: 'R² limit' });
    fireEvent.change(input, { target: { value: '0.' } });
    await user.click(toggle);
    expect(input).toHaveValue('0.');
    expect(input).toBeEnabled();
    expect(input).toHaveAccessibleDescription(/Still needs to be corrected even when disabled/);
    await user.click(input);
    await user.clear(input);
    await user.keyboard('0.978');
    expect(input).toHaveValue('0.978');
    expect(input).toHaveFocus();
    expect(input).toBeEnabled();
    await user.tab();
    expect(input).not.toHaveFocus();
    expect(input).toBeDisabled();
  });

  it('can explicitly select the only effective standard when activating prepared Single', async () => {
    const user = userEvent.setup();
    const id = '988ad641-d8cf-46f9-967d-bfbd07e26153';
    function ActivatedSingle() {
      const [value, onChange] = useState(() => ({ ...calibrationFields(), type: 'SingleStandard', standardLevel: '' }));
      return <><MethodCalibrationSection value={value} onChange={onChange} inputRef={() => () => {}} feedback={() => ({ error: false })}
        units="mg/mL" effective={{ [id]: '1.25' }} previewReady={false} explicitPreparedLevel
        template={{ preparationMode: 'DissolvedSolid', columns: [], rows: [{ id, type: 'Standard', sampleId: 'Only Standard',
          groupId: null, description: null, comments: null, concentration: '50', factor: null, values: {},
          dissolvedSolid: { weightMg: '6.25', preparationVolumeMl: '5' } }] }} />
      <output aria-label="Authored level">{value.standardLevel}</output></>;
    }
    render(<ActivatedSingle />);
    const level = screen.getByRole('combobox', { name: /Standard level/ });
    expect(level).toHaveValue('');
    expect(screen.getByRole('status', { name: 'Authored level' })).toBeEmptyDOMElement();
    await user.click(level);
    await user.keyboard('{ArrowDown}');
    await user.click(await screen.findByRole('option', { name: '1.25' }));
    expect(level).toHaveValue('1.25');
    expect(screen.getByRole('status', { name: 'Authored level' })).toHaveTextContent('1.25');
  });
});
