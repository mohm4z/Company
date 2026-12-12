import { ErrorCodes } from './generated/errors/errorCodes';

/**
 * The generated error codes of every catalog (`ErrorCodes.Sales.Customer.Email.Taken` → `BUS-SAL-0001`), re-exported so
 * features and the app can compare codes without importing generated runtime code (06-FRONTEND §4).
 */
export { ErrorCodes };
export type { ErrorCode } from './generated/errors/errorCodes';

/**
 * One entry of a problem's `details` (docs/plans/ERROR-HANDLING-PLAN.md §6): the numbered code (`BUS-SAL-0001`), the
 * request property it belongs to (PascalCase, as in the request; absent when none) and its message's placeholder values.
 */
export interface ProblemDetailEntry {
  code: string;
  field?: string;
  params?: Record<string, unknown>;
}

/**
 * RFC 9457 problem returned by the backend: every non-2xx answer of every host (Constitution 5.6). `codes` and `errors`
 * are the members the screens read today; `details` is the standard one (phase E6 moves the screens onto it).
 */
export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  /** The bare 32-hex W3C trace id of the request (every problem the backend returns). */
  traceId?: string;
  /** Short error reference (`7K3Q-9XMA`), only on 5xx answers: the server logged the failure under it. */
  errorId?: string;
  /** Field → English messages (400 / 409 / 422); a message for no field is under the key ''. */
  errors?: Record<string, string[]>;
  /** Every code of the answer (`SYS-PLT-0002`, ...; services not yet migrated still answer older codes). */
  codes?: string[];
  /** One entry per error: code, field, params. */
  details?: ProblemDetailEntry[];
  /** Other extension members (e.g. `lockedUntilUtc`). */
  [extension: string]: unknown;
}

export class ApiError extends Error {
  readonly status: number;
  readonly problem: ProblemDetails;
  /** The request's trace id: the server's (from the problem), else the one the client sent. */
  readonly traceId: string | null;
  /** The server's error reference; only 5xx answers have one. */
  readonly errorId: string | null;
  /** The answer's `Retry-After`, in milliseconds; null without one. */
  readonly retryAfterMs: number | null;

  constructor(status: number, problem: ProblemDetails, sentTraceId: string | null, retryAfterMs: number | null = null) {
    super(problem.title ?? problem.detail ?? `Request failed with status ${status}`);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
    this.traceId = problem.traceId ?? sentTraceId;
    this.errorId = problem.errorId ?? null;
    this.retryAfterMs = retryAfterMs;
  }

  /** 5xx: the server (or the gateway) failed. The user gets a reference; 4xx answers are not errors (L8). */
  get isServerError() {
    return this.status >= 500;
  }

  get isUnauthorized() {
    return this.status === 401;
  }

  get isForbidden() {
    return this.status === 403;
  }

  get isNotFound() {
    return this.status === 404;
  }

  /** Every code of the answer, from `codes` and `details` (an answer may carry either during the migration). */
  get codes(): string[] {
    return problemCodes(this.problem);
  }

  /** The answer's `details`; empty when it has none. */
  get details(): ProblemDetailEntry[] {
    return Array.isArray(this.problem.details) ? this.problem.details : [];
  }

  /** Field errors keyed by camelCase field name, ready for react-hook-form `setError`. */
  get fieldErrors(): Record<string, string> {
    const result: Record<string, string> = {};
    for (const [field, messages] of Object.entries(this.problem.errors ?? {})) {
      const name = field.charAt(0).toLowerCase() + field.slice(1);
      if (messages[0]) result[name] = messages[0];
    }
    return result;
  }
}

/**
 * Network failure, CORS, or the request never got a response. `traceId` is the one the client sent, for developers
 * only: a request that never arrived left no log, so it is not shown to the user.
 */
export class NetworkError extends Error {
  readonly traceId: string | null;

  constructor(cause: unknown, traceId: string | null = null) {
    super('Network request failed', { cause });
    this.name = 'NetworkError';
    this.traceId = traceId;
  }
}

export const isApiError = (error: unknown): error is ApiError => error instanceof ApiError;

/** Every code of a problem: `codes`, then the codes of `details` that `codes` does not list, without repeats. */
export function problemCodes(problem: ProblemDetails): string[] {
  const codes = Array.isArray(problem.codes) ? problem.codes.filter((c): c is string => typeof c === 'string') : [];
  const fromDetails = Array.isArray(problem.details)
    ? problem.details.map((d) => d?.code).filter((c): c is string => typeof c === 'string')
    : [];
  return [...new Set([...codes, ...fromDetails])];
}

/** Error code of a save refused because the record changed since it was read (round-2 B-01): `SYS-PLT-0002`. */
export const CONCURRENCY_CONFLICT_CODE = ErrorCodes.Platform.Concurrency.Conflict;

/**
 * 409 because someone else saved the record after this form loaded it (the `version` sent is no longer current). The
 * answer is to reload the record, not to fix a field.
 */
export const isConcurrencyConflict = (error: unknown): boolean =>
  isApiError(error) && error.status === 409 && error.codes.includes(CONCURRENCY_CONFLICT_CODE);

/**
 * Error code of the 409 an `Idempotency-Key` gets while a request with that key is still running (`SYS-PLT-0004`,
 * backend BB.Web `PlatformProblems.IdempotencyInProgress`). Not a refusal: send the same request with the same key after
 * `Retry-After`.
 */
export const IDEMPOTENCY_IN_PROGRESS_CODE = ErrorCodes.Platform.Idempotency.InProgress;

/** 409 `SYS-PLT-0004`: the first request with this key has not finished yet. */
export const isIdempotencyInProgress = (error: unknown): error is ApiError =>
  isApiError(error) && error.status === 409 && error.codes.includes(IDEMPOTENCY_IN_PROGRESS_CODE);

/** `Retry-After` (delay in seconds, or an HTTP date) in milliseconds; null when absent or unreadable. */
export function parseRetryAfter(value: string | null, now: number = Date.now()): number | null {
  if (!value) return null;
  const trimmed = value.trim();
  if (/^\d+$/.test(trimmed)) return Number(trimmed) * 1000;
  const date = Date.parse(trimmed);
  return Number.isNaN(date) ? null : Math.max(0, date - now);
}

export async function toApiError(response: Response, sentTraceId: string | null): Promise<ApiError> {
  let problem: ProblemDetails = { status: response.status, title: response.statusText || undefined };
  const contentType = response.headers.get('content-type') ?? '';
  if (contentType.includes('json')) {
    try {
      problem = { ...problem, ...((await response.json()) as ProblemDetails) };
    } catch {
      // Body was not valid JSON; keep the status-only problem.
    }
  }
  return new ApiError(response.status, problem, sentTraceId, parseRetryAfter(response.headers.get('Retry-After')));
}

/** Known error code → the form field it belongs to and the i18n key of its message. */
export type ErrorCodeMap = Readonly<Record<string, readonly [field: string, messageKey: string]>>;

/**
 * Field errors of a failed save, for react-hook-form: the server's messages keyed by camelCase field, where an error
 * code listed in `known` is replaced by its i18n key on its field (the server's text is English only). Undefined when
 * the error is not an API error. A message for no field is under the key ''. Codes come from `codes` and `details`.
 */
export function fieldErrorsFor(error: unknown, known: ErrorCodeMap): Record<string, string> | undefined {
  if (!isApiError(error)) return undefined;
  const result = { ...error.fieldErrors };
  for (const code of error.codes) {
    const match = known[code];
    if (match) result[match[0]] = match[1];
  }
  return result;
}
