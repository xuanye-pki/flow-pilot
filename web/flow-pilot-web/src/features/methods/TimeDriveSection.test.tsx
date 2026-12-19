import { useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { TimeDriveSchedulePreview } from './TimeDriveSection';
import { defaultTimeDrive, timeDriveFieldsFromConfiguration } from './timeDriveDraft';

const method = { ...defaultTimeDrive('Lambda 365+'), durationSeconds: 33 };

describe('Time Drive plan and Rate ranges', () => {
  it('shows active planned counts and keeps the focused slider within a valid slope span', () => {
    function Harness() {
      const [fields, setFields] = useState(() => timeDriveFieldsFromConfiguration({
        ...method, rate: { mode: 'Slope', startSeconds: 0.001, endSeconds: 33,
          useBaseline: true, baselineStartSeconds: 0, baselineEndSeconds: 3 },
      }));
      return <TimeDriveSchedulePreview native={false} fields={fields} onChange={setFields} />;
    }
    render(<Harness />);
    expect(screen.getByText('4 个计划采样点')).toBeVisible();
    expect(screen.getByText('3 个计划点')).toBeVisible();
    expect(screen.getByText('10 s – 30 s')).toBeVisible();
    expect(screen.getByText('1 个计划点')).toBeVisible();
    expect(screen.getByText('采样间隔 10 s · 末点 30 s')).toBeVisible();
    const start = screen.getByRole('slider', { name: '斜率轴起点' });
    start.focus();
    fireEvent.change(start, { target: { value: '2' } });
    expect(screen.getByText('2 个计划点')).toBeVisible();
    expect(screen.getByText('20 s – 30 s')).toBeVisible();
    fireEvent.change(start, { target: { value: '3' } });
    expect(screen.getByRole('status')).toHaveTextContent('已保留原边界');
    expect(screen.getByText('2 个计划点')).toBeVisible();
    expect(start).toHaveFocus();
    expect(start).toHaveAttribute('aria-valuetext', '20 s');
  });

  it('does not draw a reversed span or turn an entered off-grid endpoint into a planned sample', () => {
    const change = vi.fn();
    const fields = timeDriveFieldsFromConfiguration({ ...method, rate: { mode: 'Slope', startSeconds: 25, endSeconds: 20 } });
    const { rerender } = render(<TimeDriveSchedulePreview native={false} fields={fields} onChange={change} />);
    expect(screen.getByText('区间无效')).toBeVisible();
    expect(screen.queryByRole('slider')).not.toBeInTheDocument();
    expect(change).not.toHaveBeenCalled();

    const manual = timeDriveFieldsFromConfiguration({ ...method, rate: { mode: 'Endpoint', endpointMode: 'Manual', endpointSeconds: 33 } });
    rerender(<TimeDriveSchedulePreview native={false} fields={manual} onChange={change} />);
    expect(screen.getByText('33 s · 不在计划采样点上')).toBeVisible();
    expect(screen.getByText('采样间隔 10 s · 末点 30 s')).toBeVisible();
    expect(screen.getByText('仅显示时间安排，未采集数据，不计算分析结果。')).toBeVisible();
    expect(change).not.toHaveBeenCalled();
  });
});
