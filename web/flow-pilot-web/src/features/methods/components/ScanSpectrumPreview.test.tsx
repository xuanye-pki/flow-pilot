import { createTheme, ThemeProvider } from '@mui/material/styles';
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { colors } from '../../../shared/tokens/designTokens';
import { buildScanChartOption, ScanSpectrumPreview } from './ScanSpectrumPreview';

describe('buildScanChartOption', () => {
  it('builds light-theme acquisition option with teal series and dashed amber lamp switch markLine', () => {
    const option = buildScanChartOption({
      startWavelengthNm: 600,
      endWavelengthNm: 200,
      measurementMode: 'Absorbance',
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
      themeMode: 'light',
    });

    expect(option.animation).toBe(false);
    expect(option.xAxis).toMatchObject({ min: 200, max: 600, name: 'Wavelength (nm)' });
    expect(option.yAxis).toMatchObject({ name: 'Absorbance (A)' });
    expect(option.grid).toEqual({ left: 62, right: 16, top: 38, bottom: 40 });

    const rawSeries = (option.series as Array<Record<string, unknown>>)[0]!;
    const series = (option.series as Array<Record<string, unknown>>)[1]!;
    expect(rawSeries.name).toBe('Raw Spectrum');
    expect(series.name).toBe('Reference Spectrum');
    expect(series.lineStyle).toMatchObject({ color: colors.series.teal });
    const markLine = series.markLine as { data: Array<{ xAxis: number; lineStyle: { color: string; type: string }; label: { formatter: string } }> };
    expect(markLine.data).toHaveLength(1);
    expect(markLine.data[0]?.xAxis).toBe(340);
    expect(markLine.data[0]?.lineStyle).toMatchObject({ color: colors.series.amber, type: 'dashed' });
    expect(markLine.data[0]?.label.formatter).toBe('Switch 340 nm');
  });

  it('uses dark-theme series colors and omits markLine when only one lamp is enabled', () => {
    const option = buildScanChartOption({
      startWavelengthNm: 200,
      endWavelengthNm: 800,
      measurementMode: 'PercentTransmittance',
      uvLampEnabled: true,
      visibleLampEnabled: false,
      lampSwitchWavelengthNm: 340,
      themeMode: 'dark',
    });

    expect(option.yAxis).toMatchObject({ name: 'Transmittance (%T)' });
    const series = (option.series as Array<Record<string, unknown>>)[1]!;
    expect(series.lineStyle).toMatchObject({ color: colors.series.tealDark });
    expect(series.markLine).toBeUndefined();
  });

  it('omits markLine when lamp switch wavelength lies outside scan span', () => {
    const option = buildScanChartOption({
      startWavelengthNm: 400,
      endWavelengthNm: 700,
      measurementMode: 'Absorbance',
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
      themeMode: 'light',
    });

    const series = (option.series as Array<Record<string, unknown>>)[1]!;
    expect(series.markLine).toBeUndefined();
  });

  it('returns empty series when range is invalid', () => {
    const option = buildScanChartOption({
      startWavelengthNm: 400,
      endWavelengthNm: 400,
      measurementMode: 'Absorbance',
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
      themeMode: 'light',
    });

    expect(option.series).toEqual([]);
  });
});

describe('ScanSpectrumPreview', () => {
  it('displays Synthetic preview badge and summary details when preview is valid', () => {
    render(
      <ThemeProvider theme={createTheme({ palette: { mode: 'light' } })}>
        <ScanSpectrumPreview
          preview={{
            startWavelengthNm: 600,
            endWavelengthNm: 200,
            pointsPerScan: 401,
            scanSeconds: 50,
            totalSeconds: 100,
            totalIsLowerBound: false,
            lampSwitchWavelengthNm: 340,
          }}
          measurementMode="Absorbance"
          slitBandwidthNm={2}
          intervalInput="1"
          startWavelengthInput="600"
          endWavelengthInput="200"
          uvLampEnabled
          visibleLampEnabled
          multiple
        />
      </ThemeProvider>,
    );

    expect(screen.getByText('Scan Range & Lamp Switch')).toBeInTheDocument();
    expect(screen.getByText('Synthetic preview')).toBeInTheDocument();
    expect(screen.getByText('600 – 200 nm')).toBeInTheDocument();
    expect(screen.getByText('2 nm / 1 nm')).toBeInTheDocument();
    expect(screen.getByText('Absorbance')).toBeInTheDocument();
  });

  it('shows paused warning alert when preview is null', () => {
    render(
      <ThemeProvider theme={createTheme({ palette: { mode: 'light' } })}>
        <ScanSpectrumPreview
          preview={null}
          measurementMode="Absorbance"
          slitBandwidthNm={2}
          intervalInput="1"
          startWavelengthInput="600"
          endWavelengthInput="600"
          uvLampEnabled
          visibleLampEnabled
          multiple={false}
        />
      </ThemeProvider>,
    );

    expect(screen.getByRole('alert')).toHaveTextContent('Preview paused. Check acquisition parameters.');
    expect(screen.queryByText('Synthetic preview')).not.toBeInTheDocument();
  });
});
