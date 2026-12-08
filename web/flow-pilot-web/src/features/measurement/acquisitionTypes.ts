import type { components } from '../../infrastructure/http/generated/schema';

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

export type PassiveScanMethodSnapshot = components['schemas']['PassiveScanMethodSnapshot'];
export type OpticalVerificationEvidence = components['schemas']['OpticalVerificationEvidence'];
export type RecoveryConfirmationInfo = components['schemas']['RecoveryConfirmationInfo'];
export type RawAcquisitionRecord = components['schemas']['AcquisitionRecord'];

export type AcquisitionRecord = Omit<RawAcquisitionRecord, 'state' | 'coverageState'> & {
  state: AcquisitionStateName;
  coverageState: SpectrumCoverageStateName;
};

export interface AcquisitionListResult {
  items: AcquisitionRecord[];
  totalCount: number;
}

export type SpectrumPoint = components['schemas']['SpectrumPointJsonDto'];
export type AcquisitionSpectrumResult = components['schemas']['AcquisitionSpectrumHttpResponse'];
export type ArtifactInfo = components['schemas']['ArtifactInfoHttpResponse'];
export type StartAcquisitionPayload = components['schemas']['StartAcquisitionHttpRequest'];
export type PublishedMethodRevisionSummary = components['schemas']['WavelengthScanMethodRevisionSummary'];
export type PublishedMethodRevision = components['schemas']['WavelengthScanMethodRevision'];
export type MethodCompatibilityIssue = components['schemas']['MethodCompatibilityIssueHttpDto'];
export type MethodCheckTargetInstrument = components['schemas']['MethodCheckTargetInstrumentHttpDto'];
export type AcquisitionMethodCheckResult = components['schemas']['AcquisitionMethodCheckHttpResponse'];
