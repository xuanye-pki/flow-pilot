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

export type SignalRConnectionState =
  | 'connecting'
  | 'connected'
  | 'reconnecting'
  | 'disconnected';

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

export interface DeviceHardwareIdentity {
  serialNumber: string;
  model: string;
  firmwareVersion: string;
  hardwareVersion: string;
}

export type InstrumentLinkState =
  | 'UNSPECIFIED'
  | 'CONNECTED'
  | 'RECONNECTING_FAST'
  | 'OFFLINE_RETRYING'
  | 'POLLING_TIMEOUT_HOLD'
  | 'HARDWARE_IDENTITY_MISMATCH'
  | 'NOT_SELECTED';

export type HostBlockingReasonCode =
  | 'UNSPECIFIED'
  | 'INSTRUMENT_RECONNECTING'
  | 'INSTRUMENT_OFFLINE'
  | 'INSTRUMENT_POLLING_TIMEOUT_HOLD'
  | 'INSTRUMENT_NOT_IDLE'
  | 'HARDWARE_IDENTITY_MISMATCH'
  | 'ACTIVE_OPERATION_IN_PROGRESS'
  | 'PENDING_SPOOL_BACKLOG'
  | 'UNCONFIRMED_UNKNOWN_OPERATION'
  | 'RECOVERY_CONFIRMATION_REQUIRED'
  | 'INSUFFICIENT_STORAGE_SPACE'
  | 'CONFIRMATION_SYNC_PENDING'
  | 'SHUTTING_DOWN'
  | 'INSTRUMENT_NOT_SELECTED';

export interface HostBlockingReason {
  code: HostBlockingReasonCode | string;
  summary: string;
  nextStep: string;
}

export interface PendingConfirmationOperation {
  operationId: string;
  deviceCommandId: string;
  actionType: string;
  authorityEpoch: number;
  hostGeneration: number;
  connectionGeneration: number;
  state: string;
  statusDetail: string | null;
  updatedAtUtc: string;
  acquisitionId?: string | null;
  sampleLabel?: string | null;
  coverageState?: string | null;
  receivedPointCount?: number | null;
  expectedPointCount?: number | null;
}

export interface LatestConfirmationSummary {
  confirmationId: string;
  operatorName: string;
  reason: string;
  resultingRuntimeVersion: number;
  confirmedAtUtc: string;
}

export interface ServerPermitStatus {
  canAcceptNewWork: boolean;
  persistenceConfigured: boolean;
  gateState: string;
  gateReason: string | null;
  isStartupReconciled: boolean;
  isCommunicationHealthy: boolean;
  requiresOperatorConfirmation: boolean;
  hasUnknownOperation: boolean;
  authorityEpoch: number;
  runtimeVersion: number | null;
  activeOperationId: string | null;
  canSubmitConfirmation: boolean;
  pendingConfirmationOperations: PendingConfirmationOperation[];
  latestConfirmation: LatestConfirmationSummary | null;
}

export interface DeviceHostReadinessStatus {
  deviceHostId: string | null;
  hostSessionId: string | null;
  hostGeneration: number;
  connectionSessionId: string | null;
  connectionGeneration: number;
  accessGeneration: number;
  accessSessionId?: string | null;
  authorityEpoch?: number;
  controlStreamConnected: boolean;
  spectrumStreamConnected: boolean;
  controlConnectionId: string | null;
  spectrumConnectionId: string | null;
  instrumentLinkState: InstrumentLinkState | string;
  instrumentState: string;
  instrumentErrorCode: number | null;
  hardwareIdentity: DeviceHardwareIdentity | null;
  canExecuteNewScan: boolean;
  pendingSpoolChunks: number;
  activeOperationId: string | null;
  blockingReasons: HostBlockingReason[];
}

export interface SystemStatusResponse {
  instrumentId: string;
  canAcceptNewWork: boolean;
  serverPermit: ServerPermitStatus;
  deviceHostReadiness: DeviceHostReadinessStatus;
  instrumentSelection?: WorkstationInstrumentSelection | null;
  currentInstrument?: { displayName: string | null; serialNumber: string } | null;
}

export interface WorkstationInstrumentSelection {
  activeInstrumentId: string | null;
  lastInstrumentId: string | null;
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

export interface ConfirmRecoveryPayload {
  instrumentId?: string;
  operatorName: string;
  reason: string;
  expectedRuntimeVersion: number;
  confirmedOperationIds: string[];
}

export interface RebuildInstrumentSessionPayload {
  instrumentId?: string;
  reason?: string;
}

export interface RebuildInstrumentSessionResult {
  accepted: boolean;
  succeeded: boolean;
  connectionSessionId: string | null;
  connectionGeneration: number;
  instrumentLinkState: InstrumentLinkState | string;
  detail: string | null;
}

export interface AcquisitionUpdatedHubEvent {
  acquisitionId: string;
  instrumentId: string;
  state: number | string;
  stateName?: string;
  coverageState: number | string;
  coverageStateName?: string;
  receivedPointCount: number;
  expectedPointCount: number;
  artifactId: string | null;
  failureReason: string | null;
  sampleLabel: string | null;
  version: number;
  updatedAtUtc: string;
}

export interface SpectrumChunkStagedHubEvent {
  acquisitionId: string;
  startIndex: number;
  points: SpectrumPoint[];
  totalReceivedPoints: number;
}

export interface SystemStatusChangedHubEvent {
  instrumentId: string;
  gateState: string;
  reason: string | null;
  timestampUtc: string;
}
