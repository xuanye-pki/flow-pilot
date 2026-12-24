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
});
