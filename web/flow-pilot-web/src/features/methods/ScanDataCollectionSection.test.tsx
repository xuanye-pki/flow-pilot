import { useState } from 'react';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { Lambda35PeakCapabilities, ReferenceScanProfile } from './methodApi';
import type { MethodFormFields } from './methodEditorStore';
import { ScanDataCollectionSection } from './ScanDataCollectionSection';

const capabilities: Lambda35PeakCapabilities = {
  targetModel: 'Lambda 35 Peak',
  linearCellChangerSlotCounts: [8],
  acquisitionType: 'MpWavelengthScan',
  minWavelengthNm: 190,
  maxWavelengthNm: 1100,
  wavelengthMaxDecimals: 2,
  minIntervalNm: 0.05,
  maxIntervalNm: 10,
  intervalMaxDecimals: 2,
  maxExpectedPointCount: 100000,
  minLampSwitchWavelengthNm: 280,
  maxLampSwitchWavelengthNm: 450,
  defaultLampSwitchWavelengthNm: 340,
  speeds: [
    { code: 7, speedNmPerMin: 480, minIntervalNm: 0.2, maxIntervalNm: 10, label: '480 nm/min' },
    { code: 8, speedNmPerMin: 960, minIntervalNm: 0.4, maxIntervalNm: 10, label: '960 nm/min' },
  ],
  slits: [
    { bandwidthNm: 1, protocolPositionIndex: 1, label: '1.0 nm' },
    { bandwidthNm: 2, protocolPositionIndex: 2, label: '2.0 nm' },
  ],
  measurementModes: [
    { value: 'Absorbance', label: 'Absorbance (A)', unit: 'A', enabled: true },
    { value: 'PercentTransmittance', label: 'Transmittance (%T)', unit: '%T', enabled: true },
  ],
};

function makeFields(overrides: Partial<MethodFormFields> = {}): MethodFormFields {
  return {
    name: 'UV Scan',
    description: '',
    startWavelengthInput: '600',
    endWavelengthInput: '400',
    intervalInput: '1',
    scanSpeedCode: 7,
    measurementMode: 'Absorbance',
    slitBandwidthNm: 2,
    uvLampEnabled: true,
    visibleLampEnabled: true,
    lampSwitchWavelengthInput: '340',
    cycleCountInput: '1',
    cycleMode: 'Immediate',
    cycleIntervalInput: '10',
    cycleUnit: 's',
    use100Baseline: false,
    use0Baseline: false,
    ...overrides,
  };
}

function renderSection(options: {
  fields?: Partial<MethodFormFields>;
  referenceProfile?: ReferenceScanProfile | null;
  preview?: {
    startWavelengthNm: number;
    endWavelengthNm: number;
    pointsPerScan: number;
    scanSeconds: number;
    totalSeconds: number | null;
    totalIsLowerBound: boolean;
    lampSwitchWavelengthNm: number | null;
  } | null;
  readOnly?: boolean;
  fieldErrors?: Record<string, string>;
  adjustedInterval?: { from: string; to: string } | null;
} = {}) {
  const setField = vi.fn();
  const inputRef = vi.fn(() => () => {});
  render(
    <ScanDataCollectionSection
      fields={makeFields(options.fields)}
      capabilities={capabilities}
      referenceProfile={options.referenceProfile}
      preview={options.preview ?? {
        startWavelengthNm: 600,
        endWavelengthNm: 400,
        pointsPerScan: 201,
        scanSeconds: 25,
        totalSeconds: 25,
        totalIsLowerBound: false,
        lampSwitchWavelengthNm: 340,
      }}
      fieldErrors={options.fieldErrors ?? {}}
      readOnly={options.readOnly ?? false}
      setField={setField}
      inputRef={inputRef}
      adjustedInterval={options.adjustedInterval}
    />,
  );
  return { setField, inputRef };
}

describe('ScanDataCollectionSection', () => {
  it('renders numbered cards 01-04 and estimate strip matching spectrum-uv', () => {
    renderSection();
    expect(screen.getByRole('heading', { name: 'Data Collection' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: /01.*Measurement/ })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: /02.*Acquisition/ })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: /03.*Light Source/ })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: /04.*Cycles/ })).toBeInTheDocument();

    const strip = screen.getByRole('group', { name: 'Scan estimate' });
    expect(strip).toHaveTextContent('Est. Points: 201');
    expect(strip).toHaveTextContent('Est. Scan Time: 25.0 s');
    expect(screen.getByText('280 – 450 nm')).toBeInTheDocument();
    expect(screen.getByText('Auto UV + Visible')).toBeInTheDocument();
  });

  it('switches ordinate modes with FormSegmented and shows energy warning for E1/E2', async () => {
    const user = userEvent.setup();
    const { setField } = renderSection({ fields: { measurementMode: 'E1' } });
    expect(screen.getByText('E1 disables baseline corrections and AutoZero.')).toBeInTheDocument();

    const group = screen.getByRole('group', { name: 'Ordinate Mode' });
    for (const label of ['A', '%T', '%R', 'E1', 'E2']) {
      expect(within(group).getByRole('button', { name: label })).toBeInTheDocument();
    }
    await user.click(within(group).getByRole('button', { name: '%T' }));
    expect(setField).toHaveBeenCalledWith('measurementMode', 'PercentTransmittance');
  });

  it('toggles lamp switches and disables changeover wavelength when single-lamp', () => {
    renderSection({ fields: { uvLampEnabled: false, visibleLampEnabled: true } });
    expect(screen.getByText('Visible Only')).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: 'UV Lamp (Deuterium)' })).not.toBeChecked();
    expect(screen.getByRole('switch', { name: 'Visible Lamp (Tungsten)' })).toBeChecked();
    expect(screen.getByRole('textbox', { name: 'Lamp Changeover Wavelength' })).toBeDisabled();
  });

  it('uses FormNumberInput rejecting scientific notation and preserving exact decimals', () => {
    renderSection({
      fields: {
        startWavelengthInput: '1e3',
        endWavelengthInput: '400',
        scanSpeedCode: 480,
        intervalInput: '0.5',
        lampSwitchWavelengthInput: '319.20',
      },
      referenceProfile: {
        targetModel: 'Lambda 365+',
        defaults: {
          startWavelengthNm: 600,
          endWavelengthNm: 400,
          intervalNm: 1,
          speedNmPerMin: 480,
          measurementMode: 'Absorbance',
          slitBandwidthNm: 1,
          uvLampEnabled: true,
          visibleLampEnabled: true,
          lampSwitchWavelengthNm: 319.2,
        },
        linearCellChangerSlotCounts: [8],
        minLampSwitchWavelengthNm: 290,
        maxLampSwitchWavelengthNm: 370,
        slits: [1],
        speeds: [{ speedNmPerMin: 480, minIntervalNm: 0.1, maxIntervalNm: 10, intervalsNm: [0.5, 1] }],
      },
    });
    expect(screen.getByText('290 – 370 nm')).toBeInTheDocument();
    expect(screen.getByText('Fixed')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Lamp Changeover Wavelength' })).toHaveValue('319.20');
    expect(screen.getByRole('textbox', { name: 'Start Wavelength' })).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByRole('alert')).toHaveTextContent(/Scientific notation is not accepted/i);
  });

  it('reveals cycle mode and timed FormUnitInput when multiple timed cycles are configured', () => {
    renderSection({
      fields: {
        cycleCountInput: '3',
        cycleMode: 'Timed',
        cycleIntervalInput: '1e2',
        cycleUnit: 'min',
      },
      preview: {
        startWavelengthNm: 600,
        endWavelengthNm: 400,
        pointsPerScan: 201,
        scanSeconds: 25,
        totalSeconds: 50,
        totalIsLowerBound: true,
        lampSwitchWavelengthNm: 340,
      },
      adjustedInterval: { from: '0.2', to: '0.4' },
    });

    expect(screen.getByRole('group', { name: 'Cycle Mode' })).toBeInTheDocument();
    const interval = screen.getByRole('textbox', { name: 'Cycle Interval' });
    expect(interval).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByRole('combobox', { name: 'Cycle Interval unit' })).toBeInTheDocument();
    expect(screen.getByText('Cycle interval must exceed the estimated scan time.')).toBeInTheDocument();
    expect(screen.getByText('Data interval adjusted from 0.2 to 0.4 nm')).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Scan estimate' })).toHaveTextContent('3 cycles · Est. total: ≥ 50.0 s');
  });

  it('preserves empty, 0, negative, decimal, out-of-range, and scientific drafts across typing and blur without silent rewriting', async () => {
    const user = userEvent.setup();
    function StatefulSection() {
      const [fields, setFields] = useState<MethodFormFields>(() =>
        makeFields({ cycleCountInput: '2', cycleMode: 'Timed', cycleIntervalInput: '30' }),
      );
      return (
        <ScanDataCollectionSection
          fields={fields}
          capabilities={capabilities}
          preview={null}
          fieldErrors={{}}
          readOnly={false}
          setField={(key, value) => setFields((prev) => ({ ...prev, [key]: value }))}
          inputRef={() => () => undefined}
        />
      );
    }

    render(<StatefulSection />);
    const start = screen.getByRole<HTMLInputElement>('textbox', { name: 'Start Wavelength' });
    const interval = screen.getByRole<HTMLInputElement>('textbox', { name: 'Data Interval' });
    const cycleCount = screen.getByRole<HTMLInputElement>('textbox', { name: 'Cycle Count' });
    const cycleInterval = screen.getByRole<HTMLInputElement>('textbox', { name: 'Cycle Interval' });

    // Start wavelength: empty requires on blur; 0 / negative / out-of-range / decimal / scientific.
    await user.clear(start);
    expect(start).toHaveValue('');
    expect(start).not.toHaveAttribute('aria-invalid');
    await user.tab();
    expect(start).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a number.');

    await user.clear(start);
    await user.type(start, '0');
    expect(start).toHaveValue('0');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value greater than or equal to 190.');

    await user.clear(start);
    await user.type(start, '-10');
    expect(start).toHaveValue('-10');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value greater than or equal to 190.');

    await user.clear(start);
    await user.type(start, '1200');
    expect(start).toHaveValue('1200');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value less than or equal to 1100.');

    await user.clear(start);
    await user.type(start, '250.50');
    expect(start).toHaveValue('250.50');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();

    // Speed-linked data interval enforces minIntervalNm=0.2 and maxIntervalNm=10 for speed 480.
    await user.clear(interval);
    await user.type(interval, '0.1');
    expect(interval).toHaveValue('0.1');
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a value greater than or equal to 0.2.');
    await user.clear(interval);
    await user.type(interval, '0.50');
    expect(interval).toHaveValue('0.50');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();

    // Cycle interval is required when timed, preserves incomplete draft until blur, and shows a single alert.
    await user.clear(cycleInterval);
    await user.type(cycleInterval, '0.');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    await user.tab();
    expect(cycleInterval).toHaveValue('0.');
    const ciAlerts = screen.getAllByRole('alert');
    expect(ciAlerts).toHaveLength(1);
    expect(ciAlerts[0]).toHaveTextContent('Enter a complete number.');
    expect(cycleInterval).toHaveAttribute('aria-describedby', ciAlerts[0].id);

    // Cycle count preserves 0/negative/decimal instead of clamping silently to 1.
    await user.clear(cycleCount);
    await user.type(cycleCount, '0');
    expect(cycleCount).toHaveValue('0');
    expect(screen.getByText('Enter a value greater than or equal to 1.')).toBeInTheDocument();
    await user.clear(cycleCount);
    await user.type(cycleCount, '2.5');
    expect(cycleCount).toHaveValue('2.5');
    expect(screen.getByText('Enter an integer.')).toBeInTheDocument();
  });

  it('does not treat scientific notation as matching a discrete offline interval option', () => {
    renderSection({
      fields: {
        scanSpeedCode: 480,
        intervalInput: '1e0',
      },
      referenceProfile: {
        targetModel: 'Lambda 365+',
        defaults: {
          startWavelengthNm: 600,
          endWavelengthNm: 400,
          intervalNm: 1,
          speedNmPerMin: 480,
          measurementMode: 'Absorbance',
          slitBandwidthNm: 1,
          uvLampEnabled: true,
          visibleLampEnabled: true,
          lampSwitchWavelengthNm: 319.2,
        },
        linearCellChangerSlotCounts: [8],
        minLampSwitchWavelengthNm: 290,
        maxLampSwitchWavelengthNm: 370,
        slits: [1, 2],
        speeds: [{ speedNmPerMin: 480, minIntervalNm: 0.1, maxIntervalNm: 10, intervalsNm: [0.5, 1] }],
      },
    });

    const intervalSelect = screen.getByRole('combobox', { name: 'Data Interval' });
    expect(intervalSelect).not.toHaveTextContent('1.00 nm');
    expect(screen.getByRole('combobox', { name: 'Slit Width' })).toHaveTextContent('2.0 nm');
  });

  it('disables all interactive fields in readOnly mode and displays lamps off status when both lamps are off', () => {
    renderSection({
      readOnly: true,
      fields: {
        uvLampEnabled: false,
        visibleLampEnabled: false,
        cycleCountInput: '3',
        cycleMode: 'Timed',
        cycleIntervalInput: '1e2',
      },
    });

    expect(screen.getByText('Off')).toBeInTheDocument();
    expect(screen.getByText('No lamps enabled; switch wavelength is inactive')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Start Wavelength' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: 'End Wavelength' })).toBeDisabled();
    expect(screen.getByRole('combobox', { name: 'Scan Speed' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('textbox', { name: 'Data Interval' })).toBeDisabled();
    expect(screen.getByRole('combobox', { name: 'Slit Width' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('switch', { name: 'UV Lamp (Deuterium)' })).toBeDisabled();
    expect(screen.getByRole('switch', { name: 'Visible Lamp (Tungsten)' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: 'Lamp Changeover Wavelength' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: 'Cycle Count' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: 'Cycle Interval' })).toBeDisabled();
    expect(screen.getByRole('combobox', { name: 'Cycle Interval unit' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
