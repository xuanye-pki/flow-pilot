export const methodTypeLabels: Readonly<Record<string, string>> = {
  Scan: 'Scan',
  ScanningQuant: 'Scanning Quant',
  TimeDrive: 'Time Drive',
  WavelengthQuant: 'Wavelength Quant',
  WavelengthProgram: 'Wavelength Program',
  ThermalDenaturation: 'Thermal Denaturation',
};

export function methodTypeLabel(methodType?: string) {
  return methodType ? methodTypeLabels[methodType] ?? methodType : methodTypeLabels.Scan;
}
