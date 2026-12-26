import type { components } from '../../infrastructure/http/generated/schema';

export type AcquisitionStateName = components['schemas']['AcquisitionState'];
export type SpectrumCoverageStateName = components['schemas']['SpectrumCoverageState'];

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

function parseNonNegativeIndex(raw: string): number | null {
  if (!/^\d+$/.test(raw)) {
    return null;
  }
  const parsed = Number.parseInt(raw, 10);
  return Number.isSafeInteger(parsed) ? parsed : null;
}

export function normalizeAcquisitionState(
  raw: AcquisitionStateName | number | string | null | undefined,
): AcquisitionStateName {
  if (typeof raw === 'number' && Number.isInteger(raw) && raw >= 0 && raw < ACQUISITION_STATES.length) {
    return ACQUISITION_STATES[raw];
  }
  if (typeof raw === 'string') {
    const trimmed = raw.trim();
    const index = parseNonNegativeIndex(trimmed);
    if (index !== null && index < ACQUISITION_STATES.length) {
      return ACQUISITION_STATES[index];
    }
    const matched = ACQUISITION_STATES.find((s) => s.toLowerCase() === trimmed.toLowerCase());
    if (matched) {
      return matched;
    }
  }
  return 'Unknown';
}

export function normalizeCoverageState(
  raw: SpectrumCoverageStateName | number | string | null | undefined,
): SpectrumCoverageStateName {
  if (typeof raw === 'number' && Number.isInteger(raw) && raw >= 0 && raw < COVERAGE_STATES.length) {
    return COVERAGE_STATES[raw];
  }
  if (typeof raw === 'string') {
    const trimmed = raw.trim();
    const index = parseNonNegativeIndex(trimmed);
    if (index !== null && index < COVERAGE_STATES.length) {
      return COVERAGE_STATES[index];
    }
    const matched = COVERAGE_STATES.find((s) => s.toLowerCase() === trimmed.toLowerCase());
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
export type AcquisitionRecord = components['schemas']['AcquisitionRecord'];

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

export type AcquisitionUpdatedHubEvent = components['schemas']['AcquisitionUpdatedHubEvent'];
export type SpectrumChunkStagedHubEvent = components['schemas']['SpectrumChunkStagedHubEvent'];
export type SystemStatusChangedHubEvent = components['schemas']['SystemStatusChangedHubEvent'];
export type InstrumentTelemetryUpdatedHubEvent = components['schemas']['InstrumentTelemetryUpdatedHubEvent'];
