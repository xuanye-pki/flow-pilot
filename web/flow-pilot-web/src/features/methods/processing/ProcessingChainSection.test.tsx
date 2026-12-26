import { useState } from 'react';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ProcessingChainSection } from './ProcessingChainSection';
import { maxStepsPerChain, newProcessingStep, type ProcessingConfiguration } from './processingChains';

describe('processing configuration', () => {
  it('locates and repairs a dormant Smooth endpoint by step UUID without turning the range on', async () => {
    const user = userEvent.setup();
    const smooth = newProcessingStep('Smooth', []);
    smooth.parameters = { ...smooth.parameters, overRange: 'false', start: 'bad-number', end: '510' };
    const earlier = newProcessingStep('Derivative', []);
    const path = 'configuration.processing.preProcessChain[1].parameters.start';
    const staleIndex = 'configuration.processing.preProcessChain[0].parameters.start';
    const onChange = vi.fn<(working: ProcessingConfiguration) => void>();
    function Editor() {
      const [value, setValue] = useState<ProcessingConfiguration>({ preProcessChain: [earlier, smooth], postProcessChain: [] });
      const [diagnostic, setDiagnostic] = useState(true);
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing" value={value}
        onChange={next => { setValue(next); onChange(next); setDiagnostic(false); }}
        fieldErrors={diagnostic ? { [path]: 'Invalid endpoint' } : {}}
        locate={diagnostic ? { path: staleIndex, target: { kind: 'step', id: smooth.id, field: 'parameters.start' } } : undefined} />;
    }
    render(<Editor />);
    const start = screen.getByRole('textbox', { name: /^Start$/u });
    expect(start).toHaveValue('bad-number');
    expect(start).toHaveFocus();
    expect(screen.queryByRole('textbox', { name: /^End$/u })).not.toBeInTheDocument();
    expect(screen.getByLabelText('Smooth over range')).not.toBeChecked();
    expect(onChange).not.toHaveBeenCalled();
    await user.clear(start);
    expect(start).toHaveFocus();
    await user.type(start, '450.25');
    expect(start).toHaveValue('450.25');
    expect(start).toHaveFocus();
    expect(onChange.mock.lastCall?.[0].preProcessChain).toEqual([
      earlier, { ...smooth, parameters: { ...smooth.parameters, start: '450.25' } },
    ]);
    await user.tab();
    expect(screen.queryByRole('textbox', { name: /^Start$/u })).not.toBeInTheDocument();
  });

  it('points Interpolate after Convert X to a recorded upstream preview without populating any coordinates', async () => {
    const convert = newProcessingStep('ConvertX', []);
    const interpolate = newProcessingStep('Interpolate', [convert]);
    const value = { preProcessChain: [convert, interpolate], postProcessChain: [] };
    const previewPorts = { listSources: vi.fn(), renderCurve: vi.fn() };
    const onChange = vi.fn();
    const props = { methodType: 'Scan', chain: 'preProcessChain' as const, label: 'Processing',
      value, onChange, fieldErrors: {}, range: [500, 520] as const, previewPorts };
    const view = render(<ProcessingChainSection {...props} />);
    const cue = /Select the preceding enabled step and calculate an Up to selected step preview/i;
    expect(screen.queryByText(cue)).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('option', { name: /^2\. Interpolate/i }));
    expect(screen.getByText(cue)).toBeVisible();
    expect(screen.getByRole('textbox', { name: /^Start/ })).toHaveValue('');
    expect(screen.getByRole('textbox', { name: /^End/ })).toHaveValue('');
    expect(onChange).not.toHaveBeenCalled();
    expect(previewPorts.listSources).not.toHaveBeenCalled();

    view.rerender(<ProcessingChainSection {...props}
      value={{ ...value, preProcessChain: [{ ...convert, enabled: false }, interpolate] }} />);
    expect(screen.queryByText(cue)).not.toBeInTheDocument();
    view.rerender(<ProcessingChainSection {...props} previewPorts={undefined} />);
    expect(screen.queryByText(cue)).not.toBeInTheDocument();
  });

  it('selects the offending step UUID rather than the old server index and focuses its editable field', () => {
    const first = newProcessingStep('Difference', []);
    const bad = { ...newProcessingStep('Smooth', [first]), name: '', parameters: { width: '8' } };
    const props = {
      methodType: 'Scan', chain: 'preProcessChain' as const, label: 'Processing',
      value: { preProcessChain: [bad, first], postProcessChain: [] },
      onChange: vi.fn(), fieldErrors: {},
    };
    const view = render(<ProcessingChainSection {...props}
      locate={{ path: 'configuration.processing.preProcessChain[1].name', target: { kind: 'step', id: bad.id, field: 'name' } }} />);
    expect(screen.queryByRole('textbox', { name: 'Step name' })).not.toBeInTheDocument();
    expect(document.activeElement).toHaveAttribute('data-processing-step', bad.id);
    view.rerender(<ProcessingChainSection {...props}
      locate={{ path: 'configuration.processing.preProcessChain[1].parameters', target: { kind: 'step', id: bad.id, field: 'parameters' } }} />);
    expect(screen.getByLabelText('Step Parameters')).toHaveFocus();
    view.rerender(<ProcessingChainSection {...props}
      locate={{ path: 'configuration.processing.preProcessChain[1].parameters.width', target: { kind: 'step', id: bad.id, field: 'parameters.width' } }} />);
    const width = screen.getByRole('combobox', { name: 'Window width (pts)' });
    expect(width).toHaveTextContent('8 (unsupported)');
    expect(width).toHaveFocus();
  });

  it('keeps independent Peak Table display modes and remembers inactive precision without writing defaults', async () => {
    const user = userEvent.setup();
    const preset = newProcessingStep('PeakTable', [], undefined, [380, 780]);
    const step = { ...preset, parameters: { ...preset.parameters, xDecimals: '1.e0', yDecimals: '4e0' } };
    const onChange = vi.fn();
    const doc = { preProcessChain: [step], postProcessChain: [] };
    function View() {
      const [value, setValue] = useState<ProcessingConfiguration>(doc);
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={value} fieldErrors={{}} onChange={(next) => { setValue(next); onChange(next); }} />;
    }
    render(<View />);
    await user.click(screen.getByRole('tab', { name: 'Formatting' }));
    const controls = within(screen.getByLabelText('Step Parameters'));
    const select = async (label: string, option: string) => {
      await user.click(controls.getByRole('combobox', { name: label }));
      await user.click(screen.getByRole('option', { name: option }));
    };
    const selectMode = async (label: string, option: string) => {
      const group = controls.getByRole('group', { name: new RegExp(`^${label}\\b`, 'u') });
      await user.click(within(group).getByRole('button', { name: option }));
    };
    const saved = () => onChange.mock.lastCall![0].preProcessChain[0];
    expect(controls.getByRole('combobox', { name: 'X decimal places' })).toHaveTextContent('1');
    expect(controls.getByRole('combobox', { name: 'Y decimal places' })).toHaveTextContent('4');
    expect(onChange).not.toHaveBeenCalled();
    await selectMode('Y precision mode', 'Significant figures');
    expect(saved().parameters.xDecimals).toBe('1.e0');
    await selectMode('Y precision mode', 'Decimal places');
    await select('X decimal places', '0');
    await selectMode('X precision mode', 'Significant figures');
    expect(controls.getByRole('combobox', { name: 'X significant figures' })).toHaveTextContent('4');
    expect(saved().parameters).not.toHaveProperty('xSignificantFigures');
    await select('X significant figures', '2');
    await selectMode('Y precision mode', 'Significant figures');
    await select('Y significant figures', '15');
    await selectMode('X precision mode', 'Decimal places');
    expect(controls.getByRole('combobox', { name: 'X decimal places' })).toHaveTextContent('0');
    expect(saved().parameters).toEqual({ ...step.parameters, xDecimals: '0', xSignificantFigures: '2',
      yPrecisionMode: 'SignificantFigure', ySignificantFigures: '15' });
    await selectMode('X precision mode', 'Significant figures');
    expect(controls.getByRole('combobox', { name: 'X significant figures' })).toHaveTextContent('2');
    expect(saved().id).toBe(step.id);
    expect(saved().dependsOn).toEqual(step.dependsOn);
  });

  it('locates a bad remembered Peak Table format directly, even while its mode is dormant', () => {
    const step = { ...newProcessingStep('PeakTable', []), parameters: { xSignificantFigures: '16' } };
    const path = 'configuration.processing.preProcessChain[0].parameters.xSignificantFigures';
    render(<ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
      value={{ preProcessChain: [step], postProcessChain: [] }} onChange={vi.fn()}
      fieldErrors={{ [path]: 'Invalid precision' }}
      locate={{ path, target: { kind: 'step', id: step.id, field: 'parameters.xSignificantFigures' } }} />);
    const input = screen.getByRole('combobox', { name: 'X significant figures' });
    expect(input).toHaveTextContent('16 (unsupported)');
    expect(input).toHaveFocus();
  });

  it('does not disguise an already-invalid extreme legacy precision token as supported zero', () => {
    const step = newProcessingStep('PeakTable', []);
    const value = { preProcessChain: [{ ...step, parameters: { ...step.parameters, xDecimals: '0e1000' } }], postProcessChain: [] };
    const onChange = vi.fn();
    const path = 'configuration.processing.preProcessChain[0].parameters.xDecimals';
    render(<ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
      value={value} onChange={onChange} fieldErrors={{ [path]: 'Invalid precision' }}
      locate={{ path, target: { kind: 'step', id: step.id, field: 'parameters.xDecimals' } }} />);
    const input = screen.getByRole('combobox', { name: 'X decimal places' });
    expect(input).toHaveTextContent('0e1000 (unsupported)');
    expect(input).toHaveFocus();
    expect(onChange).not.toHaveBeenCalled();
  });

  it('inserts before the row menu target, not the selected step; Escape makes no edit', async () => {
    const user = userEvent.setup();
    const first = newProcessingStep('Smooth', []);
    const second = { ...newProcessingStep('Equation', [first]), dependsOn: [first.id] };
    const onChange = vi.fn();
    function Editor() {
      const [value, setValue] = useState<ProcessingConfiguration>({ preProcessChain: [first, second], postProcessChain: [] });
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={value} onChange={next => { setValue(next); onChange(next); }} fieldErrors={{}} />;
    }
    render(<Editor />);
    await user.click(screen.getByRole('option', { name: /^2\. Equation/u }));
    const pickBefore = async () => {
      await user.click(await screen.findByRole('button', { name: 'Actions for Smooth' }));
      await user.click(await screen.findByRole('menuitem', { name: 'Insert step before…' }));
      return screen.findByRole('menuitem', { name: 'Derivative' });
    };
    await pickBefore();
    expect(screen.getByText('Insert before step 1')).toBeVisible();
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
    expect(onChange).not.toHaveBeenCalled();

    await user.click(await pickBefore());
    expect(onChange).toHaveBeenCalledTimes(1);
    const steps: ProcessingConfiguration['preProcessChain'] = onChange.mock.lastCall![0].preProcessChain;
    expect(steps.map(({ type }) => type)).toEqual(['Derivative', 'Smooth', 'Equation']);
    expect(steps.slice(1)).toEqual([first, second]);
    expect(steps[0].id).not.toBe(first.id);
    expect(screen.getByRole('option', { name: /^1\. Derivative/u })).toHaveAttribute('aria-selected', 'true');
  });

  it('defaults a new step to the range at its insertion point, preserving preceding exact bounds', async () => {
    const user = userEvent.setup();
    const resample = { ...newProcessingStep('Interpolate', []), parameters: {
      start: '500.0000000000000001', end: '400.0000000000000001', delta: '1',
    } };
    const onChange = vi.fn();
    render(<ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
      range={[800, 200]} value={{ preProcessChain: [resample], postProcessChain: [] }}
      fieldErrors={{}} onChange={onChange} />);
    await user.click(screen.getByRole('button', { name: 'Add Step' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Normalize' }));
    const appended = onChange.mock.lastCall![0].preProcessChain;
    expect(appended[0]).toEqual(resample);
    expect(appended[1].parameters).toMatchObject({ start: '400.0000000000000001', end: '500.0000000000000001' });

    await user.click(screen.getByRole('button', { name: 'Actions for Interpolate' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Insert step before…' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Peak Table' }));
    const inserted = onChange.mock.lastCall![0].preProcessChain;
    expect(inserted[0].parameters).toMatchObject({ start: '800', end: '200' });
    expect(inserted[1]).toEqual(resample);
  });

  it('lists wavelength units for Scan without rewriting a saved time unit until explicitly changed', async () => {
    const user = userEvent.setup();
    const saved = { ...newProcessingStep('ConvertX', []), parameters: { unit: 'min', delta: '0.123400' } };
    const onChange = vi.fn();
    function Editor() {
      const [value, setValue] = useState<ProcessingConfiguration>({ preProcessChain: [saved], postProcessChain: [] });
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing" value={value}
        fieldErrors={{}} onChange={next => { setValue(next); onChange(next); }} />;
    }
    render(<Editor />);
    const unit = screen.getByRole('combobox', { name: 'X unit' });
    expect(unit).toHaveTextContent('min (unsupported)');
    await user.click(unit);
    const options = screen.getAllByRole('option');
    expect(options.map(option => option.textContent)).toEqual([
      'Nanometers (nm)', 'Wavenumber (cm⁻¹)', 'Microns (µm)', 'Angstrom (Å)', 'min (unsupported)',
    ]);
    expect(options.at(-1)).toHaveAttribute('aria-disabled', 'true');
    await user.keyboard('{Escape}');
    expect(onChange).not.toHaveBeenCalled();
    await user.click(screen.getByRole('checkbox', { name: /^Enable / }));
    expect(onChange.mock.lastCall![0].preProcessChain[0].parameters).toEqual(saved.parameters);
    onChange.mockClear();
    await user.click(unit);
    await user.click(screen.getByRole('option', { name: 'Angstrom (Å)' }));
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange.mock.lastCall![0].preProcessChain[0].parameters).toEqual({ unit: 'A', delta: '10' });
  });

  it('inserts using the earlier prefix, but duplicates an existing Scan conversion verbatim', async () => {
    const user = userEvent.setup();
    const later = { ...newProcessingStep('ConvertY', []), name: 'Existing conversion', parameters: { unit: '%T' } };
    const onChange = vi.fn<(value: ProcessingConfiguration) => void>();
    render(<ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
      scanOrdinate="%T" value={{ preProcessChain: [later], postProcessChain: [] }} fieldErrors={{}} onChange={onChange} />);
    const actions = () => screen.getByRole('button', { name: 'Actions for Convert Y' });
    await user.click(actions());
    await user.click(screen.getByRole('menuitem', { name: 'Insert step before…' }));
    await user.click(await screen.findByRole('menuitem', { name: /^Convert Y$/u }));
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange.mock.lastCall![0].preProcessChain).toEqual([
      expect.objectContaining({ type: 'ConvertY', parameters: { unit: 'A' } }), later,
    ]);

    await user.click(actions());
    await user.click(screen.getByRole('menuitem', { name: 'Duplicate' }));
    expect(onChange).toHaveBeenCalledTimes(2);
    const [original, copy] = onChange.mock.lastCall![0].preProcessChain;
    expect(original).toEqual(later);
    expect(copy?.parameters).toEqual(later.parameters);
    expect(copy?.id).not.toBe(later.id);
    expect(copy).not.toHaveProperty('name');
  });

  it('appends a Scan conversion after the selected step using its new axis in one edit', async () => {
    const user = userEvent.setup();
    const conversion = newProcessingStep('ConvertX', []);
    const before = [newProcessingStep('ConvertY', []), conversion];
    const onChange = vi.fn<(value: ProcessingConfiguration) => void>();
    render(<ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
      value={{ preProcessChain: before, postProcessChain: [] }} fieldErrors={{}} onChange={onChange} />);
    await user.click(screen.getByRole('option', { name: /^2\. Convert X/u }));
    await user.click(screen.getByRole('button', { name: 'Add Step' }));
    await user.click(screen.getByRole('menuitem', { name: /^Convert X$/u }));
    expect(onChange).toHaveBeenCalledExactlyOnceWith({
      preProcessChain: [...before, expect.objectContaining({ type: 'ConvertX', parameters: { unit: 'nm', delta: '1' } })],
      postProcessChain: [],
    });
  });

  it('inserts Scan Convert X at the requested location and duplicates exact values instead of reseeding', async () => {
    const user = userEvent.setup();
    const later = { ...newProcessingStep('ConvertX', []), name: 'Existing X conversion', parameters: { unit: 'um', delta: '0.123400' } };
    const onChange = vi.fn<(value: ProcessingConfiguration) => void>();
    render(<ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
      value={{ preProcessChain: [later], postProcessChain: [] }} fieldErrors={{}} onChange={onChange} />);
    const actions = () => screen.getByRole('button', { name: 'Actions for Convert X' });
    await user.click(actions());
    await user.click(screen.getByRole('menuitem', { name: 'Insert step before…' }));
    await user.click(await screen.findByRole('menuitem', { name: /^Convert X$/u }));
    expect(onChange.mock.lastCall![0].preProcessChain).toEqual([
      expect.objectContaining({ type: 'ConvertX', parameters: { unit: 'cm-1', delta: '100' } }), later,
    ]);
    await user.click(actions());
    await user.click(screen.getByRole('menuitem', { name: 'Duplicate' }));
    expect(onChange).toHaveBeenCalledTimes(2);
    const [original, copy] = onChange.mock.lastCall![0].preProcessChain;
    expect(original).toEqual(later);
    expect(copy?.parameters).toEqual(later.parameters);
    expect(copy?.id).not.toBe(later.id);
    expect(copy).not.toHaveProperty('name');
  });

  it('lists only time units for TimeDrive and preserves a legacy wavelength literal until explicit replacement', async () => {
    const user = userEvent.setup();
    const legacy = { ...newProcessingStep('ConvertX', []), parameters: { unit: 'cm-1', delta: '0.123400' } };
    const onChange = vi.fn<(value: ProcessingConfiguration) => void>();
    function Editor() {
      const [value, setValue] = useState<ProcessingConfiguration>({ preProcessChain: [legacy], postProcessChain: [] });
      return <ProcessingChainSection methodType="TimeDrive" chain="preProcessChain" label="Processing"
        timeAxisUnit="s" value={value} onChange={next => { setValue(next); onChange(next); }} fieldErrors={{}} />;
    }
    render(<Editor />);
    const unit = screen.getByRole('combobox', { name: 'X unit' });
    expect(unit).toHaveTextContent('cm-1 (unsupported)');
    expect(screen.getByRole('textbox', { name: 'Target unit interval' })).toHaveValue('0.123400');
    await user.click(unit);
    const options = screen.getAllByRole('option');
    expect(options.map(option => option.textContent)).toEqual([
      'Seconds (s)', 'Minutes (min)', 'Hours (h)', 'cm-1 (unsupported)',
    ]);
    expect(options.at(-1)).toHaveAttribute('aria-disabled', 'true');
    await user.keyboard('{Escape}');
    expect(onChange).not.toHaveBeenCalled();
    await user.click(screen.getByRole('checkbox', { name: /^Enable / }));
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].parameters).toEqual(legacy.parameters);
    onChange.mockClear();
    await user.click(unit);
    await user.click(screen.getByRole('option', { name: 'Seconds (s)' }));
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange.mock.lastCall?.[0].preProcessChain[0]).toMatchObject({
      id: legacy.id, parameters: { unit: 's', delta: '10' },
    });
  });

  it('inserts a time conversion before a legacy axis without applying later units', async () => {
    const user = userEvent.setup();
    const next = { ...newProcessingStep('ConvertX', []), name: 'Later conversion', parameters: { unit: 'um', delta: '0.123400' } };
    const onChange = vi.fn<(value: ProcessingConfiguration) => void>();
    render(<ProcessingChainSection methodType="TimeDrive" chain="preProcessChain" label="Processing"
      timeAxisUnit="s" value={{ preProcessChain: [next], postProcessChain: [] }} onChange={onChange} fieldErrors={{}} />);
    await user.click(screen.getByRole('button', { name: 'Actions for Convert X' }));
    await user.click(screen.getByRole('menuitem', { name: /^Insert step before…$/u }));
    await user.click(screen.getByRole('menuitem', { name: /^Convert X$/u }));
    const steps = onChange.mock.lastCall?.[0].preProcessChain;
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(steps?.[0].parameters).toEqual({ unit: 'min', delta: '0.1' });
    expect(steps?.[1]).toEqual(next);
  });

  it('inserts the only allowed Equation before in one edit without a second chooser', async () => {
    const user = userEvent.setup();
    const first = newProcessingStep('Equation', []);
    const onChange = vi.fn();
    render(<ProcessingChainSection methodType="WavelengthQuant" chain="postProcessChain" label="Processing"
      value={{ preProcessChain: [], postProcessChain: [first] }} onChange={onChange} fieldErrors={{}} />);
    await user.click(screen.getByRole('button', { name: 'Actions for Equation' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Insert Equation before' }));
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
    expect(onChange).toHaveBeenCalledTimes(1);
    const steps: ProcessingConfiguration['postProcessChain'] = onChange.mock.lastCall![0].postProcessChain;
    expect(steps[0]).toMatchObject({ type: 'Equation', parameters: { variableName: 'Equation2' } });
    expect(steps[0].id).not.toBe(first.id);
    expect(steps[1]).toEqual(first);
  });

  it('does not retarget a Before chooser when its row disappears, and keeps Peak Table unique', async () => {
    const user = userEvent.setup();
    const first = newProcessingStep('Smooth', []);
    const peak = newProcessingStep('PeakTable', [first]);
    const props = { methodType: 'Scan', chain: 'preProcessChain' as const, label: 'Processing', onChange: vi.fn(), fieldErrors: {} };
    const view = render(<ProcessingChainSection {...props} value={{ preProcessChain: [first, peak], postProcessChain: [] }} />);
    await user.click(screen.getByRole('button', { name: 'Actions for Smooth' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Insert step before…' }));
    expect(await screen.findByRole('menuitem', { name: /^Peak Table/ })).toHaveAttribute('aria-disabled', 'true');
    view.rerender(<ProcessingChainSection {...props} value={{ preProcessChain: [peak], postProcessChain: [] }} />);
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
    expect(props.onChange).not.toHaveBeenCalled();
  });

  it('disables insertion when the chain is full', async () => {
    const user = userEvent.setup();
    const steps = Array.from({ length: maxStepsPerChain }, () => newProcessingStep('Equation', []));
    const onChange = vi.fn();
    render(<ProcessingChainSection methodType="WavelengthQuant" chain="postProcessChain" label="Processing"
      value={{ preProcessChain: [], postProcessChain: steps }} onChange={onChange} fieldErrors={{}} />);
    const list = screen.getByRole('listbox', { name: 'Processing pipeline steps' });
    await user.click(within(list).getAllByRole('button', { name: 'Actions for Equation' })[0]);
    expect(await screen.findByRole('menuitem', { name: 'Insert Equation before' })).toHaveAttribute('aria-disabled', 'true');
    expect(onChange).not.toHaveBeenCalled();
  });

  it('requires confirmation and does not silently remove dependent references', async () => {
    const user = userEvent.setup();
    const source = newProcessingStep('Smooth', []);
    const dependant = { ...newProcessingStep('Equation', []), dependsOn: [source.id] };
    const onChange = vi.fn();
    function Editor() {
      const [value, setValue] = useState<ProcessingConfiguration>({
        preProcessChain: [source, dependant], postProcessChain: [],
      });
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={value} onChange={(next) => { setValue(next); onChange(next); }} fieldErrors={{}} />;
    }
    render(<Editor />);
    const requestRemoval = async () => {
      await user.click(await screen.findByRole('button', { name: 'Actions for Smooth' }));
      await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
      return within(await screen.findByRole('dialog', { name: 'Delete referenced step?' }));
    };
    await user.click((await requestRemoval()).getByRole('button', { name: 'Cancel' }));
    expect(onChange).not.toHaveBeenCalled();
    await user.click((await requestRemoval()).getByRole('button', { name: 'Delete step' }));
    expect(onChange).toHaveBeenCalledWith({ preProcessChain: [dependant], postProcessChain: [] });
    expect(screen.getByText(`Unavailable reference: ${source.id}`)).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: 'Remove' }));
    expect(onChange).toHaveBeenLastCalledWith({
      preProcessChain: [{ ...dependant, dependsOn: [] }], postProcessChain: [],
    });
  });

  it('distinguishes identical upstream names by their positions and preserves the selected ID', async () => {
    const user = userEvent.setup();
    const first = newProcessingStep('Smooth', []);
    const second = newProcessingStep('Smooth', [first]);
    const receiver = newProcessingStep('Equation', [first, second]);
    const onChange = vi.fn();
    function Editor() {
      const [chain, setChain] = useState<'preProcessChain' | 'postProcessChain'>('postProcessChain');
      const [value, setValue] = useState<ProcessingConfiguration>({
        preProcessChain: [first, second], postProcessChain: [receiver],
      });
      return <>
        <button onClick={() => setChain('preProcessChain')}>Open pre chain</button>
        <button onClick={() => setChain('postProcessChain')}>Open post chain</button>
        <ProcessingChainSection key={chain} methodType="TimeDrive" chain={chain}
          label={chain === 'preProcessChain' ? 'Processing' : 'Post-Processing'}
          value={value} onChange={(next) => { setValue(next); onChange(next); }} fieldErrors={{}} />
      </>;
    }
    render(<Editor />);
    await user.click(screen.getByRole('button', { name: /References to earlier steps/ }));
    await user.click(screen.getByRole('checkbox', { name: 'Smooth · Processing #2' }));
    expect(screen.getByRole('checkbox', { name: 'Smooth · Processing #1' })).not.toBeChecked();
    expect(onChange.mock.lastCall?.[0].postProcessChain[0].dependsOn).toEqual([second.id]);

    await user.click(screen.getByRole('button', { name: 'Open pre chain' }));
    const secondRow = within(screen.getByRole('listbox', { name: 'Processing pipeline steps' })).getAllByRole('option')[1];
    await user.click(within(secondRow).getByRole('button', { name: 'Actions for Smooth' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Move up' }));
    expect(onChange.mock.lastCall?.[0].preProcessChain.map(({ id }: { id: string }) => id)).toEqual([second.id, first.id]);

    await user.click(screen.getByRole('button', { name: 'Open post chain' }));
    await user.click(screen.getByRole('button', { name: /References to earlier steps/ }));
    expect(screen.getByRole('checkbox', { name: 'Smooth · Processing #1' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Smooth · Processing #2' })).not.toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Open pre chain' }));
    const moved = within(screen.getByRole('listbox', { name: 'Processing pipeline steps' })).getAllByRole('option')[0];
    await user.click(within(moved).getByRole('checkbox', { name: 'Enable Smooth' }));
    await user.click(screen.getByRole('button', { name: 'Open post chain' }));
    expect(screen.getByText('Unavailable reference: Smooth · Processing #1 (disabled)')).toBeInTheDocument();
    expect(onChange.mock.lastCall?.[0].postProcessChain[0].dependsOn).toEqual([second.id]);
  });
});


describe('versioned Peak Table thresholds', () => {
  it('adds both defaults in one explicit Scan edit and preserves the raw dormant threshold', async () => {
    const user = userEvent.setup();
    const created = newProcessingStep('PeakTable', [], undefined, [380, 780]);
    const peak = { ...created, parameters: { ...created.parameters, threshold: '1.2300e-1' } };
    const onChange = vi.fn<(value: ProcessingConfiguration) => void>();
    function View() {
      const [value, setValue] = useState<ProcessingConfiguration>({ preProcessChain: [peak], postProcessChain: [] });
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        scanPeakThresholdPairVersion={1} value={value} onChange={next => { setValue(next); onChange(next); }} fieldErrors={{}} />;
    }
    render(<View />);
    expect(screen.getByRole('textbox', { name: 'Peak threshold' })).toHaveValue('1.2300e-1');
    expect(onChange).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Use separate A and %T thresholds' }));
    expect(onChange).toHaveBeenCalledExactlyOnceWith({
      preProcessChain: [{ ...peak, parameters: { ...peak.parameters, thresholdA: '0.1', thresholdT: '1' } }], postProcessChain: [],
    });
    expect(screen.getByRole('textbox', { name: 'Peak threshold (A)' })).toHaveValue('0.1');
    const t = screen.getByRole('textbox', { name: 'Peak threshold (%T)' });
    expect(t).toHaveValue('1');
    expect(screen.getByRole('textbox', { name: 'Legacy threshold (unused)' })).toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: 'Use separate A and %T thresholds' })).not.toBeInTheDocument();
    await user.clear(t);
    await user.type(t, '1e-');
    expect(t).toHaveValue('1e-');
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].parameters).toMatchObject({
      threshold: '1.2300e-1', thresholdA: '0.1', thresholdT: '1e-',
    });
  });

  it('does not opt in without Scan capability and keeps an existing partial pair read-only and locatable', async () => {
    const user = userEvent.setup();
    const peak = newProcessingStep('PeakTable', [], undefined, [380, 780]);
    const onChange = vi.fn();
    const value = { preProcessChain: [peak], postProcessChain: [] };
    const props = { chain: 'preProcessChain' as const, label: 'Processing', value, onChange, fieldErrors: {} };
    const view = render(<ProcessingChainSection {...props} methodType="TimeDrive" scanPeakThresholdPairVersion={1} />);
    expect(screen.queryByRole('button', { name: 'Use separate A and %T thresholds' })).not.toBeInTheDocument();
    view.rerender(<ProcessingChainSection {...props} methodType="Scan" />);
    expect(screen.queryByRole('button', { name: 'Use separate A and %T thresholds' })).not.toBeInTheDocument();
    const path = 'configuration.processing.preProcessChain[0].parameters.thresholdT';
    const partial = { ...value, preProcessChain: [{ ...peak, parameters: { ...peak.parameters, thresholdA: '0.1200' } }] };
    const locate = { path, target: { kind: 'step' as const, id: peak.id, field: 'parameters.thresholdT' } };
    view.rerender(<ProcessingChainSection {...props} methodType="Scan" value={partial}
      fieldErrors={{ [path]: 'A transmittance threshold is required.' }} locate={locate} />);
    const a = screen.getByRole('textbox', { name: 'Peak threshold (A)' });
    const t = screen.getByRole('textbox', { name: 'Peak threshold (%T)' });
    expect(a).toHaveValue('0.1200');
    expect(t).toHaveValue('');
    expect(t).toHaveFocus();
    expect(t).toHaveAccessibleDescription('A transmittance threshold is required.');
    expect(a).toHaveAttribute('readonly');
    expect(t).toHaveAttribute('readonly');
    await user.type(t, '2');
    expect(t).toHaveValue('');
    expect(onChange).not.toHaveBeenCalled();
  });
});

describe('synced processing and equation UI behaviors', () => {
  it('groups Add Step menu, marks duplicate Peak Table Max 1, and shows Add first step when empty', async () => {
    const user = userEvent.setup();
    const peak = newProcessingStep('PeakTable', []);
    const { rerender } = render(
      <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={{ preProcessChain: [], postProcessChain: [] }} onChange={vi.fn()} fieldErrors={{}} />,
    );
    await user.click(screen.getByRole('button', { name: 'Add first step' }));
    expect(await screen.findByText('Spectral Transforms')).toBeVisible();
    expect(screen.getByText('Extraction & Calculation')).toBeVisible();
    await user.keyboard('{Escape}');

    rerender(
      <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={{ preProcessChain: [peak], postProcessChain: [] }} onChange={vi.fn()} fieldErrors={{}} />,
    );
    await user.click(screen.getByRole('button', { name: 'Add Step' }));
    expect(await screen.findByRole('menuitem', { name: /Peak Table.*Max 1/ })).toHaveAttribute('aria-disabled', 'true');
  });

  it('supports keyboard navigation, per-step issue dot, upstream units, and 7-segment Smooth/Derivative widths', async () => {
    const user = userEvent.setup();
    const smooth = newProcessingStep('Smooth', []);
    const derivative = newProcessingStep('Derivative', [smooth]);
    const onChange = vi.fn<(val: ProcessingConfiguration) => void>();
    render(
      <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={{ preProcessChain: [smooth, derivative], postProcessChain: [] }}
        scanOrdinate="A"
        fieldErrors={{ 'configuration.processing.preProcessChain[0].parameters.smoothType': 'Bad algorithm' }}
        onChange={onChange} />,
    );
    expect(screen.getByLabelText('1 issue')).toBeVisible();
    expect(screen.getByText('nm · A')).toBeVisible();

    const widthButtons = within(screen.getByRole('group', { name: 'Window width (pts)' })).getAllByRole('button');
    expect(widthButtons).toHaveLength(7);
    await user.click(screen.getByRole('button', { name: '25' }));
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].parameters.width).toBe('25');

    const firstOpt = screen.getByRole('option', { name: /^1\. Smooth/ });
    firstOpt.focus();
    await user.keyboard('{ArrowDown}');
    expect(screen.getByRole('option', { name: /^2\. Derivative/ })).toHaveFocus();
    expect(screen.getByRole('option', { name: /^2\. Derivative/ })).toHaveAttribute('aria-selected', 'true');
    expect(within(screen.getByRole('group', { name: 'Derivative order' })).getAllByRole('button')).toHaveLength(4);
    expect(within(screen.getByRole('group', { name: 'Window width (pts)' })).getAllByRole('button')).toHaveLength(7);
  });

  it('toggles Peak Table All Peaks/Top X, preserves refinePosition checkbox polarity, and disables incompatible ConvertY targets', async () => {
    const user = userEvent.setup();
    const peak = newProcessingStep('PeakTable', [], undefined, [200, 400]);
    const convertY = newProcessingStep('ConvertY', [peak]);
    const onChange = vi.fn<(val: ProcessingConfiguration) => void>();
    function View() {
      const [value, setValue] = useState<ProcessingConfiguration>({ preProcessChain: [peak, convertY], postProcessChain: [] });
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        scanOrdinate="A" value={value} onChange={(next) => { setValue(next); onChange(next); }} fieldErrors={{}} />;
    }
    render(<View />);
    const refine = screen.getByRole('checkbox', { name: 'Estimate between grid points' });
    expect(refine).toBeChecked();
    await user.click(refine);
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].parameters.refinePosition).toBe('false');

    await user.click(screen.getByRole('button', { name: 'Top X' }));
    expect(screen.getByRole('textbox', { name: 'Top results' })).toHaveValue('10');
    await user.click(screen.getByRole('button', { name: 'All Peaks' }));
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].parameters).not.toHaveProperty('topCount');

    await user.click(screen.getByRole('option', { name: /^2\. Convert Y/ }));
    await user.click(screen.getByRole('combobox', { name: 'Y unit' }));
    expect(screen.getByRole('option', { name: 'Absorbance (A)' })).not.toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('option', { name: 'Transmittance (%T)' })).not.toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('option', { name: 'Kubelka-Munk (K-M)' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('option', { name: 'Reflectance (%R)' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('option', { name: 'log(1/R)' })).toHaveAttribute('aria-disabled', 'true');
  });

  it('supports 3-tab Equation editing (Formula | Column | Conditional) and confirms deleting referenced Equations', async () => {
    const user = userEvent.setup();
    const eq1 = { ...newProcessingStep('Equation', []), equation: { kind: 'Formula', text: '1', operands: [] } };
    const eq2 = { ...newProcessingStep('Equation', [eq1]), equation: { kind: 'Formula', text: '[Equation1] * 2', operands: [] } };
    const onChange = vi.fn<(val: ProcessingConfiguration) => void>();
    function View() {
      const [value, setValue] = useState<ProcessingConfiguration>({ preProcessChain: [eq1, eq2], postProcessChain: [] });
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={value} onChange={(next) => { setValue(next); onChange(next); }} fieldErrors={{}} />;
    }
    render(<View />);
    await user.click(screen.getByRole('tab', { name: 'Column' }));
    const colName = screen.getByRole('textbox', { name: /Column name/ });
    await user.clear(colName);
    await user.type(colName, 'Purity');
    await user.click(screen.getByRole('button', { name: 'Set text color Blue' }));
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].equation?.equationResult).toMatchObject({
      columnName: 'Purity', color: 'blue',
    });

    await user.click(screen.getByRole('tab', { name: 'Conditional' }));
    await user.click(screen.getByRole('combobox', { name: 'Operator' }));
    await user.click(screen.getByRole('option', { name: 'Between' }));
    expect(screen.getByRole('combobox', { name: 'Value 2' })).toBeVisible();

    await user.click(within(screen.getByRole('option', { name: /^1\. Equation/ })).getByRole('button', { name: /Actions for/ }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    expect(await screen.findByRole('dialog', { name: 'Delete referenced step?' })).toBeVisible();
  });

  it('supports unary Arithmetic operators (hiding operand/constant) and restores binary defaults', async () => {
    const user = userEvent.setup();
    const arith = newProcessingStep('Arithmetic', []);
    const onChange = vi.fn<(val: ProcessingConfiguration) => void>();
    function View() {
      const [value, setValue] = useState<ProcessingConfiguration>({ preProcessChain: [arith], postProcessChain: [] });
      return <ProcessingChainSection methodType="Scan" chain="preProcessChain" label="Processing"
        value={value} onChange={(next) => { setValue(next); onChange(next); }} fieldErrors={{}} />;
    }
    render(<View />);
    expect(screen.getByRole('group', { name: 'Operand source' })).toBeVisible();
    expect(screen.getByRole('textbox', { name: 'Constant' })).toBeVisible();

    await user.click(screen.getByRole('combobox', { name: 'Operator' }));
    await user.click(screen.getByRole('option', { name: '√x (Square Root)' }));
    expect(screen.queryByRole('group', { name: 'Operand source' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Constant' })).not.toBeInTheDocument();
    expect(screen.getByRole('option', { name: /^1\. Arithmetic/ })).toHaveTextContent('sqrt(Sample)');
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].parameters).toEqual({ operator: 'sqrt' });

    await user.click(screen.getByRole('combobox', { name: 'Operator' }));
    await user.click(screen.getByRole('option', { name: '+ (Add)' }));
    expect(screen.getByRole('group', { name: 'Operand source' })).toBeVisible();
    expect(screen.getByRole('textbox', { name: 'Constant' })).toHaveValue('0.1');
    expect(onChange.mock.lastCall?.[0].preProcessChain[0].parameters).toEqual({
      operator: '+', operand: 'Constant', value: '0.1',
    });
  });
});
