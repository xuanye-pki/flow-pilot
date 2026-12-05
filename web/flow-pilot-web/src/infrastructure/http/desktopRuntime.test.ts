import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  DEFAULT_DESKTOP_SERVER_ORIGIN,
  DESKTOP_CONFIG_PATH,
  getDesktopServerOrigin,
  initializeDesktopRuntime,
  isWailsHostLocation,
  parseLoopbackOrigin,
  setDesktopServerOrigin,
} from './desktopRuntime';

describe('infrastructure/http desktopRuntime', () => {
  afterEach(() => {
    setDesktopServerOrigin(null);
  });

  it('identifies only the Wails desktop host route', () => {
    expect(isWailsHostLocation(new URL('http://127.0.0.1:5173/?host=wails'))).toBe(false);
    expect(isWailsHostLocation(new URL('http://wails.localhost:5173/?demo=workflow'))).toBe(false);
    expect(isWailsHostLocation(new URL('http://wails.localhost:5173/?host=wails'))).toBe(true);
  });

  it('validates loopback origins strictly', () => {
    expect(parseLoopbackOrigin('http://127.0.0.1:5100')).toBe('http://127.0.0.1:5100');
    expect(parseLoopbackOrigin('http://localhost:5200/')).toBe('http://localhost:5200');
    expect(parseLoopbackOrigin('https://[::1]:5443')).toBe('https://[::1]:5443');

    expect(parseLoopbackOrigin('')).toBeNull();
    expect(parseLoopbackOrigin('http://example.com:5100')).toBeNull();
    expect(parseLoopbackOrigin('ws://127.0.0.1:5100')).toBeNull();
    expect(parseLoopbackOrigin('http://user:pass@127.0.0.1:5100')).toBeNull();
    expect(parseLoopbackOrigin('http://127.0.0.1:5100/api')).toBeNull();
    expect(parseLoopbackOrigin('http://127.0.0.1:5100?x=1')).toBeNull();
  });

  it('skips fetching desktop config outside Wails windows', async () => {
    setDesktopServerOrigin('http://127.0.0.1:5199');
    const fetchImpl = vi.fn<typeof fetch>();

    const origin = await initializeDesktopRuntime(new URL('http://127.0.0.1:5173/'), fetchImpl);

    expect(origin).toBeNull();
    expect(getDesktopServerOrigin()).toBeNull();
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it('loads configured loopback origin from the Wails desktop host', async () => {
    const fetchImpl = vi.fn<typeof fetch>(async (input) => {
      expect(input).toBe(DESKTOP_CONFIG_PATH);
      return Response.json({ serverOrigin: 'http://127.0.0.1:5188' });
    });

    const origin = await initializeDesktopRuntime(new URL('http://wails.localhost:5173/?host=wails'), fetchImpl);

    expect(origin).toBe('http://127.0.0.1:5188');
    expect(getDesktopServerOrigin()).toBe('http://127.0.0.1:5188');
    expect(fetchImpl).toHaveBeenCalledOnce();
  });

  it('falls back to default loopback origin when desktop config fails or returns non-loopback', async () => {
    const nonLoopbackFetch = vi.fn<typeof fetch>(async () => Response.json({ serverOrigin: 'https://evil.example' }));
    expect(await initializeDesktopRuntime(new URL('http://wails.localhost:5173/?host=wails'), nonLoopbackFetch)).toBe(
      DEFAULT_DESKTOP_SERVER_ORIGIN,
    );

    const failingFetch = vi.fn<typeof fetch>(async () => {
      throw new TypeError('network error');
    });
    expect(await initializeDesktopRuntime(new URL('http://wails.localhost:5173/?host=wails'), failingFetch)).toBe(
      DEFAULT_DESKTOP_SERVER_ORIGIN,
    );
    expect(getDesktopServerOrigin()).toBe(DEFAULT_DESKTOP_SERVER_ORIGIN);
  });
});
