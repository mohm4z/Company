import { ERRORS_NAMESPACE, i18n } from '../i18n/config';
import { ErrorCodes } from './generated/errors/errorCodes';

/**
 * The generated error codes of every catalog (`ErrorCodes.Sales.Customer.Email.Taken` → `BUS-SAL-0001`), re-exported so
 * features and the app can compare codes without importing generated runtime code (.factory/rules-details/code/frontend.md §4).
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
 * RFC 9457 problem returned by the backend: every non-2xx answer of every host (Code rule 5.6). The screens read
 * `details` (code, field, params) and show each code's catalog message in the user's language (`fieldErrorsFor`,
 * `problemMessage`); `detail` and `errors` are English, for developers and logs, and `detail` is shown only for a code
 * this build does not know (docs/plans/ERROR-HANDLING-PLAN.md §9).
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
  /** Field → English messages (400 / 409 / 422). Not read: the screens show the catalog message of each code. */
  errors?: Record<string, string[]>;
  /** Every code of the answer (`SYS-PLT-0002`, ...). Read only when an answer has no `details` (see `problemCodes`). */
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

  /** Every code of the answer, in the order of `details` (see `problemCodes`). */
  get codes(): string[] {
    return problemCodes(this.problem);
  }

  /** The answer's `details` (entries without a code left out); empty when it has none. */
  get details(): ProblemDetailEntry[] {
    return detailEntries(this.problem);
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

/** The well-formed entries of a problem's `details`; empty when it has none. */
function detailEntries(problem: ProblemDetails): ProblemDetailEntry[] {
  return Array.isArray(problem.details) ? problem.details.filter((d): d is ProblemDetailEntry => typeof d?.code === 'string') : [];
}

/**
 * Every code of a problem, without repeats: the codes of `details`. `codes` is read only for an answer without
 * `details`: every answer of the building blocks has both (Code rule 5.6), but `codes` stays in the contract, so an
 * answer made before `details` existed (an idempotent answer replayed from the store) still has its code.
 */
export function problemCodes(problem: ProblemDetails): string[] {
  const fromDetails = detailEntries(problem).map((d) => d.code);
  if (fromDetails.length > 0) return [...new Set(fromDetails)];
  return Array.isArray(problem.codes) ? [...new Set(problem.codes.filter((c): c is string => typeof c === 'string'))] : [];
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


/**
 * The catalog message of an error code in the current language, its `{{name}}` placeholders filled from `params`
 * (namespace `errors`, generated from the backend's catalogs). Null for a code this build does not know: a newer
 * backend may answer one; the caller then shows the answer's English `detail`.
 */
export function errorCodeMessage(code: string, params?: Record<string, unknown>, lng?: string): string | null {
  const key = `${ERRORS_NAMESPACE}:${code}`;
  // `replace` keeps the values apart from i18next's own options, so a placeholder never acts as `count`, `lng`, ...
  return i18n.exists(key, { lng }) ? i18n.t(key, { lng, replace: params ?? {} }) : null;
}

/** The statuses whose answer is about the form (Code rule 5.6: they carry every error and its field). */
const FORM_STATUSES: ReadonlySet<number> = new Set([400, 409, 422]);

/** `Email` → `email`, `input.batchSize` → `input.batchSize`: the request property as a react-hook-form path. */
const toFormField = (field: string) => field.charAt(0).toLowerCase() + field.slice(1);

/** One entry's message: its catalog message, else (unknown code) the answer's English `detail`, else by status. */
function entryMessage(entry: ProblemDetailEntry, error: ApiError, lng: string | undefined): string {
  return errorCodeMessage(entry.code, entry.params, lng) ?? error.problem.detail ?? statusMessage(error.status, lng);
}

/**
 * The messages of a failed save for a form, keyed by camelCase field (`setError(field, { type: 'server', message })`);
 * an error tied to no field is under the key '' (the form's general error). Each message is the catalog message of
 * the entry's code in the user's language, with its params; for a code this build does not know, the English
 * `detail`. The first error of a field wins.
 *
 * Undefined when the failure is not about the form: not an API error, a status other than 400 / 409 / 422, or a stale
 * save (`409 SYS-PLT-0002`, no field's fault): show those with `<ErrorAlert>` (`problemMessage`).
 *
 * `lng`: the language to write in, default the current one. A page passes `i18n.language` (and lists it in its
 * `useMemo` dependencies) so the messages follow a change of language.
 */
export function fieldErrorsFor(error: unknown, lng?: string): Record<string, string> | undefined {
  if (!isApiError(error) || !FORM_STATUSES.has(error.status) || isConcurrencyConflict(error)) return undefined;
  const result: Record<string, string> = {};
  const entries = error.details;
  for (const entry of entries) {
    const field = entry.field ? toFormField(entry.field) : '';
    result[field] ??= entryMessage(entry, error, lng);
  }
  if (entries.length === 0) result[''] = problemMessage(error, lng) ?? statusMessage(error.status, lng);
  return result;
}

/** True when `fieldErrorsFor` found a message for at least one field (not only the general one). */
export const hasFieldErrors = (errors: Record<string, string> | undefined): boolean =>
  Boolean(errors && Object.keys(errors).some((key) => key !== ''));

/** The message of a status when the answer has no code this build knows and no `detail` (common `errors.status.*`). */
export function statusMessage(status: number, lng?: string): string {
  const key = `common:errors.status.${status}`;
  return i18n.t(i18n.exists(key, { lng }) ? key : 'common:errors.status.other', { lng });
}

/**
 * What to tell the user about a failure, in their language: the catalog message of the answer's first code, else
 * (unknown code) the English `detail`, else the message of the status; for a network failure, "cannot reach the
 * server". Null for anything else (a JavaScript error): the caller's title says what failed.
 */
export function problemMessage(error: unknown, lng?: string): string | null {
  if (error instanceof NetworkError) return i18n.t('common:errors.network', { lng });
  if (!isApiError(error)) return null;
  const [first] = error.details;
  if (first) return entryMessage(first, error, lng);
  const [code] = error.codes;
  return (code && errorCodeMessage(code, undefined, lng)) ?? error.problem.detail ?? statusMessage(error.status, lng);
}
