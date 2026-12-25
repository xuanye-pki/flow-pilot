import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ScanningQuantAcquisition, ScanningQuantAcquisitionPreview } from './ScanningQuantSection';
import { defaultScanningQuant, estimateScanningQuantAcquisition, fieldsFromQuant } from '../domain/scanningQuantDraft';

const fields = { startWavelengthInput: '200', endWavelengthInput: '400', intervalInput: '1' };
const value = fieldsFromQuant(defaultScanningQuant('Lambda 365+'));

function edit(fieldsForPlan = fields) {
  const plan = estimateScanningQuantAcquisition(fieldsForPlan, value.speedInput);
  const onChange = vi.fn();
  const onSpeedChange = vi.fn();
  const view = <>
    <ScanningQuantAcquisition fields={fieldsForPlan} value={value} plan={plan}
      inputRef={() => () => undefined} feedback={() => ({ error: false })} onChange={onChange} onSpeedChange={onSpeedChange} />
    <ScanningQuantAcquisitionPreview plan={plan} analyte={value.componentName} concentrationUnit={value.concentrationUnit} />
  </>;
  return { view, onChange, onSpeedChange };
}

describe('Scanning Quant acquisition presentation', () => {
  it('groups only its four draft inputs and displays one shared plan without a spectrum', () => {
    const { view, onChange, onSpeedChange } = edit();
    render(view);
    const collection = within(screen.getByRole('region', { name: 'Data Collection' }));
    const measurement = within(collection.getByRole('region', { name: 'Measurement' }));
    const acquisition = within(collection.getByRole('region', { name: 'Acquisition' }));
    const start = measurement.getByRole('textbox', { name: 'Start Wavelength' });
    const speed = acquisition.getByRole('textbox', { name: 'Scan Speed' });
    expect(measurement.getByRole('textbox', { name: 'End Wavelength' })).toHaveValue('400');
    expect(acquisition.getByRole('textbox', { name: 'Data Interval' })).toHaveValue('1');
    expect(collection.getAllByRole('textbox')).toHaveLength(4);
    expect(collection.queryByRole('combobox')).not.toBeInTheDocument();
    expect(collection.getByRole('group', { name: 'Scanning quant estimate' })).toHaveTextContent(/201.*25\.0 s/);
    const preview = within(screen.getByRole('region', { name: 'Scanning quant preview' }));
    expect(preview.getByText('200 – 400 nm')).toBeInTheDocument();
    expect(preview.getByText('dsDNA (ng/µL)')).toBeInTheDocument();
    expect(preview.queryByRole('img')).not.toBeInTheDocument();

    fireEvent.change(start, { target: { value: '1e' } });
    expect(onChange).toHaveBeenCalledWith('startWavelengthInput', '1e');
    fireEvent.change(speed, { target: { value: '480.0000000000000000000000001' } });
    expect(onSpeedChange).toHaveBeenCalledWith('480.0000000000000000000000001');
  });

  it('preserves descending and exact endpoint text, then clears both presentations for invalid acquisition', () => {
    const first = edit({ ...fields, startWavelengthInput: '400.0000000000000000000000001', endWavelengthInput: '200' });
    const { rerender } = render(first.view);
    const estimate = screen.getByRole('group', { name: 'Scanning quant estimate' });
    expect(estimate).toHaveTextContent(/201.*25\.0 s/);
    expect(screen.getByText('400.0000000000000000000000001 – 200 nm')).toBeInTheDocument();

    rerender(edit({ ...fields, startWavelengthInput: '1e' }).view);
    expect(estimate).toHaveTextContent(/Est\. Points: —.*Est\. Scan Time: —/);
    expect(screen.getByRole('region', { name: 'Scanning quant preview' })).toHaveTextContent('Preview paused. Check acquisition parameters.');
    expect(screen.getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('1e');
  });

  it('renders 4-card optics/cycles mode with E1 alert and renders chart only when showChart is enabled', () => {
    const plan = estimateScanningQuantAcquisition(fields, value.speedInput);
    render(
      <>
        <ScanningQuantAcquisition
          fields={fields}
          value={value}
          plan={plan}
          inputRef={() => () => undefined}
          feedback={() => ({ error: false })}
          onChange={vi.fn()}
          onSpeedChange={vi.fn()}
          opticsFields={{
            measurementMode: 'E1',
            slitBandwidthNm: 1,
            uvLampEnabled: true,
            visibleLampEnabled: true,
            lampSwitchWavelengthInput: '326',
            cycleCountInput: '2',
            cycleMode: 'Timed',
            cycleIntervalInput: '1',
            cycleUnit: 'min',
          }}
          onFieldChange={vi.fn()}
        />
        <ScanningQuantAcquisitionPreview
          plan={plan}
          analyte={value.componentName}
          concentrationUnit={value.concentrationUnit}
          showChart
        />
      </>,
    );
    expect(screen.getByRole('alert')).toHaveTextContent(/E1|energy/i);
    expect(screen.getByRole('combobox', { name: /Slit/i })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: /UV|Deuterium/i })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Scan cycles|Cycle count/i })).toHaveValue('2');
    expect(screen.getByRole('textbox', { name: /Cycle interval/i })).toHaveValue('1');
    expect(within(screen.getByRole('region', { name: 'Scanning quant preview' })).getByRole('img')).toBeInTheDocument();
  });

  it('uses dropdowns for speed/interval with referenceProfile and preserves custom precision values', () => {
    const custom = { ...value, speedInput: '480.125' };
    const customFields = { ...fields, intervalInput: '0.75' };
    const plan = estimateScanningQuantAcquisition(customFields, custom.speedInput);
    render(
      <ScanningQuantAcquisition
        fields={customFields}
        value={custom}
        plan={plan}
        inputRef={() => () => undefined}
        feedback={() => ({ error: false })}
        onChange={vi.fn()}
        onSpeedChange={vi.fn()}
        referenceProfile={{
          targetModel: 'Lambda 365+',
          linearCellChangerSlotCounts: [8],
          defaults: {
            startWavelengthNm: 200,
            endWavelengthNm: 400,
            intervalNm: 1,
            speedNmPerMin: 480,
            measurementMode: 'Absorbance',
            slitBandwidthNm: 1,
            uvLampEnabled: true,
            visibleLampEnabled: true,
            lampSwitchWavelengthNm: 319.2,
          },
          speeds: [{ speedNmPerMin: 480, minIntervalNm: 0.5, maxIntervalNm: 5, intervalsNm: [0.5, 1, 2] }],
          slits: [1, 2],
          minLampSwitchWavelengthNm: 290,
          maxLampSwitchWavelengthNm: 370,
        }}
      />,
    );
    expect(screen.getByRole('combobox', { name: 'Scan Speed' })).toHaveTextContent('480.125 nm/min');
    expect(screen.getByRole('textbox', { name: 'Data Interval' })).toHaveValue('0.75');
  });
});
