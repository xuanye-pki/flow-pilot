import { useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { calibrationFields } from './calibrationDraft';
import { CalibrationModel } from './MethodCalibrationSection';

function WorkingCalibration() {
  const [value, onChange] = useState(calibrationFields);
  return <CalibrationModel value={value} onChange={onChange} inputRef={() => () => {}} feedback={() => ({ error: false })} />;
}

const fields = [
  ['强制定期重校准', '重校准周期', '7'],
  ['检查决定系数（R²）', 'R² 阈值', '0.995'],
  ['检查标准容差', '标准容差', '5'],
  ['检查质控容差', '质控容差', '10'],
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
    const toggle = screen.getByRole('checkbox', { name: '检查决定系数（R²）' });
    const input = screen.getByRole('textbox', { name: 'R² 阈值' });
    fireEvent.change(input, { target: { value: '0.' } });
    await user.click(toggle);
    expect(input).toHaveValue('0.');
    expect(input).toBeEnabled();
    expect(input).toHaveAccessibleDescription(/关闭后仍需修正此值/);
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
});
