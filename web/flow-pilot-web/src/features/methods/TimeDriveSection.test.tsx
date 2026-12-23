import { useState } from 'react';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { TimeDriveSchedulePreview, TimeDriveSection } from './TimeDriveSection';
import { defaultTimeDrive, timeDriveFieldsFromConfiguration, timePath } from './timeDriveDraft';

const method = { ...defaultTimeDrive('Lambda 365+'), durationSeconds: 33 };

describe('Time Drive plan and Rate ranges', () => {
  it('shows saved Rate windows without offering edit controls in a read-only preview', () => {
    const preview = (rate: Parameters<typeof timeDriveFieldsFromConfiguration>[0]['rate']) =>
      <TimeDriveSchedulePreview native={false} fields={timeDriveFieldsFromConfiguration({
        ...method, durationDisplayUnit: 'min', rate,
      })} />;
    const { rerender } = render(preview({
      mode: 'Slope', startSeconds: 0.001, endSeconds: 33,
      useBaseline: true, baselineStartSeconds: 0, baselineEndSeconds: 3,
    }));
    expect(screen.getByText('Slope window')).toBeVisible();
    expect(screen.getByText('Baseline window')).toBeVisible();
    expect(screen.getByText('Configured range 0.001 s – 33 s')).toBeVisible();
    expect(screen.getByText('Configured range 0 s – 3 s')).toBeVisible();
    expect(screen.getByText('3 scheduled points')).toBeVisible();
    expect(screen.getByText('1 scheduled points')).toBeVisible();
    expect(screen.queryByRole('slider')).not.toBeInTheDocument();

    rerender(preview({ mode: 'Slope', startSeconds: 0.001, endSeconds: 19.9 }));
    expect(screen.getByText('Only 1 scheduled points; at least 2 required')).toBeVisible();
    expect(screen.queryByRole('slider')).not.toBeInTheDocument();

    rerender(<TimeDriveSchedulePreview native={false} fields={timeDriveFieldsFromConfiguration({
      ...method, rate: { mode: 'Endpoint', endpointMode: 'Manual', endpointSeconds: 33 },
    })} />);
    expect(screen.getByText('33 s · Not on a scheduled point')).toBeVisible();
    expect(screen.queryByRole('slider')).not.toBeInTheDocument();

    rerender(preview({ mode: 'None' }));
    expect(screen.queryByText('Manual endpoint')).not.toBeInTheDocument();
    expect(screen.queryByText('Slope window')).not.toBeInTheDocument();
    expect(screen.queryByText('Baseline window')).not.toBeInTheDocument();
  });

  it('shows active planned counts and keeps the focused slider within a valid slope span', () => {
    function Harness() {
      const [fields, setFields] = useState(() => timeDriveFieldsFromConfiguration({
        ...method, rate: { mode: 'Slope', startSeconds: 0.001, endSeconds: 33,
          useBaseline: true, baselineStartSeconds: 0, baselineEndSeconds: 3 },
      }));
      return <TimeDriveSchedulePreview native={false} fields={fields} onChange={setFields} />;
    }
    render(<Harness />);
    expect(screen.getByText('4 scheduled points')).toBeVisible();
    expect(screen.getByText('3 scheduled points')).toBeVisible();
    expect(screen.getByText('10 s – 30 s')).toBeVisible();
    expect(screen.getByText('1 scheduled points')).toBeVisible();
    expect(screen.getByText('Interval 10 s · Last point 30 s')).toBeVisible();
    const start = screen.getByRole('slider', { name: 'Slope axis start' });
    start.focus();
    fireEvent.change(start, { target: { value: '2' } });
    expect(screen.getByText('2 scheduled points')).toBeVisible();
    expect(screen.getByText('20 s – 30 s')).toBeVisible();
    fireEvent.change(start, { target: { value: '3' } });
    expect(screen.getByRole('status')).toHaveTextContent('previous boundary was kept');
    expect(screen.getByText('2 scheduled points')).toBeVisible();
    expect(start).toHaveFocus();
    expect(start).toHaveAttribute('aria-valuetext', '20 s');
  });

  it('projects distinct included ticks while preserving one-point baseline repair handles and exact raw fields', () => {
    const slopeStart = '0.0010000000000000000000007';
    const slopeEnd = '29.9990000000000000000000007';
    const baselineStart = '0.0020000000000000000000007';
    const baselineEnd = '19.9000000000000000000000007';
    const raw = timeDriveFieldsFromConfiguration({
      ...method, rate: { mode: 'Slope', startSeconds: Number(slopeStart), endSeconds: Number(slopeEnd),
        useBaseline: true, baselineStartSeconds: Number(baselineStart), baselineEndSeconds: Number(baselineEnd) },
    }, [
      { field: 'rate.startSeconds', text: slopeStart }, { field: 'rate.endSeconds', text: slopeEnd },
      { field: 'rate.baselineStartSeconds', text: baselineStart }, { field: 'rate.baselineEndSeconds', text: baselineEnd },
    ]);
    const change = vi.fn();
    const { rerender } = render(<TimeDriveSchedulePreview native={false} fields={raw} onChange={change} />);
    const slopeFirst = screen.getByRole('slider', { name: 'Slope axis start' });
    const slopeLast = screen.getByRole('slider', { name: 'Slope axis end' });
    const baselineFirst = screen.getByRole('slider', { name: 'Baseline axis start' });
    const baselineLast = screen.getByRole('slider', { name: 'Baseline axis end' });
    expect(screen.getByText('10 s – 20 s')).toBeVisible();
    expect(screen.getByText('1 scheduled points')).toBeVisible();
    expect(slopeFirst).toHaveAttribute('aria-valuenow', '1');
    expect(slopeFirst).toHaveAttribute('aria-valuetext', '10 s');
    expect(slopeLast).toHaveAttribute('aria-valuenow', '2');
    expect(slopeLast).toHaveAttribute('aria-valuetext', '20 s');
    expect(baselineFirst).toHaveAttribute('aria-valuetext', '0 s');
    expect(baselineLast).toHaveAttribute('aria-valuetext', '20 s');
    expect(change).not.toHaveBeenCalled();

    baselineLast.focus();
    fireEvent.change(baselineLast, { target: { value: '3' } });
    expect(change).toHaveBeenCalledExactlyOnceWith({ ...raw, values: { ...raw.values, 'rate.baselineEndSeconds': '30' } });
    expect(baselineLast).toHaveFocus();
    rerender(<TimeDriveSchedulePreview native={false} fields={change.mock.calls[0][0]} onChange={change} />);
    expect(baselineFirst).toHaveAttribute('aria-valuetext', '10 s');
    expect(baselineLast).toHaveAttribute('aria-valuetext', '30 s');
    rerender(<TimeDriveSchedulePreview native={false} fields={raw} onChange={change} />);
    expect(baselineFirst).toHaveAttribute('aria-valuetext', '0 s');
    expect(baselineLast).toHaveAttribute('aria-valuetext', '20 s');
    expect(change).toHaveBeenCalledTimes(1);
  });

  it('keeps nearest-thumb repair for a slope with too few scheduled points', () => {
    const fields = timeDriveFieldsFromConfiguration({ ...method, rate: { mode: 'Slope', startSeconds: 0.001, endSeconds: 19.9 } });
    const change = vi.fn();
    render(<TimeDriveSchedulePreview native={false} fields={fields} onChange={change} />);
    expect(screen.getByText('Only 1 scheduled points; at least 2 required')).toBeVisible();
    expect(screen.getByRole('slider', { name: 'Slope axis start' })).toHaveAttribute('aria-valuetext', '0 s');
    expect(screen.getByRole('slider', { name: 'Slope axis end' })).toHaveAttribute('aria-valuetext', '20 s');
    expect(change).not.toHaveBeenCalled();
  });

  it('does not draw a reversed span or turn an entered off-grid endpoint into a planned sample', () => {
    const change = vi.fn();
    const fields = timeDriveFieldsFromConfiguration({ ...method, rate: { mode: 'Slope', startSeconds: 25, endSeconds: 20 } });
    const { rerender } = render(<TimeDriveSchedulePreview native={false} fields={fields} onChange={change} />);
    expect(screen.getByText('Invalid window')).toBeVisible();
    expect(screen.queryByRole('slider')).not.toBeInTheDocument();
    expect(change).not.toHaveBeenCalled();

    const manual = timeDriveFieldsFromConfiguration({ ...method, rate: { mode: 'Endpoint', endpointMode: 'Manual', endpointSeconds: 33 } });
    rerender(<TimeDriveSchedulePreview native={false} fields={manual} onChange={change} />);
    expect(screen.getByText('33 s · Not on a scheduled point')).toBeVisible();
    expect(screen.getByRole('slider', { name: 'Endpoint axis' })).toHaveAttribute('aria-valuetext', '30 s');
    expect(screen.getByText('Interval 10 s · Last point 30 s')).toBeVisible();
    expect(screen.getByText('Shows schedule only; no data acquired and no analysis computed.')).toBeVisible();
    expect(change).not.toHaveBeenCalled();
  });
});

describe('Rate form groups', () => {
  it.each(['Legacy rate', ''])('keeps invalid mode %j visible and focuses a keyboard-repairable segment', async (raw) => {
    const user = userEvent.setup();
    const path = timePath('rate.mode');
    const fields = timeDriveFieldsFromConfiguration(method);
    const onChange = vi.fn();
    let bound: HTMLElement | null = null;
    function Harness() {
      const [draft, update] = useState<typeof fields>({ ...fields, rateMode: raw });
      return <TimeDriveSection group="rate" native={false} fields={draft}
        errors={draft.rateMode === raw ? { [path]: 'Invalid analysis mode' } : {}}
        setFieldRef={key => node => { if (key === path) bound = node; }}
        onChange={next => { onChange(next); update(next); }} />;
    }
    render(<Harness />);
    const segments = within(screen.getByRole('group', { name: 'Analysis mode' }));
    const none = segments.getByRole('button', { name: 'None' });
    const slope = segments.getByRole('button', { name: 'Slope' });
    expect(none).toHaveAttribute('aria-invalid', 'true');
    expect(none).toHaveAccessibleDescription(`Invalid analysis mode Current value: ${JSON.stringify(raw)}`);
    segments.getAllByRole('button').forEach(button => expect(button).toHaveAttribute('aria-pressed', 'false'));
    expect(bound).toBe(none);
    expect(onChange).not.toHaveBeenCalled();
    none.focus();
    await user.keyboard('{ArrowRight}');
    expect(slope).toHaveFocus();
    await user.keyboard(' ');
    expect(slope).toHaveAttribute('aria-pressed', 'true');
    expect(slope).not.toHaveAttribute('aria-invalid');
    expect(slope).toHaveFocus();
    expect(onChange).toHaveBeenCalledExactlyOnceWith({ ...fields, rateMode: 'Slope' });
    await user.keyboard('{Enter}');
    expect(slope).toHaveAttribute('aria-pressed', 'true');
    expect(onChange).toHaveBeenCalledTimes(1);
  });

  it('separates analysis and calculations for Slope and Endpoint', () => {
    const onChange = vi.fn();
    const props = { group: 'rate' as const, native: false, errors: {}, setFieldRef: () => () => {}, onChange };
    const slope = timeDriveFieldsFromConfiguration({ ...method, rate: { mode: 'Slope', useBaseline: true, calculateEnzyme: true } });
    const { rerender } = render(<TimeDriveSection {...props} fields={slope} />);
    const analysis = () => within(screen.getByRole('region', { name: /^Analysis$/ }));
    const calculations = () => within(screen.getByRole('region', { name: /^Calculation$/ }));
    expect(analysis().getByLabelText('Slope start (s)', { exact: false })).toBeVisible();
    expect(analysis().getByLabelText('Baseline start (s)', { exact: false })).toBeVisible();
    expect(calculations().getByRole('checkbox', { name: 'Configure enzyme activity' })).toBeChecked();
    const endpoint = timeDriveFieldsFromConfiguration({ ...method, rate: { mode: 'Endpoint', endpointMode: 'BaselineCorrected', calculateSubstrate: true } });
    rerender(<TimeDriveSection {...props} fields={endpoint} />);
    expect(analysis().getByRole('combobox', { name: 'Endpoint mode' })).toBeVisible();
    expect(analysis().getByLabelText('Baseline start (s)', { exact: false })).toBeVisible();
    expect(calculations().getByRole('checkbox', { name: 'Configure substrate concentration' })).toBeChecked();
    expect(calculations().queryByRole('checkbox', { name: 'Configure enzyme activity' })).not.toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();
  });

  it('keeps invalid dormant calculation text in a focusable recovery section', () => {
    const onChange = vi.fn();
    const invalid = 'a'.repeat(256);
    const fields = timeDriveFieldsFromConfiguration({ ...method, rate: { mode: 'None', enzymeName: invalid } });
    const target = timePath('rate.enzymeName');
    let input: HTMLElement | null = null;
    const props = { group: 'rate' as const, native: false, errors: {}, onChange,
      setFieldRef: (key: string) => (node: HTMLElement | null) => { if (key === target) input = node; } };
    const { rerender } = render(<TimeDriveSection {...props} fields={fields} />);
    const repair = within(screen.getByRole('region', { name: /^Calculation$/ })).getByRole('textbox', { name: 'Enzyme activity name' });
    expect(repair).toHaveValue(invalid);
    expect(repair).toHaveAttribute('aria-invalid', 'true');
    expect(input).toBe(repair);
    repair.focus();
    expect(repair).toHaveFocus();
    rerender(<TimeDriveSection {...props} fields={{ ...fields, enzymeName: '' }} />);
    expect(screen.queryByRole('region', { name: /^Calculation$/ })).not.toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();
  });
});
