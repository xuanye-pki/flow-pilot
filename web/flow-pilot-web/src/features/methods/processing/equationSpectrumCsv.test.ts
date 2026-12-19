import { describe, expect, it, vi } from 'vitest';
import { maxSpectrumPreviewBytes, readSpectrumPreviewCsv } from './equationSpectrumCsv';

function csvFile(text: string) {
  const bytes = new TextEncoder().encode(text);
  return { size: bytes.byteLength, arrayBuffer: async () => bytes.buffer } as File;
}

describe('temporary spectrum CSV', () => {
  it('preserves axis order and native units without rounding or filling a signal', async () => {
    const trace = await readSpectrumPreviewCsv(csvFile('\uFEFFwavelength_nm,absorbance_reconstructed\r\n780,0.730004677\r\n520.25,-0\r\n380,-2.1e-3\r\n'));
    expect(trace.yUnit).toBe('A');
    expect(trace.points).toEqual([{ x: 780, y: 0.730004677 }, { x: 520.25, y: -0 }, { x: 380, y: -0.0021 }]);
    expect(Object.is(trace.points[1].y, -0)).toBe(true);
    await expect(readSpectrumPreviewCsv(csvFile('wavelength_nm,percent_transmittance\n260,123.45')))
      .resolves.toEqual({ yUnit: '%T', points: [{ x: 260, y: 123.45 }] });
  });

  it.each([
    ['wavelength_nm,absorbance,percent_transmittance\n260,0,90', 'Line 1:'],
    ['wavelength,absorbance\n260,0', 'Line 1:'],
    ['wavelength_nm,absorbance', 'Line 2:'],
    ['wavelength_nm,absorbance\n260,', 'Line 2:'],
    ['wavelength_nm,absorbance\n260,0\n261,Infinity', 'Line 3:'],
    ['wavelength_nm,absorbance\n260,0x12', 'Line 2:'],
    ['wavelength_nm,absorbance\n0,1', 'Line 2:'],
    ['wavelength_nm,absorbance\n260,0\n260,1', 'Line 3:'],
    ['wavelength_nm,absorbance\n260,0\n261,1\n259,2', 'Line 4:'],
    ['wavelength_nm,absorbance\n260,0\n\n261,1', 'Line 3:'],
  ])('names the actual CSV error line (%s)', async (source, line) => {
    await expect(readSpectrumPreviewCsv(csvFile(source))).rejects.toThrow(line);
  });

  it('bounds bytes before reading and rejects an invalid encoding', async () => {
    const arrayBuffer = vi.fn();
    await expect(readSpectrumPreviewCsv({ size: maxSpectrumPreviewBytes + 1, arrayBuffer } as unknown as File)).rejects.toThrow('256 KiB');
    expect(arrayBuffer).not.toHaveBeenCalled();
    await expect(readSpectrumPreviewCsv({ size: 1, arrayBuffer: async () => Uint8Array.of(255).buffer } as File))
      .rejects.toThrow('UTF-8');
  });

  it('accepts exactly 4,000 points and refuses a larger array', async () => {
    const source = 'wavelength_nm,absorbance\n' + Array.from({ length: 4000 }, (_, i) => `${i + 1},0`).join('\n');
    expect((await readSpectrumPreviewCsv(csvFile(source))).points).toHaveLength(4000);
    await expect(readSpectrumPreviewCsv(csvFile(source + '\n4001,0'))).rejects.toThrow('Line 4002:');
  });
});
