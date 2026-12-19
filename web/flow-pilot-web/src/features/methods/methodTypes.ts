export const methodTypeLabels: Readonly<Record<string, string>> = {
  Scan: 'Scan',
  ScanningQuant: 'Scanning quant',
  TimeDrive: 'Time Drive',
  WavelengthQuant: 'Wavelength quant',
  WavelengthProgram: 'Wavelength program',
  ThermalDenaturation: 'Thermal denaturation',
};

export function methodTypeLabel(methodType?: string) {
  return methodType ? methodTypeLabels[methodType] ?? methodType : methodTypeLabels.Scan;
}
