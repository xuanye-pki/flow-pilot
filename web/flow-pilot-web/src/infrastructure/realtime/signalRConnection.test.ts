// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';

const withUrlSpy = vi.hoisted(() => vi.fn());

vi.mock('@microsoft/signalr', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@microsoft/signalr')>();
  class MockHubConnectionBuilder {
    withUrl(url: string, options: unknown) {
      withUrlSpy(url, options);
      return this;
    }
    withAutomaticReconnect() {
      return this;
    }
    configureLogging() {
      return this;
    }
    build() {
      return {
        state: actual.HubConnectionState.Disconnected,
        onreconnecting: vi.fn(),
        onreconnected: vi.fn(),
        onclose: vi.fn(),
        on: vi.fn(),
        off: vi.fn(),
        start: vi.fn(async () => {}),
        stop: vi.fn(async () => {}),
        invoke: vi.fn(async () => {}),
      };
    }
  }
  return {
    ...actual,
    HubConnectionBuilder: MockHubConnectionBuilder,
  };
});

import { HttpTransportType } from '@microsoft/signalr';
import { setDesktopServerOrigin } from '../http/desktopRuntime';
import { createSignalRConnection, resolveSignalRTarget } from './signalRConnection';

const originalLocation = window.location;

describe('infrastructure/realtime signalRConnection', () => {
  afterEach(() => {
    setDesktopServerOrigin(null);
    withUrlSpy.mockClear();
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: originalLocation,
    });
  });

  it('keeps relative hub URL and negotiation in browser and demo modes', () => {
    expect(resolveSignalRTarget('/hubs/acquisitions', new URL('http://127.0.0.1:5173/'))).toEqual({
      url: '/hubs/acquisitions',
      skipNegotiation: false,
    });
    expect(resolveSignalRTarget('/hubs/acquisitions', new URL('http://wails.localhost:5173/?demo=workflow'))).toEqual({
      url: '/hubs/acquisitions',
      skipNegotiation: false,
    });
  });

  it('routes Wails relative hub URLs to loopback Server WebSocket with skipNegotiation', () => {
    expect(resolveSignalRTarget('/hubs/acquisitions', new URL('http://wails.localhost:5173/?host=wails'), null)).toEqual({
      url: 'http://127.0.0.1:5100/hubs/acquisitions',
      skipNegotiation: true,
    });

    setDesktopServerOrigin('http://127.0.0.1:5199');
    expect(resolveSignalRTarget('/hubs/acquisitions', new URL('http://wails.localhost:5173/?host=wails'))).toEqual({
      url: 'http://127.0.0.1:5199/hubs/acquisitions',
      skipNegotiation: true,
    });
  });

  it('preserves explicit absolute hub URLs unchanged', () => {
    expect(
      resolveSignalRTarget('http://127.0.0.1:5200/hubs/acquisitions', new URL('http://wails.localhost:5173/?host=wails')),
    ).toEqual({
      url: 'http://127.0.0.1:5200/hubs/acquisitions',
      skipNegotiation: false,
    });
  });

  it('configures HubConnectionBuilder according to runtime host', () => {
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: new URL('http://127.0.0.1:5173/'),
    });
    createSignalRConnection('/hubs/acquisitions');
    expect(withUrlSpy).toHaveBeenLastCalledWith('/hubs/acquisitions', {
      transport: HttpTransportType.WebSockets,
    });

    Object.defineProperty(window, 'location', {
      configurable: true,
      value: new URL('http://wails.localhost:5173/?host=wails'),
    });
    setDesktopServerOrigin('http://127.0.0.1:5100');
    createSignalRConnection('/hubs/acquisitions');
    expect(withUrlSpy).toHaveBeenLastCalledWith('http://127.0.0.1:5100/hubs/acquisitions', {
      transport: HttpTransportType.WebSockets,
      skipNegotiation: true,
    });
  });
});
