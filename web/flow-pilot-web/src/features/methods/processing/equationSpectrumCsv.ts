export const maxSpectrumPreviewBytes = 256 * 1024;
const maxPoints = 4000;

export interface SpectrumPreviewTrace {
  yUnit: 'A' | '%T';
  points: { x: number; y: number }[];
}

export function readPreviewNumber(text: string): number | null {
  const value = text.trim();
  if (!value) return null;
  const number = Number(value);
  if (!/^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?$/u.test(value) || !Number.isFinite(number))
    throw new Error('Enter a finite number with a decimal point.');
  return number;
}

export async function readSpectrumPreviewCsv(file: File): Promise<SpectrumPreviewTrace> {
  if (file.size > maxSpectrumPreviewBytes) throw new Error('Choose a CSV file up to 256 KiB.');
  let csv: string;
  try {
    csv = new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer());
  } catch {
    throw new Error('Could not read the CSV. Choose a UTF-8 text file.');
  }
  const lines = csv.trimEnd().split(/\r\n|\n|\r/u);
  const [axis, signal, ...extra] = lines[0].split(',').map((value) => value.trim());
  const yUnit = signal === 'percent_transmittance' ? '%T'
    : signal === 'absorbance' || signal === 'absorbance_reconstructed' ? 'A' : null;
  if (axis !== 'wavelength_nm' || !yUnit || extra.length)
    throw new Error('Line 1: use wavelength_nm and one of absorbance, absorbance_reconstructed, or percent_transmittance.');
  if (lines.length === 1) throw new Error('Line 2: add at least one spectrum point.');
  if (lines.length - 1 > maxPoints) throw new Error('Line 4002: CSV preview supports up to 4,000 points.');
  const points: SpectrumPreviewTrace['points'] = [];
  let direction: number | undefined;
  for (const [index, row] of lines.slice(1).entries()) {
    const fields = row.split(',');
    try {
      if (fields.length !== 2) throw new Error('Enter exactly two comma-separated numbers.');
      const x = readPreviewNumber(fields[0]);
      const y = readPreviewNumber(fields[1]);
      if (x === null || x <= 0 || y === null) throw new Error('Enter a positive wavelength and a finite signal.');
      const previous = points.at(-1);
      if (previous) {
        const step = Math.sign(x - previous.x);
        direction ??= step;
        if (step === 0 || step !== direction) throw new Error('Wavelengths must strictly increase or decrease without duplicates.');
      }
      points.push({ x, y });
    } catch (error) {
      throw new Error(`Line ${index + 2}: ${error instanceof Error ? error.message : 'Invalid spectrum point.'}`);
    }
  }
  return { yUnit, points };
}
