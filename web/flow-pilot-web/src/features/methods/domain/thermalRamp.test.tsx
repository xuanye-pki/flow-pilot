import { useState } from 'react';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { MethodThermalRampSection } from '../components/MethodThermalRampSection';
import {
  appendThermalStage, consistentThermalProjection, defaultThermalStage, readThermalDraft, readThermalWavelength,
  supportsOfflineThermal, thermalCurve, thermalDraftFrom, type ThermalConfiguration, type ThermalDecimalText, type ThermalDraftRow,
} from './thermalRamp';

const noop = () => undefined;
const defaultRow = () => thermalDraftFrom(defaultThermalStage());

describe('Thermal ramp at the pinned Spectrum UV reference', () => {
  it('matches the reference wait, hold, cooling and repeat time coordinates', () => {
    const row = { ...defaultRow(), waitSeconds: '1', holdSeconds: '2', rampRateCPerMin: '2', cycles: '2' };
    const { stages, issues } = readThermalDraft([row]);
    expect(issues).toEqual([]);
    expect(stages[0]).toMatchObject({ waitSeconds: 60, holdSeconds: 120 });
    expect(thermalCurve(stages)).toEqual([[0, 25], [1, 25], [36, 95], [38, 95], [73, 25], [74, 25], [109, 95], [111, 95]]);
    const appended = appendThermalStage([row]);
    expect(appended[0]).toBe(row);
    expect(appended[1]).toMatchObject({ startTemperatureC: '95', targetTemperatureC: '25', rampRateCPerMin: '2' });
    expect(appended[1]!.id).not.toBe(row.id);
  });

  it('preserves unchanged seconds by stage identity without borrowing durations for modified or appended rows', () => {
    const first = { ...defaultThermalStage(), waitSeconds: 30.625, holdSeconds: 0.98 };
    const second = { ...defaultThermalStage(), waitSeconds: 0.98, holdSeconds: 30.625 };
    const rows = [thermalDraftFrom(second), thermalDraftFrom(first)];
    const appended = appendThermalStage(rows);
    expect(Number(rows[1]!.waitSeconds) * 60).not.toBe(first.waitSeconds);
    expect(Number(rows[1]!.holdSeconds) * 60).not.toBe(first.holdSeconds);
    const modified = { ...appended[1]!, waitSeconds: '0.25' };
    const { stages, issues } = readThermalDraft([appended[0]!, modified, appended[2]!]);

    expect(issues).toEqual([]);
    expect(stages[0]).toMatchObject({ id: second.id, waitSeconds: 0.98, holdSeconds: 30.625 });
    expect(stages[1]).toMatchObject({ id: first.id, waitSeconds: 15, holdSeconds: 0.98 });
    expect(stages[2]).toMatchObject({
      id: appended[2]!.id,
    });
    // New rows use the displayed minute input, not another row's hidden seconds.
    expect(appended[2]!.savedSeconds).toBeUndefined();
    expect(stages[2].waitSeconds).toBeCloseTo(first.waitSeconds, 12);
    expect(stages[2].holdSeconds).toBeCloseTo(first.holdSeconds!, 12);
  });

  it('checks stable exact projection identities, preserves tiny stored seconds, and scales explicit minutes exactly', () => {
    const a = { ...defaultThermalStage(), waitSeconds: 1e-28, holdSeconds: 30.625 };
    const b = { ...a, id: crypto.randomUUID() };
    const config: ThermalConfiguration = { methodType: 'ThermalDenaturation', schemaVersion: 1, instrumentModel: 'Lambda 365+',
      wavelengthNm: 260.125, ramp: [a, b] };
    const exact: ThermalDecimalText = { wavelengthNm: '260.125000000000000000000001', ramp: [a, b].map((stage, i) => ({
      id: stage.id, startTemperatureC: `25.000000000000000000000000${i + 1}`, targetTemperatureC: '95',
      rampRateCPerMin: '1', intervalTemperatureC: '1', toleranceTemperatureC: '0.2',
      waitSeconds: '0.0000000000000000000000000001', holdSeconds: `30.625000000000000000000000${i + 1}`,
    })) };
    expect(consistentThermalProjection(config, exact)).toBe(true);
    expect(consistentThermalProjection(config, { ...exact, ramp: [...exact.ramp].reverse() })).toBe(true);
    expect(consistentThermalProjection(config, { ...exact, ramp: [exact.ramp[0], exact.ramp[0]] })).toBe(false);
    expect(consistentThermalProjection(config, { ...exact, ramp: [{ ...exact.ramp[0], waitSeconds: null }, exact.ramp[1]] })).toBe(false);
    expect(consistentThermalProjection(config, { ...exact, wavelengthNm: '260.126' })).toBe(false);
    expect(consistentThermalProjection(config, undefined)).toBe(false);
    const aDraft = thermalDraftFrom(a, exact.ramp[0]);
    const bDraft = thermalDraftFrom(b, exact.ramp[1]);
    const reordered = readThermalDraft([bDraft, { ...aDraft, waitSeconds: '0.0123456789012345678901234567' }]);
    expect(reordered.issues).toEqual([]);
    expect(reordered.decimalText).toEqual([exact.ramp[1], {
      ...exact.ramp[0], waitSeconds: '0.740740734074074073407407402',
    }]);
  });

  it('rejects decimal values that alias the inclusive limits, and keeps the existing Server span boundary', () => {
    const seed = defaultRow();
    expect(readThermalWavelength('1100.000000000000000000000001').issues).toHaveLength(1);
    const bound = { ...seed, startTemperatureC: '1e-28', targetTemperatureC: '100', intervalTemperatureC: '100' };
    expect(readThermalDraft([bound]).issues).toEqual([]);
    for (const [field, value] of [
      ['rampRateCPerMin', '100.000000000000000000000001'],
      ['waitSeconds', '60.0000000000000000000000001'],
      ['holdSeconds', '1e-31'],
    ]) {
      expect(readThermalDraft([{ ...seed, [field]: value }]).issues).toEqual(
        [expect.objectContaining({ field: `configuration.ramp[0].${field}` })]);
    }
    expect(readThermalDraft([{ ...seed, intervalTemperatureC: '1.0000000000000000000000001', toleranceTemperatureC: '1' }]).issues)
      .toEqual([]);
  });

  it('identifies missing legacy settings without displaying invented values', () => {
    const stored = { id: crypto.randomUUID(), targetTemperatureC: 95, rampRateCPerMin: 1, holdSeconds: 0 };
    const row = thermalDraftFrom(stored);
    render(<MethodThermalRampSection rows={[row]} storedStages={[stored]} onChange={noop}
      fieldErrors={{}} inputRef={() => noop} addRef={noop} />);
    expect(screen.getByText('This legacy method is missing some stage parameters. Fill in blank fields before saving.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Stage 1 Start (°C)' })).toHaveValue('');
    expect(readThermalDraft([row]).issues).not.toHaveLength(0);
  });

  it('accepts documented extreme values and refuses non-finite, empty or dependent limits', () => {
    const boundary = { ...defaultRow(), startTemperatureC: '-5', targetTemperatureC: '100', rampRateCPerMin: '100',
      intervalTemperatureC: '105', toleranceTemperatureC: '0.1', waitSeconds: '60', holdSeconds: '0', cycles: '100' };
    expect(readThermalDraft([boundary]).issues).toEqual([]);
    for (const [field, value] of [
      ['startTemperatureC', '-5.001'], ['targetTemperatureC', '100.1'], ['rampRateCPerMin', '0'],
      ['intervalTemperatureC', '105.01'], ['toleranceTemperatureC', '1'], ['waitSeconds', '-1'],
      ['holdSeconds', '60.01'], ['cycles', '1.5'], ['startTemperatureC', '-'],
    ]) {
      const row = { ...defaultRow(), [field!]: value };
      expect(readThermalDraft([row]).issues.map(issue => issue.field)).toContain(`configuration.ramp[0].${field}`);
    }
    expect(readThermalDraft([]).stages).toEqual([]);
    expect(readThermalWavelength('190').value).toBe(190);
    expect(readThermalWavelength('1100').value).toBe(1100);
    expect(readThermalWavelength('1100.01').value).toBeNull();
    expect(supportsOfflineThermal('Lambda 35 Peak')).toBe(false);
    expect(supportsOfflineThermal('Lambda 45')).toBe(false);
    expect(['Lambda 365+', 'Lambda 365'].every(supportsOfflineThermal)).toBe(true);
  });

  it('uses the editable ordered table for reverse append, returns live preview, and never erases the last stage', async () => {
    function Harness() {
      const [rows, setRows] = useState<readonly ThermalDraftRow[]>([defaultRow()]);
      return <MethodThermalRampSection rows={rows} onChange={setRows} fieldErrors={{}} inputRef={() => noop} addRef={noop} />;
    }
    const user = userEvent.setup();
    render(<Harness />);
    const table = within(screen.getByRole('table', { name: 'Temperature program' }));
    expect(table.getByRole('button', { name: 'Delete ramp 1' })).toBeDisabled();
    expect(screen.getByText(/70\.00 min/)).toBeInTheDocument();
    const rate = table.getByRole('textbox', { name: 'Stage 1 Rate (°C/min)' });
    fireEvent.change(rate, { target: { value: '2' } });
    expect(screen.getByText(/35\.00 min/)).toBeInTheDocument();
    const tolerance = table.getByRole('textbox', { name: 'Stage 1 Tolerance (°C)' });
    fireEvent.change(tolerance, { target: { value: '1' } });
    expect(tolerance).toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByRole('img', { name: 'Planned temperature vs. time curve' })).not.toBeInTheDocument();
    fireEvent.change(tolerance, { target: { value: '0.2' } });
    await user.click(screen.getByRole('button', { name: /Add Ramp|Add stage/ }));
    expect(table.getByRole('textbox', { name: 'Stage 2 Start (°C)' })).toHaveValue('95');
    expect(screen.getByText(/70\.00 min/)).toBeInTheDocument();
    await user.click(table.getByRole('button', { name: 'Delete ramp 2' }));
    expect(screen.getByText(/35\.00 min/)).toBeInTheDocument();
  });

  it('supports duplicating stages', async () => {
    function Harness() {
      const [rows, setRows] = useState<readonly ThermalDraftRow[]>([
        defaultRow(),
        { ...defaultRow(), id: 'stage-2', startTemperatureC: '95', targetTemperatureC: '25', rampRateCPerMin: '2' },
      ]);
      return <MethodThermalRampSection rows={rows} onChange={setRows} fieldErrors={{}} inputRef={() => noop} addRef={noop} />;
    }
    const user = userEvent.setup();
    render(<Harness />);
    const table = within(screen.getByRole('table', { name: 'Temperature program' }));
    await user.click(table.getByRole('button', { name: 'Duplicate ramp 1' }));
    expect(table.getAllByRole('row')).toHaveLength(4);
    expect(table.getByRole('textbox', { name: 'Stage 1 Start (°C)' })).toHaveValue('25');
    expect(table.getByRole('textbox', { name: 'Stage 2 Start (°C)' })).toHaveValue('25');
    expect(table.getByRole('textbox', { name: 'Stage 3 Start (°C)' })).toHaveValue('95');
  });
});
