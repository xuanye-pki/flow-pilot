import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { SpectrumChart } from './SpectrumChart';

describe('SpectrumChart', () => {
  it('renders exact discrete wavelength coordinates without fabricating or resampling points', () => {
    const discretePoints = [
      { wavelengthNm: 599.94, signalValue: 0.1125 },
      { wavelengthNm: 598.03, signalValue: 0.4582 },
      { wavelengthNm: 595.98, signalValue: 0.2891 },
    ];

    render(
      <SpectrumChart
        points={discretePoints}
        xUnit="nm"
        yUnit="A"
        isLivePreview={false}
        isPartial={false}
      />,
    );

    const chart = screen.getByTestId('spectrum-chart');
    expect(chart).toBeInTheDocument();

    const markers = chart.querySelectorAll('circle[data-wavelength]');
    expect(markers).toHaveLength(3);
    expect(markers[0].getAttribute('data-wavelength')).toBe('599.94');
    expect(markers[0].getAttribute('data-signal')).toBe('0.1125');
    expect(markers[1].getAttribute('data-wavelength')).toBe('598.03');
    expect(markers[2].getAttribute('data-wavelength')).toBe('595.98');

    const polyline = chart.querySelector('polyline');
    expect(polyline).not.toBeNull();
    expect(polyline?.getAttribute('points')?.trim().split(/\s+/)).toHaveLength(3);
  });

  it('renders empty state when no discrete points have been received', () => {
    render(
      <SpectrumChart
        points={[]}
        xUnit="nm"
        yUnit="A"
        isLivePreview={true}
        isPartial={true}
      />,
    );

    expect(screen.getByText(/No discrete spectrum points/i)).toBeInTheDocument();
  });

  it('renders null non-finite signals as disconnected segments without NaN SVG coords or fabricated 0.0', () => {
    const pointsWithNulls = [
      { wavelengthNm: 600.0, signalValue: 0.25 },
      { wavelengthNm: 599.0, signalValue: 0.45 },
      { wavelengthNm: 598.0, signalValue: null },
      { wavelengthNm: 597.0, signalValue: 0.35 },
      { wavelengthNm: 596.0, signalValue: 0.15 },
    ];

    render(
      <SpectrumChart
        points={pointsWithNulls}
        xUnit="nm"
        yUnit="A"
        isLivePreview={false}
        isPartial={false}
      />,
    );

    const chart = screen.getByTestId('spectrum-chart');
    expect(screen.getByText(/5 discrete pts/i)).toBeInTheDocument();
    expect(screen.getByText(/1 non-finite/i)).toBeInTheDocument();

    // Only the 4 finite points are plotted; null point creates a gap (2 separate polylines).
    const markers = chart.querySelectorAll('circle[data-wavelength]');
    expect(markers).toHaveLength(4);
    expect(Array.from(markers).some((m) => m.getAttribute('data-wavelength') === '598')).toBe(false);

    const polylines = chart.querySelectorAll('polyline');
    expect(polylines).toHaveLength(2);
    for (const pl of Array.from(polylines)) {
      expect(pl.getAttribute('points')).not.toContain('NaN');
    }
    for (const c of Array.from(markers)) {
      expect(c.getAttribute('cx')).not.toBe('NaN');
      expect(c.getAttribute('cy')).not.toBe('NaN');
    }
  });
});
