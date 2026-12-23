import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { FormulaSummary } from './FormulaSummary';

const longName = 'CorrectedSampleAbsorbance_VeryLongFieldName_Peak';
const formula = {
  spectrumName: 'RawScan',
  numericVariables: [{ name: 'Scale', type: 'number' }, { name: 'Offset', type: 'number', unit: 'nm' }],
  steps: [
    { name: 'Baseline', expression: 'YVal(420)', registerResult: false },
    ...[longName, 'Ratio', 'Peak'].map(name => ({ name, expression: '[Baseline]', unit: 'Abs', registerResult: true })),
  ],
};
const spectrum = { source: 'Scan A', start: 780, end: 380, interval: 1, unit: 'Abs' };
const revision = '0123456789abcdef'.repeat(4);

describe('FormulaSummary', () => {
  it('previews only two entries per group and keeps the complete names, units and details available', () => {
    render(<FormulaSummary compact formula={formula} spectrum={spectrum} />);
    const inputs = within(screen.getByRole('group', { name: 'Inputs' }));
    const results = within(screen.getByRole('group', { name: 'Registered results' }));
    expect(inputs.getByText('RawScan')).toBeVisible();
    expect(inputs.getByText('Spectrum (Abs)')).toBeVisible();
    expect(inputs.queryByText('Offset')).toBeNull();
    expect(results.getByTitle(longName)).toHaveTextContent(longName);
    expect(results.queryByText('Peak')).toBeNull();
    expect(screen.queryByText('Baseline')).toBeNull();
    expect(screen.queryByText('YVal(420)')).toBeNull();
    fireEvent.click(inputs.getByRole('button', { name: '1 more' }));
    expect(inputs.getByText('Number (nm)')).toBeVisible();
    expect(results.queryByText('Peak')).toBeNull();
    fireEvent.click(results.getByRole('button', { name: '1 more' }));
    expect(results.getByText('Peak')).toBeVisible();
    fireEvent.click(results.getByRole('button', { name: 'Collapse' }));
    expect(results.queryByText('Peak')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Processing details' }));
    for (const text of ['Scan A', '780 → 380 nm · interval 1 nm', '420', 'Baseline', 'Not frozen']) {
      expect(screen.getByText(text)).toBeVisible();
    }
  });

  it('unwraps full field names and units with the details control when a group has only one row', () => {
    const longUnit = 'very_long_calibrated_absorbance_unit';
    render(<FormulaSummary compact formula={{ numericVariables: [], steps: [{
      name: longName, expression: '1', unit: longUnit, registerResult: true,
    }] }} />);
    const results = within(screen.getByRole('group', { name: 'Registered results' }));
    expect(results.getByTitle(longName)).toHaveStyle({ whiteSpace: 'nowrap' });
    expect(results.getByTitle(`Number (${longUnit})`)).toHaveStyle({ whiteSpace: 'nowrap' });
    expect(results.queryByRole('button')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Processing details' }));
    expect(results.getByText(longName)).not.toHaveStyle({ whiteSpace: 'nowrap' });
    expect(results.getByText(`Number (${longUnit})`)).not.toHaveStyle({ whiteSpace: 'nowrap' });
    expect(results.queryByTitle(longName)).toBeNull();
  });

  it('does not invent results, a source, or a validation outcome for an empty formula', () => {
    render(<FormulaSummary formula={{ numericVariables: [], steps: [] }} />);
    expect(screen.getByText(/Unvalidated/)).toBeVisible();
    expect(screen.getByText(/Unbound/)).toBeVisible();
    expect(screen.getByText('No registered results')).toBeVisible();
  });

  it('copies the entire revision and falls back to selectable text if clipboard access is denied', async () => {
    const writeText = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('Denied'));
    const original = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });
    try {
      render(<FormulaSummary formula={formula} revision={revision} diagnosticCount={0} />);
      expect(screen.getByText(/0 diagnostic\(s\)/)).toBeVisible();
      fireEvent.click(screen.getByRole('button', { name: 'Processing details' }));
      expect(screen.getByTitle(revision)).not.toHaveTextContent(revision);
      const copy = screen.getByRole('button', { name: 'Copy full FormulaRevision' });
      fireEvent.click(copy);
      expect(await screen.findByText('Copied')).toBeVisible();
      expect(writeText).toHaveBeenCalledWith(revision);
      fireEvent.click(copy);
      expect(await screen.findByText('Copy failed; copy manually')).toBeVisible();
      expect(screen.getByText(revision)).toBeVisible();
    } finally {
      if (original) Object.defineProperty(navigator, 'clipboard', original);
      else Reflect.deleteProperty(navigator, 'clipboard');
    }
  });
});
