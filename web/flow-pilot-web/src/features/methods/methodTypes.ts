export const methodTypeLabels: Readonly<Record<string, string>> = {
  Scan: 'Scan',
  ScanningQuant: 'Scanning quant',
  Timedrive: 'Timedrive',
  WavelengthQuant: 'Wavelength quant',
  WavelengthProgram: 'Wavelength program',
};

export function methodTypeLabel(methodType?: string) {
  return methodType ? methodTypeLabels[methodType] ?? methodType : methodTypeLabels.Scan;
}
