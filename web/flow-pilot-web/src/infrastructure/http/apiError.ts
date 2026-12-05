export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  code?: string;
  message?: string;
  traceId?: string;
  errors?: Record<string, string[]>;
  extensions?: Readonly<Record<string, unknown>>;
}

export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly problem?: ProblemDetails;
  readonly requestId?: string;
  readonly retryAfter?: string;

  constructor(
    status: number,
    code: string,
    message: string,
    problem?: ProblemDetails,
    requestId?: string,
    retryAfter?: string,
  ) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.problem = problem;
    this.requestId = requestId;
    this.retryAfter = retryAfter;
  }
}

export class TransportError extends Error {
  readonly kind: 'network' | 'timeout' | 'aborted' | 'unexpected';
  override readonly cause: unknown;

  constructor(kind: 'network' | 'timeout' | 'aborted' | 'unexpected', cause: unknown) {
    super(kind);
    this.name = 'TransportError';
    this.kind = kind;
    this.cause = cause;
  }
}

export class ProtocolError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ProtocolError';
  }
}

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

export function readProblem(value: unknown): ProblemDetails | undefined {
  if (!isRecord(value)) return undefined;
  const { type, title, status, detail, instance, code, message, traceId, errors: rawErrors, ...extensions } = value;
  const str = (field: unknown) => (typeof field === 'string' ? field : undefined);
  const errors: Record<string, string[]> = Object.create(null);
  if (isRecord(rawErrors)) {
    for (const [key, messages] of Object.entries(rawErrors)) {
      if (Array.isArray(messages) && messages.every((item) => typeof item === 'string')) {
        errors[key] = messages;
      }
    }
  }

  return {
    type: str(type),
    title: str(title),
    status: typeof status === 'number' ? status : undefined,
    detail: str(detail),
    instance: str(instance),
    code: str(code),
    message: str(message),
    traceId: str(traceId),
    errors: Object.keys(errors).length > 0 ? errors : undefined,
    ...(Object.keys(extensions).length > 0 ? { extensions } : {}),
  };
}

export async function createApiErrorFromResponse(response: Response): Promise<ApiError> {
  let problem: ProblemDetails | undefined;
  const contentType = response.headers.get('content-type') ?? '';
  if (/\bapplication\/(?:problem\+)?json\b/i.test(contentType)) {
    try {
      problem = readProblem(await response.json());
    } catch (err) {
      if (!(err instanceof SyntaxError)) {
        throw err;
      }
      // Preserve HTTP status even if JSON error payload is empty or malformed.
    }
  } else {
    void response.body?.cancel().catch(() => undefined);
  }

  const code = problem?.code ?? problem?.title ?? `HTTP_${response.status}`;
  const message = problem?.message ?? problem?.detail ?? (response.statusText || `HTTP ${response.status}`);
  return new ApiError(
    response.status,
    code,
    message,
    problem,
    response.headers.get('X-Request-Id') ?? undefined,
    response.headers.get('Retry-After') ?? undefined,
  );
}

export function requireData<T>(data: T | undefined): T {
  if (data === undefined) {
    throw new ProtocolError('Expected response body');
  }
  return data;
}
