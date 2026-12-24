export type EquationOperatorDef = {
  token: string;
  display: string;
  description: string;
  publishSupported: boolean;
};

// Matches NumericMethodEquation.Parser(formula, geometry: true) used by MethodEquationPreview.IsValidSyntax.
// Operators with publishSupported: false are accepted only by offline numeric preview (geometry: false).
export const EQUATION_OPERATORS: readonly EquationOperatorDef[] = [
  { token: '(', display: '(', description: 'Open parenthesis', publishSupported: true },
  { token: ')', display: ')', description: 'Close parenthesis', publishSupported: true },
  { token: '+', display: '+', description: 'Addition', publishSupported: true },
  { token: '-', display: '−', description: 'Subtraction', publishSupported: true },
  { token: '*', display: '×', description: 'Multiplication', publishSupported: true },
  { token: '/', display: '÷', description: 'Division', publishSupported: true },
  { token: '^', display: '^', description: 'Exponentiation (numeric preview only)', publishSupported: false },
  { token: '<>', display: '<>', description: 'Not equal to (numeric preview only)', publishSupported: false },
  { token: '<=', display: '<=', description: 'Less than or equal to (numeric preview only)', publishSupported: false },
  { token: '>=', display: '>=', description: 'Greater than or equal to (numeric preview only)', publishSupported: false },
  { token: '<', display: '<', description: 'Less than (numeric preview only)', publishSupported: false },
  { token: '>', display: '>', description: 'Greater than (numeric preview only)', publishSupported: false },
  { token: '=', display: '=', description: 'Equal to (numeric preview only)', publishSupported: false },
  { token: 'And', display: 'And', description: 'Logical AND (numeric preview only)', publishSupported: false },
  { token: 'Or', display: 'Or', description: 'Logical OR (numeric preview only)', publishSupported: false },
  { token: 'Not', display: 'Not', description: 'Logical NOT (numeric preview only)', publishSupported: false },
];

export type EquationFunctionMeta = {
  signatures: readonly (readonly string[])[];
  description: string;
  /** Template fragment using {series} placeholder resolved from declared operands or [Spectrum]. */
  template: string;
  caretOffsetFromEnd: number;
  arguments: number;
  /** Optional second series placeholder {series2} for paired series functions. */
  usesTwoSeries?: boolean;
};

export const EQUATION_FUNCTION_META: Readonly<Record<string, EquationFunctionMeta>> = {
  // Spectroscopy (20)
  Area: { signatures: [['Spectrum', 'Left X', 'Right X', 'Left Base?', 'Right Base?']], description: 'Integrated area under the curve between X limits', template: 'Area({series}, )', caretOffsetFromEnd: 1, arguments: 3 },
  Yval: { signatures: [['Spectrum or Series', 'X Position / Index']], description: 'Ordinate value at the specified X coordinate or index', template: 'Yval({series}, )', caretOffsetFromEnd: 1, arguments: 2 },
  PeakX: { signatures: [['Spectrum', 'Start?', 'End?', 'Threshold?', 'Peak/Base?', 'Interp?', 'Sel?']], description: 'Abscissa coordinate of a detected peak or valley', template: 'PeakX({series}, )', caretOffsetFromEnd: 1, arguments: 1 },
  Ymax: { signatures: [['Spectrum', 'Range Start?', 'Range End?']], description: 'Maximum ordinate value within range', template: 'Ymax({series})', caretOffsetFromEnd: 1, arguments: 1 },
  Ymin: { signatures: [['Spectrum', 'Range Start?', 'Range End?']], description: 'Minimum ordinate value within range', template: 'Ymin({series})', caretOffsetFromEnd: 1, arguments: 1 },
  XYmax: { signatures: [['Spectrum', 'Range Start?', 'Range End?']], description: 'Abscissa coordinate at maximum ordinate within range', template: 'XYmax({series})', caretOffsetFromEnd: 1, arguments: 1 },
  XYmin: { signatures: [['Spectrum', 'Range Start?', 'Range End?']], description: 'Abscissa coordinate at minimum ordinate within range', template: 'XYmin({series})', caretOffsetFromEnd: 1, arguments: 1 },
  Height: { signatures: [['Spectrum', 'X Position', 'Left Base?', 'Right Base?']], description: 'Baseline-corrected height at an X coordinate', template: 'Height({series}, )', caretOffsetFromEnd: 1, arguments: 2 },
  MaxHt: { signatures: [['Spectrum', 'Range Start', 'Range End', 'Left Base?', 'Right Base?']], description: 'Maximum baseline-corrected peak height in range', template: 'MaxHt({series}, )', caretOffsetFromEnd: 1, arguments: 3 },
  Xval: { signatures: [['Spectrum', 'Y Value', 'Range Start?', 'Range End?', 'Direction?', 'Interp?']], description: 'Abscissa where spectrum crosses a target Y value', template: 'Xval({series}, )', caretOffsetFromEnd: 1, arguments: 2 },
  YShift: { signatures: [['Spectrum', 'Shift Position', 'Shift Width?']], description: 'Mean ordinate offset across a spectral window', template: 'YShift({series}, )', caretOffsetFromEnd: 1, arguments: 2 },
  Interval: { signatures: [['Spectrum']], description: 'Data interval spacing between adjacent points', template: 'Interval({series})', caretOffsetFromEnd: 1, arguments: 1 },
  Npts: { signatures: [['Spectrum']], description: 'Number of data points in the spectrum', template: 'Npts({series})', caretOffsetFromEnd: 1, arguments: 1 },
  Start: { signatures: [['Spectrum']], description: 'Starting abscissa value of the spectrum', template: 'Start({series})', caretOffsetFromEnd: 1, arguments: 1 },
  End: { signatures: [['Spectrum']], description: 'Ending abscissa value of the spectrum', template: 'End({series})', caretOffsetFromEnd: 1, arguments: 1 },
  Tcalc: { signatures: [['Spectrum', 'Start', 'End', 'Refractive Index', 'Fringes', 'Angle?', 'Unit?', 'Threshold?']], description: 'Film thickness from interference fringes', template: 'Tcalc({series}, )', caretOffsetFromEnd: 1, arguments: 5 },
  Ri: { signatures: [['Spectrum', 'Start', 'End', 'Thickness', 'Fringes', 'Angle?', 'Unit?', 'Threshold?']], description: 'Refractive index from interference fringes', template: 'Ri({series}, )', caretOffsetFromEnd: 1, arguments: 5 },
  RCoeff: { signatures: [['Spectrum', 'Range Start?', 'Range End?']], description: 'Linear regression correlation coefficient over range', template: 'RCoeff({series})', caretOffsetFromEnd: 1, arguments: 1 },
  Index: { signatures: [['Series or Spectrum', 'Extract Index']], description: 'Extract element at 1-based position', template: 'Index({series}, 1)', caretOffsetFromEnd: 2, arguments: 2 },
  MetaD: { signatures: [['Spectrum', 'Metadata Name']], description: 'Read a numeric metadata attribute from spectrum header', template: 'MetaD({series}, "npts")', caretOffsetFromEnd: 2, arguments: 2 },
  // Statistics (6)
  Mean: { signatures: [['Spectrum or Series', 'Start?', 'End?']], description: 'Arithmetic mean across range or sample series', template: 'Mean({series})', caretOffsetFromEnd: 1, arguments: 1 },
  SD: { signatures: [['Spectrum or Series']], description: 'Sample standard deviation', template: 'SD({series})', caretOffsetFromEnd: 1, arguments: 1 },
  RMS: { signatures: [['Spectrum or Series']], description: 'Root mean square value', template: 'RMS({series})', caretOffsetFromEnd: 1, arguments: 1 },
  Trend: { signatures: [['Spectrum', 'Range Start?', 'Range End?']], description: 'Linear trend slope over range', template: 'Trend({series})', caretOffsetFromEnd: 1, arguments: 1 },
  Correl: { signatures: [['Series X', 'Series Y']], description: 'Pearson correlation between two numeric series', template: 'Correl({series}, {series2})', caretOffsetFromEnd: 1, arguments: 2, usesTwoSeries: true },
  Gradient: { signatures: [['Series X', 'Series Y']], description: 'Linear regression slope between two numeric series', template: 'Gradient({series}, {series2})', caretOffsetFromEnd: 1, arguments: 2, usesTwoSeries: true },
  // Math & Trig (21)
  Exp: { signatures: [['Value']], description: 'Natural exponential (e^x)', template: 'Exp()', caretOffsetFromEnd: 1, arguments: 1 },
  Log: { signatures: [['Value', 'Base?']], description: 'Logarithm (base 10 by default)', template: 'Log(, 10)', caretOffsetFromEnd: 5, arguments: 2 },
  Ln: { signatures: [['Value']], description: 'Natural logarithm (base e)', template: 'Ln()', caretOffsetFromEnd: 1, arguments: 1 },
  Sqr: { signatures: [['Value']], description: 'Square of a number (x²)', template: 'Sqr()', caretOffsetFromEnd: 1, arguments: 1 },
  Sqrt: { signatures: [['Value']], description: 'Square root of a number (√x)', template: 'Sqrt()', caretOffsetFromEnd: 1, arguments: 1 },
  Sin: { signatures: [['Radians']], description: 'Sine of angle in radians', template: 'Sin()', caretOffsetFromEnd: 1, arguments: 1 },
  Sinh: { signatures: [['Value']], description: 'Hyperbolic sine', template: 'Sinh()', caretOffsetFromEnd: 1, arguments: 1 },
  Asin: { signatures: [['Value (-1 to 1)']], description: 'Inverse sine in radians', template: 'Asin()', caretOffsetFromEnd: 1, arguments: 1 },
  Asinh: { signatures: [['Value']], description: 'Inverse hyperbolic sine', template: 'Asinh()', caretOffsetFromEnd: 1, arguments: 1 },
  Cos: { signatures: [['Radians']], description: 'Cosine of angle in radians', template: 'Cos()', caretOffsetFromEnd: 1, arguments: 1 },
  Cosh: { signatures: [['Value']], description: 'Hyperbolic cosine', template: 'Cosh()', caretOffsetFromEnd: 1, arguments: 1 },
  Acos: { signatures: [['Value (-1 to 1)']], description: 'Inverse cosine in radians', template: 'Acos()', caretOffsetFromEnd: 1, arguments: 1 },
  Acosh: { signatures: [['Value (>= 1)']], description: 'Inverse hyperbolic cosine', template: 'Acosh()', caretOffsetFromEnd: 1, arguments: 1 },
  Tan: { signatures: [['Radians']], description: 'Tangent of angle in radians', template: 'Tan()', caretOffsetFromEnd: 1, arguments: 1 },
  Tanh: { signatures: [['Value']], description: 'Hyperbolic tangent', template: 'Tanh()', caretOffsetFromEnd: 1, arguments: 1 },
  Atan: { signatures: [['Value']], description: 'Inverse tangent in radians', template: 'Atan()', caretOffsetFromEnd: 1, arguments: 1 },
  Atanh: { signatures: [['Value (-1 to 1)']], description: 'Inverse hyperbolic tangent', template: 'Atanh()', caretOffsetFromEnd: 1, arguments: 1 },
  Atan2: { signatures: [['Y', 'X']], description: 'Two-argument arctangent in radians (y, then x)', template: 'Atan2(, )', caretOffsetFromEnd: 3, arguments: 2 },
  Pi: { signatures: [[]], description: 'Mathematical constant π', template: 'Pi()', caretOffsetFromEnd: 0, arguments: 0 },
  Max: { signatures: [['Value 1', 'Value 2', '...']], description: 'Maximum of two or more values', template: 'Max(, )', caretOffsetFromEnd: 3, arguments: 2 },
  Min: { signatures: [['Value 1', 'Value 2', '...']], description: 'Minimum of two or more values', template: 'Min(, )', caretOffsetFromEnd: 3, arguments: 2 },
};

const lowerMetaLookup = new Map<string, { name: string; meta: EquationFunctionMeta }>(
  Object.entries(EQUATION_FUNCTION_META).map(([name, meta]) => [name.toLowerCase(), { name, meta }]),
);

export function getFunctionMeta(name: string): { name: string; meta: EquationFunctionMeta } | undefined {
  return lowerMetaLookup.get(name.toLowerCase());
}

export type ActiveFunctionHint = {
  name: string;
  parameterIndex: number;
  signature: readonly string[];
  description: string;
};

/**
 * Finds the innermost enclosing function call at `caret` while ignoring
 * quoted string literals and bracketed operand names.
 */
export function getActiveFunctionHint(expression: string, caret: number): ActiveFunctionHint | undefined {
  const limit = Math.max(0, Math.min(expression.length, caret));
  type Frame = { name: string | null; commas: number };
  const stack: Frame[] = [];
  let quote: "'" | '"' | undefined;
  let inOperand = false;

  for (let i = 0; i < limit; i++) {
    const ch = expression[i];
    if (quote) {
      if (ch === '\\') i++;
      else if (ch === quote) quote = undefined;
      continue;
    }
    if (inOperand) {
      if (ch === ']') inOperand = false;
      continue;
    }
    if (ch === "'" || ch === '"') {
      quote = ch;
      continue;
    }
    if (ch === '[') {
      inOperand = true;
      continue;
    }
    if (ch === '(') {
      const before = expression.slice(0, i).trimEnd();
      const match = /([A-Za-z][A-Za-z0-9_]*)$/u.exec(before);
      stack.push({ name: match ? match[1] : null, commas: 0 });
    } else if (ch === ')') {
      stack.pop();
    } else if (ch === ',' && stack.length > 0) {
      stack[stack.length - 1]!.commas += 1;
    }
  }

  for (let i = stack.length - 1; i >= 0; i--) {
    const frame = stack[i]!;
    if (!frame.name) continue;
    const entry = getFunctionMeta(frame.name);
    if (!entry) continue;
    const signature = entry.meta.signatures[0] ?? [];
    const parameterIndex = Math.min(frame.commas, Math.max(0, signature.length - 1));
    return {
      name: entry.name,
      parameterIndex,
      signature,
      description: entry.meta.description,
    };
  }
  return undefined;
}
