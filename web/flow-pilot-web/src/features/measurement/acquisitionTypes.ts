import type { components } from '../../infrastructure/http/generated/schema';

export type AcquisitionStateName = components['schemas']['AcquisitionState'];
export type SpectrumCoverageStateName = components['schemas']['SpectrumCoverageState'];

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
