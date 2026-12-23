import { describe, expect, it } from 'vitest';
import { changeTimeUnit, consistentTimeDriveProjection, defaultTimeDrive, editDuration, readRateWindow, readTimeDriveDraft,
  readTimeSchedule, scheduledBoundary, scheduledTime, timeDriveFieldsFromConfiguration, type TimeDriveFields } from './timeDriveDraft';

const timeDrive = defaultTimeDrive('Lambda 365+');
const raw = (fields: TimeDriveFields, values: Partial<TimeDriveFields['values']>) => ({ ...fields, values: { ...fields.values, ...values } });
const fields = () => timeDriveFieldsFromConfiguration(timeDrive);
const issues = (value: TimeDriveFields) => readTimeDriveDraft(value, timeDrive).issues.map(issue => issue.field);

describe('reconstructed TimeDrive validation', () => {
  it.each([
    [true, '60', '0.05', 1201], [true, '2999.49', '0.05', 59990], [true, '2999.5', '0.05', undefined],
    [false, '363', '10', 37], [false, '120', '10', 13], [false, '19.99999999999999999999999999', '10', undefined],
    [true, '118.24691357802469135780246912', '59.123456789012345678901234561', undefined],
    [true, '119979.99999999999999999999999', '1.9999999999999999999999999999', 59990],
  ])('computes the exact schedule for %s %s %s', (native, durationSeconds, intervalSeconds, count) => {
    expect(readTimeSchedule(raw(fields(), { durationSeconds, intervalSeconds }), native)?.count).toBe(count);
  });

  it('switches display units without changing the canonical seconds', () => {
    const original = raw(fields(), { durationSeconds: '600.1234567890123456789' });
    const hours = changeTimeUnit(original, 'h');
    expect(hours.values.durationSeconds).toBe(original.values.durationSeconds);
    expect(changeTimeUnit(hours, 's').durationInput).toBe(original.values.durationSeconds);
    const minutes = changeTimeUnit(hours, 'min');
    expect(editDuration(minutes, '2.05').values.durationSeconds).toBe('123');
    const invalid = editDuration(minutes, '2.');
    expect(changeTimeUnit(invalid, 'h')).toBe(invalid);
  });

  it('keeps exact stored values and omitted legacy options', () => {
    const legacy = { ...timeDrive, durationDisplayUnit: undefined, durationSeconds: 600.1234567890124, rate: undefined };
    const projection = [
      { field: 'wavelengthNm', text: '340' }, { field: 'durationSeconds', text: '600.1234567890123456789' },
      { field: 'intervalSeconds', text: '10' }, { field: 'responseSeconds', text: '0.5' },
    ];
    expect(consistentTimeDriveProjection(legacy, projection)).toBe(true);
    expect(consistentTimeDriveProjection(legacy, projection.slice(1))).toBe(false);
    const draft = readTimeDriveDraft(timeDriveFieldsFromConfiguration(legacy, projection), legacy);
    expect(draft.issues).toEqual([]);
    expect(draft.configuration.durationDisplayUnit).toBeUndefined();
    expect(draft.configuration.rate).toBeUndefined();
    expect(draft.decimalText).toEqual(projection);
  });

  it('uses the exact membership of active Rate windows and accepts an inclusive terminal bound', () => {
    const slope = raw(editDuration(changeTimeUnit(fields(), 'min'), '2.05'),
      { 'rate.startSeconds': '0.001', 'rate.endSeconds': '10' });
    expect(issues(slope)).toEqual(['configuration.rate.endSeconds']);
    const manual = { ...slope, rateMode: 'Endpoint', endpointMode: 'Manual' };
    expect(issues(raw(manual, { 'rate.endpointSeconds': '123' }))).toEqual([]);
    expect(issues(raw(manual, { 'rate.endpointSeconds': '123.000000000000000000000001' }))).toEqual(['configuration.rate.endpointSeconds']);
  });

  const rateWindows = [
    { model: 'Lambda 35 Peak', mode: 'Slope', endpoint: undefined, start: 'rate.startSeconds', end: 'rate.endSeconds' },
    { model: 'Lambda 365+', mode: 'Endpoint', endpoint: 'BaselineCorrected', start: 'rate.baselineStartSeconds', end: 'rate.baselineEndSeconds' },
  ] as const;
  function draftWindow(window: typeof rateWindows[number], start: string, end: string, duration = '120') {
    const base = defaultTimeDrive(window.model);
    const working = { ...timeDriveFieldsFromConfiguration(base), rateMode: window.mode, endpointMode: window.endpoint };
    return readTimeDriveDraft(raw(working, {
      durationSeconds: duration, intervalSeconds: '10', [window.start]: start, [window.end]: end,
    }), base);
  }

  it.each(rateWindows.flatMap(window => [
    { window, start: '40.00000000000000000001', end: '20' },
    { window, start: '40.01230000000000000001', end: '40.01230000000000000001' },
    { window, start: '120', end: '0' },
  ]))('locates the $window.mode reversal $start → $end at Start without changing raw values', ({ window, start, end }) => {
    const draft = draftWindow(window, start, end);
    expect(draft.issues).toEqual([{ field: 'configuration.' + window.start, code: 'InvalidTimeDriveSetting',
      severity: 'error', message: 'Start must be earlier than end.' }]);
    expect(draft.decimalText).toEqual(expect.arrayContaining([{ field: window.start, text: start }, { field: window.end, text: end }]));
    expect(draft.configuration.rate).toMatchObject({ [window.start.slice(5)]: Number(start), [window.end.slice(5)]: Number(end) });
  });

  it.each(rateWindows)('keeps end, outside-start, missing-duration and valid $mode diagnostics unchanged', window => {
    for (const [start, end, duration, field] of [
      ['40', '', '120', window.end],
      ['40', '-1', '120', window.end],
      ['40', '120.00000000000000000001', '120', window.end],
      ['20.001', '29', '120', window.end],
      ['120.00000000000000000001', '40', '120', window.start],
      ['40', '20', '', window.end],
      ['0', '60', '120', undefined],
    ] as const) {
      const result = draftWindow(window, start, end, duration);
      expect([...new Set(result.issues.filter(issue => issue.field.startsWith('configuration.rate.')).map(issue => issue.field))])
        .toEqual(field === undefined ? [] : ['configuration.' + field]);
    }
  });

  it.each(['0', '100'])('checks exact Rate bounds even when interval %s has no usable schedule', intervalSeconds => {
    const outside = '120.00000000000000000001';
    const input = raw(fields(), { durationSeconds: '120', intervalSeconds });
    const rateIssues = (value: TimeDriveFields) => issues(value).filter(issue => issue.startsWith('configuration.rate.'));
    expect(rateIssues(raw(input, { 'rate.startSeconds': outside, 'rate.endSeconds': '126' })))
      .toEqual(['configuration.rate.startSeconds']);
    expect(rateIssues(raw(input, { 'rate.startSeconds': '40', 'rate.endSeconds': outside })))
      .toEqual(['configuration.rate.endSeconds']);
    expect(rateIssues(raw(input, { 'rate.startSeconds': '40', 'rate.endSeconds': '120' }))).toEqual([]);
    const baseline = { ...input, rateMode: 'Endpoint', endpointMode: 'BaselineCorrected' };
    expect(rateIssues(raw(baseline, { 'rate.baselineEndSeconds': outside })))
      .toEqual(['configuration.rate.baselineEndSeconds']);
    const manual = { ...input, rateMode: 'Endpoint', endpointMode: 'Manual' };
    const invalid = raw(manual, { 'rate.endpointSeconds': outside });
    expect(rateIssues(invalid)).toEqual(['configuration.rate.endpointSeconds']);
    expect(readTimeDriveDraft(invalid, timeDrive).decimalText)
      .toContainEqual({ field: 'rate.endpointSeconds', text: outside });
    expect(rateIssues(raw(manual, { 'rate.endpointSeconds': '120' }))).toEqual([]);
    expect(rateIssues(raw(manual, { durationSeconds: '0', 'rate.endpointSeconds': outside }))).toEqual([]);
  });

  it('distinguishes the requested span from the actual planned sample times', () => {
    const schedule = readTimeSchedule(raw(fields(), { durationSeconds: '33', intervalSeconds: '10' }), false);
    expect(readRateWindow('0.001', '33', schedule, 2)).toMatchObject({ status: 'valid', first: 1, last: 3, count: 3 });
    expect(readRateWindow('30', '33', schedule, 1)).toMatchObject({ status: 'valid', first: 3, last: 3, count: 1 });
    expect(readRateWindow('30', '33', schedule, 2)).toMatchObject({ status: 'too-few', count: 1 });
    expect(readRateWindow('30.000000000000000000000001', '33', schedule, 1)).toMatchObject({ status: 'too-few', count: 0 });
    expect(readRateWindow('10', '33.000000000000000000000001', schedule, 2)).toEqual({ status: 'invalid-end' });
    expect(readRateWindow('33.000000000000000000000001', '34', schedule, 2)).toEqual({ status: 'start-outside' });
    expect(readRateWindow('25', '20', schedule, 2)).toEqual({ status: 'invalid-end' });
    expect(readRateWindow('2.', '20', schedule, 2)).toEqual({ status: 'invalid-input' });
  });

  it('retains unknown dormant options and unsafe text instead of silently normalizing', () => {
    const draft = timeDriveFieldsFromConfiguration({ ...timeDrive, rate: { mode: 'None', endpointMode: 'Unknown',
      enzymeName: 'bad\0value', substrateUnit: 's'.repeat(41), baselineStartSeconds: -10 } });
    expect(draft.endpointMode).toBe('Unknown');
    expect(issues(draft)).toEqual(['configuration.rate.endpointMode', 'configuration.rate.enzymeName', 'configuration.rate.substrateUnit']);
    expect(issues({ ...draft, endpointMode: 'Manual', enzymeName: 'Repaired', substrateUnit: 's'.repeat(40) })).toEqual([]);
  });

  it('keeps the chosen high-precision sample included without writing an unrepresentable boundary', () => {
    const draft = raw(fields(), { durationSeconds: '600', intervalSeconds: '10.123456789012345678901234567' });
    const schedule = readTimeSchedule(draft, false)!;
    expect(schedule.count).toBe(60);
    expect(scheduledTime(schedule.step, 25)).toBe('253.086419725308641972530864175');
    const start = scheduledBoundary(schedule.step, 25, 'floor')!;
    const end = scheduledBoundary(schedule.step, 25, 'ceil')!;
    expect(start).toBe('253.08641972530864197253086417');
    expect(end).toBe('253.08641972530864197253086418');
    expect(scheduledBoundary(schedule.step, 25, 'exact')).toBeNull();
    expect(issues(raw(draft, { 'rate.startSeconds': start, 'rate.endSeconds': '270' }))).toEqual([]);
    expect(issues(raw(draft, { 'rate.startSeconds': '242', 'rate.endSeconds': end }))).toEqual([]);
  });

  it('reports non-positive duration separately from out-of-range point counts', () => {
    const durationMessages = (durationSeconds: string, intervalSeconds = '10') =>
      readTimeDriveDraft(raw(fields(), { durationSeconds, intervalSeconds }), timeDrive)
        .issues
        .filter(issue => issue.field === 'configuration.durationSeconds')
        .map(issue => issue.message);

    expect(durationMessages('0')).toEqual(['Duration must be greater than 0 s.']);
    expect(durationMessages('-5', '0')).toEqual(['Duration must be greater than 0 s.']);
    expect(durationMessages('10', '10')).toEqual(['Time series must contain 3–59,990 sample points (including 0 s).']);
    expect(durationMessages('599900', '10')).toEqual(['Time series must contain 3–59,990 sample points (including 0 s).']);
  });
});
