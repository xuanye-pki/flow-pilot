import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { colors } from '../../shared/tokens/designTokens';
import {
  buildSpectrumPlotOption,
  formatSpectrumTooltip,
  formatSpectrumYAxisLabel,
  SpectrumPlot,
} from './SpectrumPlot';

describe('SpectrumPlot unit formatting and Y-axis display', () => {
  it('formats Y-axis titles dynamically for Absorbance, PercentTransmittance, and custom units', () => {
    expect(formatSpectrumYAxisLabel('A')).toBe('Absorbance (A)');
    expect(formatSpectrumYAxisLabel('%T')).toBe('Transmittance (%T)');
    expect(formatSpectrumYAxisLabel('counts')).toBe('Signal (counts)');
    expect(formatSpectrumYAxisLabel('')).toBe('Signal');
  });

  it('builds ECharts option with dynamic Y-axis name and unit-aware tooltip formatter', () => {
    const transOption = buildSpectrumPlotOption({
      color: colors.light,
      dataColor: colors.series.teal,
      series: [[500, 56.23], [498, 42.1]],
      xUnit: 'nm',
      yUnit: '%T',
      zoomStart: 0,
      zoomEnd: 100,
    });
    expect(transOption.yAxis.name).toBe('Transmittance (%T)');
    expect(transOption.xAxis.name).toBe('Wavelength (nm)');

    const tooltipHtml = formatSpectrumTooltip([{ value: [500, 56.234] }], 'nm', '%T');
    expect(tooltipHtml).toContain('500 nm');
    expect(tooltipHtml).toContain('Transmittance');
    expect(tooltipHtml).toContain('56.234 %T');

    const absOption = buildSpectrumPlotOption({
      color: colors.light,
      dataColor: colors.series.teal,
      series: [[500, 0.25]],
      xUnit: 'nm',
      yUnit: 'A',
      zoomStart: 0,
      zoomEnd: 100,
    });
    expect(absOption.yAxis.name).toBe('Absorbance (A)');
    expect(formatSpectrumTooltip([{ value: [500, 0.25] }], 'nm', 'A')).toContain('0.25 A');
  });

  it('reflects yUnit in accessible plot description and metadata for %T and A', () => {
    const { rerender } = render(
      <SpectrumPlot
        points={[{ wavelengthNm: 500, signalValue: 50 }]}
        xUnit="nm"
        yUnit="%T"
      />,
    );
    const pctTPlot = screen.getByRole('img', { name: 'Spectrum plot, 1 data points' });
    expect(pctTPlot).toHaveAttribute('aria-description', 'Y-axis Transmittance (%T)');
    expect(pctTPlot).toHaveAttribute('data-y-unit', '%T');

    rerender(
      <SpectrumPlot
        points={[{ wavelengthNm: 500, signalValue: 0.3 }]}
        xUnit="nm"
        yUnit="A"
      />,
    );
    const absPlot = screen.getByRole('img', { name: 'Spectrum plot, 1 data points' });
    expect(absPlot).toHaveAttribute('aria-description', 'Y-axis Absorbance (A)');
    expect(absPlot).toHaveAttribute('data-y-unit', 'A');
  });
});
