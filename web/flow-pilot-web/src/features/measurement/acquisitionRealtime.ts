import { createSignalRConnection } from '../../infrastructure/realtime/signalRConnection';
import {
  normalizeAcquisitionState,
  normalizeCoverageState,
  type AcquisitionUpdatedHubEvent,
  type InstrumentTelemetryUpdatedHubEvent,
  type SpectrumChunkStagedHubEvent,
  type SystemStatusChangedHubEvent,
} from './acquisitionTypes';

export type {
  AcquisitionUpdatedHubEvent,
  InstrumentTelemetryUpdatedHubEvent,
  SpectrumChunkStagedHubEvent,
  SystemStatusChangedHubEvent,
};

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

    onAcquisitionUpdated: (handler) =>
      on('AcquisitionUpdated', (evt: AcquisitionUpdatedHubEvent) => {
        handler({
          ...evt,
          state: normalizeAcquisitionState(evt.state ?? evt.stateName),
          coverageState: normalizeCoverageState(evt.coverageState ?? evt.coverageStateName),
        });
      }),
    onSpectrumChunkStaged: (handler) => on('SpectrumChunkStaged', handler),
    onSystemStatusChanged: (handler) => on('SystemStatusChanged', handler),
    onInstrumentTelemetryUpdated: (handler) => on('InstrumentTelemetryUpdated', handler),
  };
}
