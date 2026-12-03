import {
  HttpTransportType,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from '@microsoft/signalr';

export type SignalRConnectionState =
  | 'connecting'
  | 'connected'
  | 'reconnecting'
  | 'disconnected';

export function createSignalRConnection(hubUrl: string) {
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

    invokeIfConnected,

    on<T>(event: string, handler: (message: T) => void): () => void {
      connection.on(event, handler);
      return () => connection.off(event, handler);
    },

    onReconnecting(handler: (error?: Error) => void) {
      reconnectingHandlers.add(handler);
      return () => reconnectingHandlers.delete(handler);
    },

    onReconnected(handler: (connectionId?: string) => void) {
      reconnectedHandlers.add(handler);
      return () => reconnectedHandlers.delete(handler);
    },

    onClose(handler: (error?: Error) => void) {
      closeHandlers.add(handler);
      return () => closeHandlers.delete(handler);
    },
  };
}
