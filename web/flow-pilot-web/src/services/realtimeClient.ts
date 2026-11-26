import {
  HttpTransportType,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from '@microsoft/signalr';
import type {
  AcquisitionUpdatedHubEvent,
  SpectrumChunkStagedHubEvent,
  SystemStatusChangedHubEvent,
} from '../types/api';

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
  onReconnecting(handler: (error?: Error) => void): () => void;
  onReconnected(handler: (connectionId?: string) => void): () => void;
  onClose(handler: (error?: Error) => void): () => void;
}

export function createSignalRRealtimeClient(hubUrl = '/hubs/acquisitions'): AcquisitionRealtimeClient {
  const connection: HubConnection = new HubConnectionBuilder()
    .withUrl(hubUrl, {
      transport: HttpTransportType.WebSockets,
    })
    .withAutomaticReconnect([0, 1000, 2000, 5000, 10000])
    .configureLogging(LogLevel.Warning)
    .build();

  const reconnectingHandlers = new Set<(error?: Error) => void>();
  const reconnectedHandlers = new Set<(connectionId?: string) => void>();
  const closeHandlers = new Set<(error?: Error) => void>();

  connection.onreconnecting((err) => {
    for (const handler of reconnectingHandlers) {
      handler(err);
    }
  });

  connection.onreconnected((connectionId) => {
    for (const handler of reconnectedHandlers) {
      handler(connectionId);
    }
  });

  connection.onclose((err) => {
    for (const handler of closeHandlers) {
      handler(err);
    }
  });

  async function invokeIfConnected(method: string, arg: string): Promise<void> {
    if (connection.state !== HubConnectionState.Connected) {
      return;
    }
    try {
      await connection.invoke(method, arg);
    } catch {
      // Non-authoritative push subscription failure is safe to ignore; reconnect resync recovers.
    }
  }

  return {
    async start(): Promise<void> {
      if (connection.state === HubConnectionState.Disconnected) {
        await connection.start();
      }
    },

    async stop(): Promise<void> {
      if (connection.state !== HubConnectionState.Disconnected) {
        await connection.stop();
      }
    },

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

    onAcquisitionUpdated(handler) {
      connection.on('AcquisitionUpdated', handler);
      return () => connection.off('AcquisitionUpdated', handler);
    },

    onSpectrumChunkStaged(handler) {
      connection.on('SpectrumChunkStaged', handler);
      return () => connection.off('SpectrumChunkStaged', handler);
    },

    onSystemStatusChanged(handler) {
      connection.on('SystemStatusChanged', handler);
      return () => connection.off('SystemStatusChanged', handler);
    },

    onReconnecting(handler) {
      reconnectingHandlers.add(handler);
      return () => reconnectingHandlers.delete(handler);
    },

    onReconnected(handler) {
      reconnectedHandlers.add(handler);
      return () => reconnectedHandlers.delete(handler);
    },

    onClose(handler) {
      closeHandlers.add(handler);
      return () => closeHandlers.delete(handler);
    },
  };
}
