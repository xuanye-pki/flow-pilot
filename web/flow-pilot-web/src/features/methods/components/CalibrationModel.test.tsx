import { useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { calibrationFields } from '../domain/calibrationDraft';
import { CalibrationModel, MethodCalibrationSection } from './MethodCalibrationSection';

function WorkingCalibration() {
  const [value, onChange] = useState(calibrationFields);
  return <CalibrationModel value={value} onChange={onChange} inputRef={() => () => {}} feedback={() => ({ error: false })} />;
}

const fields = [
  ['Force Recalibration', 'Recalibration interval', '7'],
  ['Determination Coefficient (R²)', 'R² limit', '0.995'],
  ['Standard Tolerance', 'Standard tolerance', '5'],
  ['Control Sample Tolerance', 'Control tolerance', '10'],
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
    const toggle = screen.getByRole('checkbox', { name: 'Determination Coefficient (R²)' });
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
    const level = screen.getByRole('combobox', { name: /Standard Level/i });
    expect(level.textContent?.replace(/\u200b/g, '').trim()).toBe('');
    expect(screen.getByRole('status', { name: 'Authored level' })).toBeEmptyDOMElement();
    await user.click(level);
    await user.click(await screen.findByRole('option', { name: '1.25' }));
    expect(level).toHaveTextContent('1.25');
    expect(screen.getByRole('status', { name: 'Authored level' })).toHaveTextContent('1.25');
  });

  it('pastes multi-line responses across sequential rows and advances focus on Enter', async () => {
    const user = userEvent.setup();
    const row1 = '11111111-1111-4111-8111-111111111111';
    const row2 = '22222222-2222-4222-8222-222222222222';
    const row3 = '33333333-3333-4333-8333-333333333333';
    function ResponseTable() {
      const [value, onChange] = useState(calibrationFields);
      return (
        <MethodCalibrationSection
          value={value}
          onChange={onChange}
          inputRef={() => () => {}}
          feedback={() => ({ error: false })}
          units="mg/mL"
          previewReady={false}
          template={{
            preparationMode: 'None',
            columns: [],
            rows: [
              { id: row1, type: 'Standard', sampleId: 'S1', groupId: null, description: null, comments: null, concentration: '10', factor: null, values: {} },
              { id: row2, type: 'Standard', sampleId: 'S2', groupId: null, description: null, comments: null, concentration: '20', factor: null, values: {} },
              { id: row3, type: 'Standard', sampleId: 'S3', groupId: null, description: null, comments: null, concentration: '30', factor: null, values: {} },
            ],
          }}
        />
      );
    }
    render(<ResponseTable />);
    const s1 = screen.getByRole('textbox', { name: /S1/ });
    const s2 = screen.getByRole('textbox', { name: /S2/ });
    const s3 = screen.getByRole('textbox', { name: /S3/ });
    await user.click(s1);
    await user.paste('0.12\n0.24\n0.36');
    expect(s1).toHaveValue('0.12');
    expect(s2).toHaveValue('0.24');
    expect(s3).toHaveValue('0.36');

    await user.click(s1);
    await user.keyboard('{Enter}');
    expect(s2).toHaveFocus();
  });
});
