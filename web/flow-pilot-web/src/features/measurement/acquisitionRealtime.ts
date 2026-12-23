import { createSignalRConnection } from '../../infrastructure/realtime/signalRConnection';
import type { SpectrumPoint } from './acquisitionTypes';
import type { InstrumentTelemetry } from './recoveryTypes';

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
  yUnit?: string | null;
}

export interface SystemStatusChangedHubEvent {
  instrumentId: string;
  gateState: string;
  reason: string | null;
  timestampUtc: string;
}

export interface InstrumentTelemetryUpdatedHubEvent {
  instrumentId: string;
  telemetry: InstrumentTelemetry | null;
  timestampUtc: string;
}

export interface AcquisitionRealtimeClient {
  start(): Promise<void>;
  stop(): Promise<void>;
  subscribeInstrument(instrumentId: string): Promise<void>;
  unsubscribeInstrument(instrumentId: string): Promise<void>;
  subscribeAcquisition(acquisitionId: string): Promise<void>;
  unsubscribeAcquisition(acquisitionId: string): Promise<void>;
  onAcquisitionUpdated(handler: (event: AcquisitionUpdatedHubEvent) => void): () => void;
  onSpectrumChunkStaged(handler: (event: SpectrumChunkStagedHubEvent) => void): () => void;
  onSystemStatusChanged(handler: (event: SystemStatusChangedHubEvent) => void): () => void;
  onInstrumentTelemetryUpdated?(handler: (event: InstrumentTelemetryUpdatedHubEvent) => void): () => void;
  onReconnecting(handler: (error?: Error) => void): () => void;
  onReconnected(handler: (connectionId?: string) => void): () => void;
  onClose(handler: (error?: Error) => void): () => void;
}

export function createSignalRRealtimeClient(hubUrl = '/hubs/acquisitions'): AcquisitionRealtimeClient {
  const { invokeIfConnected, on, ...lifecycle } = createSignalRConnection(hubUrl);
  return {
    ...lifecycle,
    subscribeInstrument(instrumentId: string): Promise<void> {
      return invokeIfConnected('SubscribeInstrument', instrumentId);
    },

    unsubscribeInstrument(instrumentId: string): Promise<void> {
      return invokeIfConnected('UnsubscribeInstrument', instrumentId);
    },

    subscribeAcquisition(acquisitionId: string): Promise<void> {
      return invokeIfConnected('SubscribeAcquisition', acquisitionId);
    },

    unsubscribeAcquisition(acquisitionId: string): Promise<void> {
      return invokeIfConnected('UnsubscribeAcquisition', acquisitionId);
    },

    onAcquisitionUpdated: (handler) => on('AcquisitionUpdated', handler),
    onSpectrumChunkStaged: (handler) => on('SpectrumChunkStaged', handler),
    onSystemStatusChanged: (handler) => on('SystemStatusChanged', handler),
    onInstrumentTelemetryUpdated: (handler) => on('InstrumentTelemetryUpdated', handler),
  };
}
