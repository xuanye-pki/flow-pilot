import {
  HttpTransportType,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from '@microsoft/signalr';
import {
  DEFAULT_DESKTOP_SERVER_ORIGIN,
  getDesktopServerOrigin,
  isWailsHostLocation,
  parseLoopbackOrigin,
} from '../http/desktopRuntime';

export type SignalRConnectionState =
  | 'connecting'
  | 'connected'
  | 'reconnecting'
  | 'disconnected';

export interface SignalRTarget {
  url: string;
  skipNegotiation: boolean;
}

export function resolveSignalRTarget(
  hubUrl: string,
  location?: Pick<Location, 'search' | 'hostname'>,
  desktopOrigin?: string | null,
): SignalRTarget {
  if (/^(?:https?|wss?):/i.test(hubUrl)) {
    return { url: hubUrl, skipNegotiation: false };
  }

  const loc = location ?? (typeof window !== 'undefined' ? window.location : undefined);
  if (loc && isWailsHostLocation(loc)) {
    const candidate = desktopOrigin === undefined ? getDesktopServerOrigin() : desktopOrigin;
    const origin = parseLoopbackOrigin(candidate) ?? DEFAULT_DESKTOP_SERVER_ORIGIN;
    return {
      url: new URL(hubUrl, origin).href,
      skipNegotiation: true,
    };
  }

  return { url: hubUrl, skipNegotiation: false };
}

export function createSignalRConnection(hubUrl: string) {
  const target = resolveSignalRTarget(hubUrl);
  const connection: HubConnection = new HubConnectionBuilder()
    .withUrl(target.url, {
      transport: HttpTransportType.WebSockets,
      ...(target.skipNegotiation ? { skipNegotiation: true } : {}),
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
