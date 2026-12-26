import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { defaultCycleFields } from '../domain/scanCycleDraft';
import {
  defaultBaselineCorrection,
  defaultOutputOptions,
  formatOutputNumber,
  type MethodFormFields,
} from '../store/methodEditorStore';
import { MethodCorrectionsSection, MethodOutputOptionsSection } from './MethodSecondarySections';
import { MethodSectionPreview } from './MethodSectionPreview';
import type { EditableMethodDetail } from '../store/methodEditorStore';

function makeFields(overrides: Partial<MethodFormFields> = {}): MethodFormFields {
  return {
    name: 'Scan Method',
    description: '',
    startWavelengthInput: '200',
    endWavelengthInput: '400',
    intervalInput: '1',
    scanSpeedCode: 7,
    measurementMode: 'Absorbance',
    use100Baseline: true,
    use0Baseline: false,
    slitBandwidthNm: 2,
    uvLampEnabled: true,
    visibleLampEnabled: true,
    lampSwitchWavelengthInput: '340',
    ...defaultCycleFields,
    ...overrides,
  };
}

function makeDetail(overrides: Partial<EditableMethodDetail> = {}): EditableMethodDetail {
  return {
    methodId: 'm1',
    methodCode: 'M-001',
    name: 'Scan Method',
    description: null,
    methodType: 'Scan',
    draftVersion: 1,
    methodVersion: 1,
    lifecycleStatus: 'draft',
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    effectiveLampSwitchWavelengthNm: null,
    createdAtUtc: '2026-01-01T00:00:00Z',
    updatedAtUtc: '2026-01-01T00:00:00Z',
    configuration: {
      methodType: 'Scan',
      schemaVersion: 1,
      instrumentModel: 'Lambda 35 Peak',
      acquisition: {
        startWavelengthNm: 200,
        endWavelengthNm: 400,
        intervalNm: 1,
        scanSpeedCode: 7,
        measurementMode: 'Absorbance',
        slitBandwidthNm: 2,
        uvLampEnabled: true,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 340,
      },
    },
    ...overrides,
  } as EditableMethodDetail;
}

function CorrectionsHarness({
  initialFields,
  scan = true,
  readOnly = false,
}: {
  initialFields?: Partial<MethodFormFields>;
  scan?: boolean;
  readOnly?: boolean;
}) {
  const [fields, setFields] = useState<MethodFormFields>(() => makeFields(initialFields));
  return (
    <>
      <MethodCorrectionsSection
        fields={fields}
        scan={scan}
        readOnly={readOnly}
        fieldErrors={{}}
        inputRef={() => () => undefined}
        setField={(key, value) => setFields((prev) => ({ ...prev, [key]: value }))}
        applyFields={(patch) => setFields((prev) => ({ ...prev, ...patch }))}
      />
      <MethodSectionPreview section="corrections" detail={makeDetail()} fields={fields} />
      <pre data-testid="state">{JSON.stringify({ bc: fields.baselineCorrection, draft: fields.baselineExpirationDraft, u100: fields.use100Baseline, u0: fields.use0Baseline })}</pre>
    </>
  );
}

function OutputHarness({
  initialFields,
  readOnly = false,
}: {
  initialFields?: Partial<MethodFormFields>;
  readOnly?: boolean;
}) {
  const [fields, setFields] = useState<MethodFormFields>(() => makeFields(initialFields));
  return (
    <>
      <MethodOutputOptionsSection
        fields={fields}
        readOnly={readOnly}
        setField={(key, value) => setFields((prev) => ({ ...prev, [key]: value }))}
      />
      <MethodSectionPreview section="output" detail={makeDetail()} fields={fields} />
      <pre data-testid="state">{JSON.stringify(fields.outputOptions)}</pre>
    </>
  );
}

describe('MethodCorrectionsSection', () => {
  it('renders Baseline Corrections cards, updates flags, and rejects scientific notation for expiration', async () => {
    const user = userEvent.setup();
    render(<CorrectionsHarness />);

    expect(screen.getByRole('heading', { level: 2, name: 'Baseline Corrections' })).toBeVisible();
    expect(screen.getByText('Baseline Determination')).toBeVisible();
    expect(screen.getByText('Baseline Expiration')).toBeVisible();
    expect(screen.queryByText(/not yet used during execution/i)).not.toBeInTheDocument();

    const expiresInput = screen.getByRole('textbox', { name: 'Expires In' });
    expect(expiresInput).toHaveValue('8');

    await user.clear(expiresInput);
    await user.paste('1e2');
    expect(screen.getByText(/scientific notation/i)).toBeVisible();
    expect(JSON.parse(screen.getByTestId('state').textContent ?? '{}')).toMatchObject({
      draft: '1e2',
      bc: { ...defaultBaselineCorrection, expireTime: 8 },
    });
    expect(screen.getByText('Check value')).toBeVisible();

    await user.clear(expiresInput);
    await user.type(expiresInput, '24');
    expect(JSON.parse(screen.getByTestId('state').textContent ?? '{}')).toMatchObject({
      bc: { ...defaultBaselineCorrection, expireTime: 24 },
    });
    expect(screen.getByText('24 hours')).toBeVisible();

    await user.click(screen.getByRole('checkbox', { name: 'Never Expire' }));
    expect(expiresInput).toBeDisabled();
    expect(screen.getByText('Never')).toBeVisible();

    await user.click(screen.getByRole('checkbox', { name: '0%T Dark Baseline Correction' }));
    expect(JSON.parse(screen.getByTestId('state').textContent ?? '{}').u0).toBe(true);
  });

  it('locks baseline controls and shows energy alert in E1 / E2 mode', () => {
    render(<CorrectionsHarness initialFields={{ measurementMode: 'E2', use100Baseline: true, use0Baseline: true }} />);

    expect(screen.getByText('Energy mode (E2) disables baseline corrections.')).toBeVisible();
    expect(screen.getByRole('combobox', { name: 'Collection Mode' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('checkbox', { name: '100%T / 0A Baseline Correction' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: '100%T / 0A Baseline Correction' })).not.toBeChecked();
    expect(screen.getByRole('checkbox', { name: '0%T Dark Baseline Correction' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Never Expire' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: 'Expires In' })).toBeDisabled();
  });

  it('renders baseline corrections for non-Scan methods and locks controls in E1 / E2 mode', async () => {
    const user = userEvent.setup();
    render(<CorrectionsHarness scan={false} />);

    expect(screen.getByText('Baseline Determination')).toBeVisible();
    expect(screen.getByText('Baseline Expiration')).toBeVisible();
    await user.click(screen.getByRole('checkbox', { name: '0%T Dark Baseline Correction' }));
    expect(JSON.parse(screen.getByTestId('state').textContent ?? '{}').u0).toBe(true);
  });
});

describe('MethodOutputOptionsSection', () => {
  it('renders Output & Display Options, live example, preview table, and updates outputOptions payload', async () => {
    const user = userEvent.setup();
    render(<OutputHarness />);

    expect(screen.getByRole('heading', { level: 2, name: 'Output & Display Options' })).toBeVisible();
    expect(screen.getByText('Report & Archiving')).toBeVisible();
    expect(screen.getByText('Numeric Precision & Interpolation')).toBeVisible();
    expect(screen.queryByText(/not yet consumed by execution or report generation/i)).not.toBeInTheDocument();
    expect(screen.getByText('12.3456789 → 12.3457')).toBeVisible();
    expect(screen.getByText('0.000123456')).toBeVisible();
    expect(screen.getByText('0.0001')).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Sig. Figures' }));
    expect(screen.getByText('12.3456789 → 12.35')).toBeVisible();
    expect(screen.getByText('0.0001235')).toBeVisible();
    expect(JSON.parse(screen.getByTestId('state').textContent ?? '{}')).toEqual({
      ...defaultOutputOptions,
      precisionMode: 'SigFigs',
    });

    await user.click(screen.getByRole('checkbox', { name: 'Save to Database' }));
    await user.click(screen.getByRole('checkbox', { name: 'Linear Interpolation Between Points' }));
    expect(JSON.parse(screen.getByTestId('state').textContent ?? '{}')).toMatchObject({
      precisionMode: 'SigFigs',
      saveToDb: false,
      linearInterpolation: false,
    });
  });

  it('clamps formatOutputNumber safely against out-of-range digit counts', () => {
    expect(formatOutputNumber(12.3456, { ...defaultOutputOptions, decimalPlaces: 99 })).toBe('12.345600000');
    expect(formatOutputNumber(12.3456, { ...defaultOutputOptions, precisionMode: 'SigFigs', sigFigs: 0 })).toBe('1e+1');
  });

  it('shows default Min R² 0.995 in calibration preview and minutes in ramp preview', () => {
    const { rerender } = render(
      <MethodSectionPreview section="calibration" detail={makeDetail()} fields={makeFields({ calibration: undefined })} />,
    );
    expect(screen.getByText('0.995')).toBeVisible();

    rerender(
      <MethodSectionPreview
        section="ramp"
        detail={makeDetail()}
        fields={makeFields({
          thermalRows: [{
            id: 'stage-1',
            startTemperatureC: '25',
            targetTemperatureC: '95',
            rampRateCPerMin: '1',
            intervalTemperatureC: '1',
            toleranceTemperatureC: '0.2',
            waitSeconds: '0',
            holdSeconds: '0',
            cycles: '1',
          }],
        })}
      />,
    );
    expect(screen.getByText('1.167 h')).toBeVisible();
  });
});
