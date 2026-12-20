// A half-filled pair is also versioned; it must never fall back to the old threshold.
export const peakThresholdVersionHeader = 'X-FlowPilot-Peak-Thresholds';
export const peakThresholdHeaders = { [peakThresholdVersionHeader]: '1' };

export function hasPeakThresholdPair({ parameters }: { parameters: Record<string, string> }) {
  return Object.hasOwn(parameters, 'thresholdA') || Object.hasOwn(parameters, 'thresholdT');
}

type Chain = ReadonlyArray<Parameters<typeof hasPeakThresholdPair>[0]>;
export function processingHasPeakThresholdPair(processing?: {
  preProcessChain: Chain;
  postProcessChain: Chain;
} | null) {
  return !!processing && (processing.preProcessChain.some(hasPeakThresholdPair) ||
    processing.postProcessChain.some(hasPeakThresholdPair));
}
