import { tokenStorage } from '@shared/auth/tokenStorage';
import { env } from '@shared/config/env';
import { NetworkError, toApiError } from './problemDetails';

/**
 * The single HTTP client. Every backend call goes through here (generated clients use it as
 * their orval mutator). Adds base URL, Authorization, the W3C `traceparent` that starts the call's
 * trace (docs/plans/LOGGING-PLAN.md §10), and turns failures into typed errors. The only reader of
 * tokenStorage outside app/auth.
 *
 * Silent refresh: when the access token is missing or about to expire, or the first answer is 401,
 * the session refresher registered by app/auth (POST /bff/auth/refresh) runs once and the request
 * is sent (again) with the new token. Only one refresh runs at a time: Web.Bff and Identity treat
 * a second use of the same refresh token as theft and end the session.
 *
 * A refresh that fails for a passing reason (503: Identity or Web.Bff's coordination store unavailable; network error)
 * does not end the session: the request fails with that error (React Query retries 5xx and network errors) and the next
 * call refreshes again. Only a refresh answered 401 signs the user out.
 */

/** W3C trace context header. The browser starts the trace; Web.Bff and the services continue it. */
export const TRACEPARENT_HEADER = 'traceparent';

type UnauthorizedListener = () => void;
const unauthorizedListeners = new Set<UnauthorizedListener>();

/** app/auth subscribes here to send the user back to login on 401. Returns an unsubscribe function. */
export function onUnauthorized(listener: UnauthorizedListener): () => void {
  unauthorizedListeners.add(listener);
  return () => unauthorizedListeners.delete(listener);
}

type ForbiddenListener = () => void;
const forbiddenListeners = new Set<ForbiddenListener>();

/**
 * app/auth subscribes here to re-read the user's permissions on 403: a role taken away by an administrator reaches the
 * services within about a second, and the screens follow on the next refused call. Returns an unsubscribe function.
 */
export function onForbidden(listener: ForbiddenListener): () => void {
  forbiddenListeners.add(listener);
  return () => forbiddenListeners.delete(listener);
}

/**
 * Gets a new access token and saves it in tokenStorage. Resolves false when the session is over (401); rejects when the
 * refresh failed for a passing reason (503, network): the session may still be valid.
 */
export type SessionRefresher = () => Promise<boolean>;

let sessionRefresher: SessionRefresher | null = null;
let refreshInFlight: Promise<boolean> | null = null;

/** app/auth registers how to refresh the session (it owns the /bff/auth contract). Returns an unregister function. */
export function setSessionRefresher(refresher: SessionRefresher): () => void {
  sessionRefresher = refresher;
  return () => {
    if (sessionRefresher === refresher) sessionRefresher = null;
  };
}

/**
 * Single-flight: callers that arrive while a refresh runs share its result. Resolves false when the session is over;
 * rejects with the refresher's error when it failed for a passing reason (the session is kept, try again later).
 */
export function refreshSession(): Promise<boolean> {
  if (!sessionRefresher) return Promise.resolve(false);
  refreshInFlight ??= sessionRefresher().finally(() => {
    refreshInFlight = null;
  });
  return refreshInFlight;
}

function randomHex(bytes: number): string {
  const values = crypto.getRandomValues(new Uint8Array(bytes));
  return Array.from(values, (value) => value.toString(16).padStart(2, '0')).join('');
}

/** 32 random hex characters, never all zeros (invalid in W3C trace context). */
function randomId(bytes: number): string {
  let id = randomHex(bytes);
  while (/^0+$/.test(id)) id = randomHex(bytes);
  return id;
}

export const newTraceId = () => randomId(16);

/** `00-<trace id>-<new span id>-01`: version 00, sampled. Each attempt of a call is a new span of the same trace. */
export const traceParent = (traceId: string) => `00-${traceId}-${randomId(8)}-01`;

let lastTrace: string | null = null;

/**
 * The trace id of the last API call started on this page, or null before the first one. A browser error report
 * carries it (`lastTraceId`), so support can open the request story of what the user did just before the error.
 */
export const lastTraceId = () => lastTrace;

export interface HttpRequestOptions extends RequestInit {
  /** Skip the Authorization header (public endpoints). */
  anonymous?: boolean;
}

/**
 * A valid access token, refreshed first (single-flight) when missing or about to expire; null when the session is
 * over. Rejects when the refresh failed for a passing reason (503, network). Also the realtime connection's
 * `accessTokenFactory` (a rejection fails that attempt, which is retried): there is no second refresh path.
 */
export async function accessToken(): Promise<string | null> {
  // tokenStorage.get() returns null for a token that expires within 30 s: refresh before it does.
  const token = (await tokenStorage.get()) ?? ((await refreshSession()) ? await tokenStorage.get() : null);
  return token?.accessToken ?? null;
}

async function send(url: string, options: HttpRequestOptions = {}, traceId = newTraceId(), isRetry = false): Promise<Response> {
  const { anonymous, ...init } = options;
  lastTrace = traceId;
  const headers = new Headers(init.headers);
  headers.set(TRACEPARENT_HEADER, traceParent(traceId));
  headers.set('Accept', 'application/json, application/problem+json');
  if (init.body && !(init.body instanceof FormData) && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  const token = anonymous ? null : await accessToken();
  if (token) headers.set('Authorization', `Bearer ${token}`);

  let response: Response;
  try {
    response = await fetch(url, { ...init, headers });
  } catch (error) {
    if (error instanceof DOMException && error.name === 'AbortError') throw error;
    throw new NetworkError(error, traceId);
  }

  if (response.status === 401 && !anonymous) {
    // First 401: the token may have been revoked or expired on the way. Refresh once and retry once. A refresh that
    // fails for a passing reason (503, network) rejects here: the call fails with that error and the session is kept.
    if (!isRetry) {
      await tokenStorage.clear();
      // Same trace, new span: the refused attempt and the retry are one user action.
      if (await refreshSession()) return send(url, options, traceId, true);
    }
    await tokenStorage.clear();
    unauthorizedListeners.forEach((listener) => listener());
  }

  if (response.status === 403 && !anonymous) forbiddenListeners.forEach((listener) => listener());

  if (!response.ok) {
    throw await toApiError(response, traceId);
  }
  return response;
}

/**
 * For reports about the app itself (browser errors, docs/plans/LOGGING-PLAN.md §10): sent once, with the session's access
 * token and a new `traceparent`, and only when there is a session. Never retried, never refreshed after a 401, and a
 * 401 / 403 answer does not end the session or re-read the permissions. Resolves true when the server accepted it;
 * never rejects, so a failed report cannot become an error of its own.
 */
export async function sendWithSession(url: string, init: RequestInit): Promise<boolean> {
  try {
    const token = await accessToken();
    if (!token) return false;
    const headers = new Headers(init.headers);
    headers.set(TRACEPARENT_HEADER, traceParent(newTraceId()));
    headers.set('Authorization', `Bearer ${token}`);
    if (init.body && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json');
    const response = await fetch(url, { ...init, headers });
    return response.ok;
  } catch {
    return false;
  }
}

async function readBody<T>(response: Response): Promise<T> {
  if (response.status === 204 || response.headers.get('content-length') === '0') return undefined as T;
  const contentType = response.headers.get('content-type') ?? '';
  return (contentType.includes('json') ? await response.json() : await response.text()) as T;
}

/** For calls outside the API gateway prefix (e.g. app/auth against /bff/auth). */
export async function httpRequestAbsolute<T>(url: string, options?: HttpRequestOptions): Promise<T> {
  return readBody<T>(await send(url, options));
}

/**
 * orval mutator. `path` is service-relative (e.g. `/sales/orders?page=1`); the API base URL is added here.
 */
export async function httpRequest<T>(path: string, options?: RequestInit): Promise<T> {
  return httpRequestAbsolute<T>(`${env.apiBaseUrl}${path}`, options);
}

export default httpRequest;
