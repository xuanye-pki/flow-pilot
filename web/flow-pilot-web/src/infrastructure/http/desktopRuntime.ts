export const DESKTOP_CONFIG_PATH = '/__flowpilot_desktop__/config.json';
export const DEFAULT_DESKTOP_SERVER_ORIGIN = 'http://127.0.0.1:5100';

const LOOPBACK_HOSTS = new Set(['127.0.0.1', 'localhost', '[::1]', '::1']);

let desktopServerOrigin: string | null = null;

export function isWailsHostLocation(location: Pick<Location, 'search' | 'hostname'>): boolean {
  return location.hostname === 'wails.localhost' && new URLSearchParams(location.search).get('host') === 'wails';
}

export function parseLoopbackOrigin(value: unknown): string | null {
  if (typeof value !== 'string') {
    return null;
  }
  const trimmed = value.trim();
  if (!trimmed) {
    return null;
  }

  let parsed: URL;
  try {
    parsed = new URL(trimmed);
  } catch {
    return null;
  }

  if (
    !['http:', 'https:'].includes(parsed.protocol) ||
    parsed.username ||
    parsed.password ||
    parsed.search ||
    parsed.hash ||
    parsed.pathname !== '/' ||
    !LOOPBACK_HOSTS.has(parsed.hostname.toLowerCase())
  ) {
    return null;
  }

  return parsed.origin;
}

export function getDesktopServerOrigin(): string | null {
  return desktopServerOrigin;
}

export function setDesktopServerOrigin(origin: string | null): void {
  if (origin === null) {
    desktopServerOrigin = null;
    return;
  }
  const parsed = parseLoopbackOrigin(origin);
  if (!parsed) {
    throw new Error('Invalid desktop server origin');
  }
  desktopServerOrigin = parsed;
}

export async function initializeDesktopRuntime(
  location?: Pick<Location, 'search' | 'hostname'>,
  fetchImpl?: typeof fetch,
): Promise<string | null> {
  const loc = location ?? (typeof window !== 'undefined' ? window.location : undefined);
  if (!loc || !isWailsHostLocation(loc)) {
    desktopServerOrigin = null;
    return null;
  }

  const doFetch = fetchImpl ?? (typeof globalThis.fetch === 'function' ? globalThis.fetch.bind(globalThis) : undefined);
  if (!doFetch) {
    desktopServerOrigin = DEFAULT_DESKTOP_SERVER_ORIGIN;
    return desktopServerOrigin;
  }

  try {
    const signal =
      typeof AbortSignal !== 'undefined' && typeof AbortSignal.timeout === 'function'
        ? AbortSignal.timeout(3000)
        : undefined;
    const response = await doFetch(DESKTOP_CONFIG_PATH, {
      cache: 'no-store',
      ...(signal ? { signal } : {}),
    });
    if (response.ok) {
      const payload = (await response.json()) as { serverOrigin?: unknown } | null;
      const origin = parseLoopbackOrigin(payload?.serverOrigin);
      if (origin) {
        desktopServerOrigin = origin;
        return origin;
      }
    }
  } catch {
    // Fall back to the standard local Flow Pilot Server loopback endpoint.
  }

  desktopServerOrigin = DEFAULT_DESKTOP_SERVER_ORIGIN;
  return desktopServerOrigin;
}
