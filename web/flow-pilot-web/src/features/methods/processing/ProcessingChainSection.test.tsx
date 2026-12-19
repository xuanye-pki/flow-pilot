import { useState } from 'react';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ProcessingChainSection } from './ProcessingChainSection';
import {
  allowedStepTypes, downstreamSteps, newProcessingStep, processingSections,
  type ProcessingConfiguration,
} from './processingChains';

describe('processing configuration', () => {
  it.each([
    ['Scan', ['Processing'], ['preProcessChain']],
    ['ScanningQuant', ['Pre-Processing', 'Post-Processing'], ['preProcessChain', 'postProcessChain']],
    ['WavelengthProgram', ['Processing'], ['preProcessChain']],
    ['WavelengthQuant', ['Processing'], ['postProcessChain']],
    ['TimeDrive', ['Processing', 'Post-Processing'], ['preProcessChain', 'postProcessChain']],
    ['ThermalDenaturation', ['Processing'], ['preProcessChain']],
  ])('places chains for %s as in the pinned Spectrum UV', (type, labels, chains) => {
    expect(processingSections(type).map(({ label }) => label)).toEqual(labels);
    expect(processingSections(type).map(({ key }) => key)).toEqual(chains);
  });

  it('uses method- and chain-specific step choices without expanding support', () => {
    expect(allowedStepTypes('Scan', 'preProcessChain')).toHaveLength(10);
    expect(allowedStepTypes('Scan', 'postProcessChain')).toEqual([]);
    expect(allowedStepTypes('ScanningQuant', 'preProcessChain')).toEqual([
      'Equation', 'Arithmetic', 'ConvertY', 'Derivative', 'Difference', 'Normalize', 'Smooth',
    ]);
    expect(allowedStepTypes('ScanningQuant', 'postProcessChain')).toEqual(['Equation']);
    expect(allowedStepTypes('WavelengthQuant', 'preProcessChain')).toEqual([]);
    expect(allowedStepTypes('WavelengthQuant', 'postProcessChain')).toEqual(['Equation']);
    expect(allowedStepTypes('WavelengthProgram', 'preProcessChain')).toEqual(['Equation']);
    expect(allowedStepTypes('TimeDrive', 'preProcessChain')).not.toContain('Difference');
    expect(allowedStepTypes('ThermalDenaturation', 'preProcessChain')).not.toContain('ConvertX');
  });

  it('copies only the step with a new ID and keeps downstream IDs, even when order is invalid', () => {
    const source = newProcessingStep('Smooth', []);
    const dependant = { ...newProcessingStep('Equation', []), dependsOn: [source.id] };
    const another = { ...newProcessingStep('Equation', [dependant]), dependsOn: [dependant.id] };
    const duplicate = newProcessingStep('Equation', [dependant, another], dependant);
    expect(duplicate.id).not.toBe(dependant.id);
    expect(duplicate.dependsOn).toEqual([source.id]);
    expect(duplicate.parameters.variableName).toBe('Equation3');
    expect(downstreamSteps([another, dependant, source, duplicate], source.id).map(({ id }) => id))
      .toEqual([another.id, dependant.id, duplicate.id]);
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
    expect(screen.getByRole('textbox', { name: 'Step name' })).toHaveValue('');
    expect(screen.getByRole('textbox', { name: 'Step name' })).toHaveFocus();
    view.rerender(<ProcessingChainSection {...props}
      locate={{ path: 'configuration.processing.preProcessChain[1].parameters', target: { kind: 'step', id: bad.id, field: 'parameters' } }} />);
    expect(screen.getByLabelText('Step Parameters')).toHaveFocus();
    view.rerender(<ProcessingChainSection {...props}
      locate={{ path: 'configuration.processing.preProcessChain[1].parameters.width', target: { kind: 'step', id: bad.id, field: 'parameters.width' } }} />);
    const width = screen.getByRole('combobox', { name: 'Window width (pts)' });
    expect(width).toHaveTextContent('8 (unsupported)');
    expect(width).toHaveFocus();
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
    await user.click(screen.getByRole('checkbox', { name: 'Smooth · Processing #2' }));
    expect(screen.getByRole('checkbox', { name: 'Smooth · Processing #1' })).not.toBeChecked();
    expect(onChange.mock.lastCall?.[0].postProcessChain[0].dependsOn).toEqual([second.id]);

    await user.click(screen.getByRole('button', { name: 'Open pre chain' }));
    const secondRow = within(screen.getByRole('list', { name: 'Processing pipeline steps' })).getAllByRole('listitem')[1];
    await user.click(within(secondRow).getByRole('button', { name: 'Actions for Smooth' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Move up' }));
    expect(onChange.mock.lastCall?.[0].preProcessChain.map(({ id }: { id: string }) => id)).toEqual([second.id, first.id]);

    await user.click(screen.getByRole('button', { name: 'Open post chain' }));
    expect(screen.getByRole('checkbox', { name: 'Smooth · Processing #1' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Smooth · Processing #2' })).not.toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Open pre chain' }));
    const moved = within(screen.getByRole('list', { name: 'Processing pipeline steps' })).getAllByRole('listitem')[0];
    await user.click(within(moved).getByRole('checkbox', { name: 'Enable Smooth' }));
    await user.click(screen.getByRole('button', { name: 'Open post chain' }));
    expect(screen.getByText('Unavailable reference: Smooth · Processing #1 (disabled)')).toBeInTheDocument();
    expect(onChange.mock.lastCall?.[0].postProcessChain[0].dependsOn).toEqual([second.id]);
  });
});
