import { describe, expect, it } from 'vitest';
import { formatPeakNumber } from './peakTablePrecision';

describe('pinned Spectrum UV Peak Table text', () => {
  it.each([
    [0, 4, null, '0.0000'],
    [-0, 4, 4, '0'],
    [-0.000000012398712, 4, 3, '-1.24e-8'],
    [-3.1459, 4, 4, '-3.146'],
    [1.234567891234567, 4, 15, '1.23456789123457'],
    [7.1945, 4, 4, '7.194'],
    [508, 1, 2, '510'],
    [513, 1, 2, '510'],
    [508, 1, null, '508.0'],
    [.742138539, 4, null, '0.7421'],
    [Infinity, 4, 4, '—'],
  ])('formats %s for display without altering any coordinate', (raw, decimal, significant, expected) => {
    expect(formatPeakNumber(raw, decimal, significant)).toBe(expected);
  });
});
