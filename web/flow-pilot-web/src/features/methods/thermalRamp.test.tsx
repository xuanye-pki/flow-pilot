import { useState } from 'react';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { MethodThermalRampSection } from './MethodThermalRampSection';
import {
  appendThermalStage, defaultThermalStage, readThermalDraft, readThermalWavelength,
  supportsOfflineThermal, thermalCurve, thermalDraftFrom, type ThermalDraftRow,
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
    const { stages, issues } = readThermalDraft([appended[0]!, modified, appended[2]!], [first, second]);

    expect(issues).toEqual([]);
    expect(stages[0]).toMatchObject({ id: second.id, waitSeconds: 0.98, holdSeconds: 30.625 });
    expect(stages[1]).toMatchObject({ id: first.id, waitSeconds: 15, holdSeconds: 0.98 });
    expect(stages[2]).toMatchObject({
      id: appended[2]!.id, waitSeconds: Number(appended[2]!.waitSeconds) * 60, holdSeconds: Number(appended[2]!.holdSeconds) * 60,
    });
  });

  it('identifies missing legacy settings without displaying invented values', () => {
    const stored = { id: crypto.randomUUID(), targetTemperatureC: 95, rampRateCPerMin: 1, holdSeconds: 0 };
    const row = thermalDraftFrom(stored);
    render(<MethodThermalRampSection rows={[row]} storedStages={[stored]} onChange={noop}
      fieldErrors={{}} inputRef={() => noop} addRef={noop} />);
    expect(screen.getByText('旧版方法缺少部分阶段参数，请补齐空白项后再保存。')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: '阶段 1 起始 (°C)' })).toHaveValue('');
    expect(readThermalDraft([row], [stored]).issues).not.toHaveLength(0);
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
    expect(['Lambda 365+', 'Lambda 365', 'Lambda 45'].every(supportsOfflineThermal)).toBe(true);
  });

  it('uses the editable ordered table for reverse append, returns live preview, and never erases the last stage', async () => {
    function Harness() {
      const [rows, setRows] = useState<readonly ThermalDraftRow[]>([defaultRow()]);
      return <MethodThermalRampSection rows={rows} onChange={setRows} fieldErrors={{}} inputRef={() => noop} addRef={noop} />;
    }
    const user = userEvent.setup();
    render(<Harness />);
    const table = within(screen.getByRole('table', { name: '温度程序' }));
    expect(table.getByRole('button', { name: '删除阶段 1' })).toBeDisabled();
    expect(screen.getByText(/70\.00 min/)).toBeInTheDocument();
    const rate = table.getByRole('textbox', { name: '阶段 1 速率 (°C/min)' });
    fireEvent.change(rate, { target: { value: '2' } });
    expect(screen.getByText(/35\.00 min/)).toBeInTheDocument();
    const tolerance = table.getByRole('textbox', { name: '阶段 1 容差 (°C)' });
    fireEvent.change(tolerance, { target: { value: '1' } });
    expect(tolerance).toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByRole('img', { name: '计划温度随时间变化曲线' })).not.toBeInTheDocument();
    fireEvent.change(tolerance, { target: { value: '0.2' } });
    await user.click(screen.getByRole('button', { name: '添加阶段' }));
    expect(table.getByRole('textbox', { name: '阶段 2 起始 (°C)' })).toHaveValue('95');
    expect(screen.getByText(/70\.00 min/)).toBeInTheDocument();
    await user.click(table.getByRole('button', { name: '删除阶段 2' }));
    expect(screen.getByText(/35\.00 min/)).toBeInTheDocument();
  });
});
