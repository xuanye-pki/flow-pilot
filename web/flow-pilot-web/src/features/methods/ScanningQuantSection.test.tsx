import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ScanningQuantAcquisition, ScanningQuantAcquisitionPreview } from './ScanningQuantSection';
import { defaultScanningQuant, estimateScanningQuantAcquisition, fieldsFromQuant } from './scanningQuantDraft';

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
    const collection = within(screen.getByRole('region', { name: 'Scanning quant · Acquisition' }));
    const measurement = within(collection.getByRole('region', { name: '1. Measurement range' }));
    const acquisition = within(collection.getByRole('region', { name: '2. Acquisition parameters' }));
    const start = measurement.getByRole('textbox', { name: 'Start wavelength (nm)' });
    const speed = acquisition.getByRole('textbox', { name: 'Scan speed (nm/min)' });
    expect(measurement.getByRole('textbox', { name: 'End wavelength (nm)' })).toHaveValue('400');
    expect(acquisition.getByRole('textbox', { name: 'Data interval (nm)' })).toHaveValue('1');
    expect(collection.getAllByRole('textbox')).toHaveLength(4);
    expect(collection.queryByRole('combobox')).not.toBeInTheDocument();
    expect(collection.getByRole('group', { name: 'Scanning quant estimate' })).toHaveTextContent(/201 pts.*25.0 s/);
    const preview = within(screen.getByRole('region', { name: 'Scanning quant preview' }));
    expect(preview.getByRole('group', { name: 'Scan direction (start to end)' })).toHaveTextContent(/Start wavelength200 nm.*End wavelength400 nm/);
    expect(preview.getByText('Analyte: dsDNA (ng/µL)')).toBeInTheDocument();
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
    expect(estimate).toHaveTextContent(/201 pts.*25.0 s/);
    expect(screen.getByRole('group', { name: 'Scan direction (start to end)' }))
      .toHaveTextContent(/Start wavelength400\.0000000000000000000000001 nm.*End wavelength200 nm/);

    rerender(edit({ ...fields, startWavelengthInput: '1e' }).view);
    expect(estimate).toHaveTextContent(/Estimated points: —.*Estimated scan time: —/);
    expect(screen.queryByRole('group', { name: 'Scan direction (start to end)' })).not.toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Scanning quant preview' })).toHaveTextContent('No preview available');
    expect(screen.getByRole('textbox', { name: 'Start wavelength (nm)' })).toHaveValue('1e');
  });
});
