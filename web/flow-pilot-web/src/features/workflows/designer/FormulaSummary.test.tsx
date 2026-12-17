import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { FormulaSummary } from './FormulaSummary';

const longName = '校正后样品的吸光度_非常长的字段名称_峰值';
const formula = {
  spectrumName: 'RawScan',
  numericVariables: [{ name: 'Scale', type: 'number' }, { name: 'Offset', type: 'number', unit: 'nm' }],
  steps: [
    { name: 'Baseline', expression: 'YVal(420)', registerResult: false },
    ...[longName, 'Ratio', 'Peak'].map(name => ({ name, expression: '[Baseline]', unit: 'Abs', registerResult: true })),
  ],
};
const spectrum = { source: '扫描 A', start: 780, end: 380, interval: 1, unit: 'Abs' };
const revision = '0123456789abcdef'.repeat(4);

describe('FormulaSummary', () => {
  it('previews only two entries per group and keeps the complete names, units and details available', () => {
    render(<FormulaSummary compact formula={formula} spectrum={spectrum} />);
    const inputs = within(screen.getByRole('group', { name: '输入' }));
    const results = within(screen.getByRole('group', { name: '登记结果' }));
    expect(inputs.getByText('RawScan')).toBeVisible();
    expect(inputs.getByText('光谱（Abs）')).toBeVisible();
    expect(inputs.queryByText('Offset')).toBeNull();
    expect(results.getByTitle(longName)).toHaveTextContent(longName);
    expect(results.queryByText('Peak')).toBeNull();
    expect(screen.queryByText('Baseline')).toBeNull();
    expect(screen.queryByText('YVal(420)')).toBeNull();
    fireEvent.click(inputs.getByRole('button', { name: '另有 1 项' }));
    expect(inputs.getByText('数值（nm）')).toBeVisible();
    expect(results.queryByText('Peak')).toBeNull();
    fireEvent.click(results.getByRole('button', { name: '另有 1 项' }));
    expect(results.getByText('Peak')).toBeVisible();
    fireEvent.click(results.getByRole('button', { name: '收起' }));
    expect(results.queryByText('Peak')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: '处理详情' }));
    for (const text of ['扫描 A', '780 → 380 nm · 间隔 1 nm', '420', 'Baseline', '未冻结']) {
      expect(screen.getByText(text)).toBeVisible();
    }
  });

  it('unwraps full field names and units with the details control when a group has only one row', () => {
    const longUnit = 'very_long_calibrated_absorbance_unit';
    render(<FormulaSummary compact formula={{ numericVariables: [], steps: [{
      name: longName, expression: '1', unit: longUnit, registerResult: true,
    }] }} />);
    const results = within(screen.getByRole('group', { name: '登记结果' }));
    expect(results.getByTitle(longName)).toHaveStyle({ whiteSpace: 'nowrap' });
    expect(results.getByTitle(`数值（${longUnit}）`)).toHaveStyle({ whiteSpace: 'nowrap' });
    expect(results.queryByRole('button')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: '处理详情' }));
    expect(results.getByText(longName)).not.toHaveStyle({ whiteSpace: 'nowrap' });
    expect(results.getByText(`数值（${longUnit}）`)).not.toHaveStyle({ whiteSpace: 'nowrap' });
    expect(results.queryByTitle(longName)).toBeNull();
  });

  it('does not invent results, a source, or a validation outcome for an empty formula', () => {
    render(<FormulaSummary formula={{ numericVariables: [], steps: [] }} />);
    expect(screen.getByText(/未校验/)).toBeVisible();
    expect(screen.getByText(/未绑定/)).toBeVisible();
    expect(screen.getByText('无登记结果')).toBeVisible();
  });

  it('copies the entire revision and falls back to selectable text if clipboard access is denied', async () => {
    const writeText = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('Denied'));
    const original = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });
    try {
      render(<FormulaSummary formula={formula} revision={revision} diagnosticCount={0} />);
      expect(screen.getByText(/0 项诊断/)).toBeVisible();
      fireEvent.click(screen.getByRole('button', { name: '处理详情' }));
      expect(screen.getByTitle(revision)).not.toHaveTextContent(revision);
      const copy = screen.getByRole('button', { name: '复制完整 FormulaRevision' });
      fireEvent.click(copy);
      expect(await screen.findByText('已复制')).toBeVisible();
      expect(writeText).toHaveBeenCalledWith(revision);
      fireEvent.click(copy);
      expect(await screen.findByText('复制失败，请手动复制')).toBeVisible();
      expect(screen.getByText(revision)).toBeVisible();
    } finally {
      if (original) Object.defineProperty(navigator, 'clipboard', original);
      else Reflect.deleteProperty(navigator, 'clipboard');
    }
  });
});
