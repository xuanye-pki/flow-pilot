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
    const collection = within(screen.getByRole('region', { name: '扫描定量 · 采集参数' }));
    const measurement = within(collection.getByRole('region', { name: '1. 测量范围' }));
    const acquisition = within(collection.getByRole('region', { name: '2. 采集参数' }));
    const start = measurement.getByRole('textbox', { name: '起始波长 (nm)' });
    const speed = acquisition.getByRole('textbox', { name: '扫描速度 (nm/min)' });
    expect(measurement.getByRole('textbox', { name: '结束波长 (nm)' })).toHaveValue('400');
    expect(acquisition.getByRole('textbox', { name: '采点间隔 (nm)' })).toHaveValue('1');
    expect(collection.getAllByRole('textbox')).toHaveLength(4);
    expect(collection.queryByRole('combobox')).not.toBeInTheDocument();
    expect(collection.getByRole('group', { name: '扫描定量估算' })).toHaveTextContent(/201 点.*25.0 s/);
    const preview = within(screen.getByRole('region', { name: '扫描定量预览' }));
    expect(preview.getByRole('group', { name: '扫描方向（起始到结束）' })).toHaveTextContent(/起始波长200 nm.*结束波长400 nm/);
    expect(preview.getByText('分析物：dsDNA (ng/µL)')).toBeInTheDocument();
    expect(preview.queryByRole('img')).not.toBeInTheDocument();

    fireEvent.change(start, { target: { value: '1e' } });
    expect(onChange).toHaveBeenCalledWith('startWavelengthInput', '1e');
    fireEvent.change(speed, { target: { value: '480.0000000000000000000000001' } });
    expect(onSpeedChange).toHaveBeenCalledWith('480.0000000000000000000000001');
  });

  it('preserves descending and exact endpoint text, then clears both presentations for invalid acquisition', () => {
    const first = edit({ ...fields, startWavelengthInput: '400.0000000000000000000000001', endWavelengthInput: '200' });
    const { rerender } = render(first.view);
    const estimate = screen.getByRole('group', { name: '扫描定量估算' });
    expect(estimate).toHaveTextContent(/201 点.*25.0 s/);
    expect(screen.getByRole('group', { name: '扫描方向（起始到结束）' }))
      .toHaveTextContent(/起始波长400\.0000000000000000000000001 nm.*结束波长200 nm/);

    rerender(edit({ ...fields, startWavelengthInput: '1e' }).view);
    expect(estimate).toHaveTextContent(/预计采点：—.*预计扫描时间：—/);
    expect(screen.queryByRole('group', { name: '扫描方向（起始到结束）' })).not.toBeInTheDocument();
    expect(screen.getByRole('region', { name: '扫描定量预览' })).toHaveTextContent('暂无预览');
    expect(screen.getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('1e');
  });
});
