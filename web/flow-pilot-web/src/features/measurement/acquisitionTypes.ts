export type AcquisitionStateName =
  | 'Accepted'
  | 'Armed'
  | 'Running'
  | 'Completing'
  | 'Completed'
  | 'Interrupted'
  | 'Failed'
  | 'Unknown'
  | 'Rejected';

export type SpectrumCoverageStateName = 'None' | 'Partial' | 'Full';

const ACQUISITION_STATES: readonly AcquisitionStateName[] = [
  'Accepted',
  'Armed',
  'Running',
  'Completing',
  'Completed',
  'Interrupted',
  'Failed',
  'Unknown',
  'Rejected',
];

const COVERAGE_STATES: readonly SpectrumCoverageStateName[] = [
  'None',
  'Partial',
  'Full',
];

export function normalizeAcquisitionState(raw: number | string): AcquisitionStateName {
  if (typeof raw === 'number' && raw >= 0 && raw < ACQUISITION_STATES.length) {
    return ACQUISITION_STATES[raw];
  }
  if (typeof raw === 'string') {
    const matched = ACQUISITION_STATES.find((s) => s.toLowerCase() === raw.toLowerCase());
    if (matched) {
      return matched;
    }
  }
  return 'Unknown';
}

export function normalizeCoverageState(raw: number | string): SpectrumCoverageStateName {
  if (typeof raw === 'number' && raw >= 0 && raw < COVERAGE_STATES.length) {
    return COVERAGE_STATES[raw];
  }
  if (typeof raw === 'string') {
    const matched = COVERAGE_STATES.find((s) => s.toLowerCase() === raw.toLowerCase());
    if (matched) {
      return matched;
    }
  }
  return 'None';
}

export function isActiveAcquisitionState(state: AcquisitionStateName): boolean {
  return state === 'Accepted' || state === 'Armed' || state === 'Running' || state === 'Completing';
}

export function isTerminalAcquisitionState(state: AcquisitionStateName): boolean {
  return (
    state === 'Completed' ||
    state === 'Interrupted' ||
    state === 'Failed' ||
    state === 'Unknown' ||
    state === 'Rejected'
  );
}

export interface PassiveScanMethodSnapshot {
  startWavelengthNm: number;
  endWavelengthNm: number;
  intervalNm: number;
  scanSpeedCode: number;
  expectedPointCount: number;
  actionType: string;
  actionVersion: number;
  semanticDigest: string;
}

export interface RecoveryConfirmationInfo {
  confirmationId: string;
  operatorName: string;
  reason: string;
  confirmedAtUtc: string;
}

export interface AcquisitionRecord {
  acquisitionId: string;
  requestId: string;
  instrumentId: string;
  operationId: string | null;
  sampleLabel: string | null;
  methodSnapshot: PassiveScanMethodSnapshot;
  coverageState: SpectrumCoverageStateName;
  receivedPointCount: number;
  expectedPointCount: number;
  artifactId: string | null;
  state: AcquisitionStateName;
  failureReason: string | null;
  version: number;
  createdAtUtc: string;
  updatedAtUtc: string;
  recoveryConfirmation?: RecoveryConfirmationInfo | null;
}

export interface AcquisitionListResult {
  items: AcquisitionRecord[];
  totalCount: number;
}

export interface SpectrumPoint {
  wavelengthNm: number;
  signalValue: number | null;
}

export interface AcquisitionSpectrumResult {
  acquisitionId: string;
  artifactId: string | null;
  isPartial: boolean;
  pointCount: number;
  xUnit: string;
  yUnit: string;
  points: SpectrumPoint[];
}

export interface ArtifactInfo {
  artifactId: string;
  formatId: string;
  contentSha256: string;
  byteLength: number;
  isPartial: boolean;
  pointCount: number;
  fileName: string;
  downloadUrl: string;
  createdAtUtc: string;
}

export interface StartAcquisitionPayload {
  idempotencyKey?: string;
  instrumentId?: string;
  startWavelengthNm: number;
  endWavelengthNm: number;
  intervalNm: number;
  scanSpeedCode: number;
  sampleLabel?: string;
}
