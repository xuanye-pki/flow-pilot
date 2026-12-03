export class ApiError extends Error {
  readonly status: number;
  readonly code: string;

  constructor(status: number, code: string, message: string) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
  }
}

interface RawErrorBody {
  code?: string;
  message?: string;
  title?: string;
  detail?: string;
}

export async function parseErrorResponse(response: Response): Promise<ApiError> {
  try {
    const body = (await response.json()) as RawErrorBody;
    const code = body.code ?? body.title ?? `HTTP_${response.status}`;
    const message = body.message ?? body.detail ?? response.statusText ?? 'Request failed';
    return new ApiError(response.status, code, message);
  } catch {
    return new ApiError(response.status, `HTTP_${response.status}`, response.statusText || 'Request failed');
  }
}

export function createJsonRequester(fetchImpl: typeof fetch) {
  return async function requestJson<T>(url: string, init?: RequestInit): Promise<T> {
    const response = await fetchImpl(url, {
      cache: 'no-store',
      ...init,
      headers: {
        'Content-Type': 'application/json',
        ...(init?.headers ?? {}),
      },
    });

    if (!response.ok) {
      throw await parseErrorResponse(response);
    }

    return (await response.json()) as T;
  };
}
