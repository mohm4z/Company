import { lastTraceId, sendWithSession } from '@shared/api/httpClient';
import { ApiError, NetworkError } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';

/**
 * Browser errors (docs/plans/LOGGING-PLAN.md §10 "Browser errors", B1–B7): JavaScript errors of signed-in users are sent to
 * Web.Bff (`POST /bff/client-errors`), which writes them as `web-frontend` documents next to the server logs. Each
 * report gets an error id made here, in the same shape as the server's (`Q4MZ-81RD`), so the error page can show it at
 * once. Not sent: API errors (the server logged them), network errors, errors of other origins (browser extensions),
 * `ResizeObserver loop …` noise, anything while signed out. The same error is sent once per page load, at most 10
 * reports per page load, and a failed report is dropped: never retried, never reported.
 */

/** What caught the error: an error page (render or loader), a `window` `error` event, an unhandled rejection, a code chunk that failed to load. */
export type ClientErrorKind = 'render' | 'uncaught' | 'promise' | 'chunk-load';

/** Reports per page load (B6). Web.Bff also allows 30 a minute per user. */
export const MAX_REPORTS_PER_PAGE = 10;
const MAX_MESSAGE_LENGTH = 1_000;
const MAX_STACK_LENGTH = 8_000;
/** Web.Bff refuses bodies above 16 KB (413). */
const MAX_BODY_BYTES = 16 * 1024;

/** Crockford base32, as the server's `ErrorId` (no I, L, O, U). */
const ALPHABET = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';

/** 8 random characters (40 bits from `crypto.getRandomValues`) shown as `XXXX-XXXX`. */
export function newErrorId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(5));
  let bits = 0n;
  for (const byte of bytes) bits = (bits << 8n) | BigInt(byte);
  let id = '';
  for (let i = 7; i >= 0; i--) id += ALPHABET[Number((bits >> BigInt(i * 5)) & 31n)];
  return `${id.slice(0, 4)}-${id.slice(4)}`;
}

/** A route pattern from the paths of the matched routes: `['/', undefined, 'sales', 'customers', ':id']` → `/sales/customers/:id`. */
export function routePattern(paths: ReadonlyArray<string | undefined>): string | null {
  const segments = paths.flatMap((path) => (path ? path.split('/') : [])).filter(Boolean);
  return paths.length === 0 ? null : `/${segments.join('/')}`;
}

let signedIn = false;
let currentRoute: () => string | null = () => null;
let reportsSent = 0;
const idsByKey = new Map<string, string>();
let idsByError = new WeakMap<object, string>();

/** app/auth tells the reporter whether a user is signed in (B1): nothing is sent otherwise. */
export function setClientErrorSession(isSignedIn: boolean): void {
  signedIn = isSignedIn;
}

/** app/router tells the reporter how to read the current route pattern. */
export function setClientErrorRoute(resolver: () => string | null): void {
  currentRoute = resolver;
}

interface ErrorDetails {
  type: string;
  message: string;
  stack: string | null;
}

function detailsOf(error: unknown): ErrorDetails {
  if (error instanceof Error) {
    return { type: error.name || 'Error', message: error.message, stack: error.stack ?? null };
  }
  if (typeof error === 'string') return { type: 'Error', message: error, stack: null };
  let message: string;
  try {
    message = JSON.stringify(error) ?? String(error);
  } catch {
    message = String(error);
  }
  return { type: typeof error, message, stack: null };
}

/** The first line of the stack that names a place in the code ("at …" in Chrome, "fn@url" in Firefox and Safari). */
function firstFrame(stack: string | null): string {
  return stack?.split('\n').find((line) => /\bat\b|@/.test(line))?.trim() ?? '';
}

/** The stack without its first line when that is the message (Chrome), so a URL in the message is not taken for the code's. */
function framesOf(details: ErrorDetails): string | null {
  const heading = `${details.type}: ${details.message}`;
  return details.stack?.startsWith(heading) ? details.stack.slice(heading.length) : details.stack;
}

/** Same error = same message and first stack frame (B6). */
const keyOf = (details: ErrorDetails) => `${details.message}\n${firstFrame(details.stack)}`;

const SCRIPT_URL = /\b((?:https?|chrome-extension|moz-extension|safari-(?:web-)?extension):\/\/[^\s)'"]+)/;

/** True when the code that failed is not ours: the first URL of the stack belongs to another origin (an extension). */
export function isFromOtherOrigin(stackOrFile: string | null | undefined): boolean {
  const url = stackOrFile?.match(SCRIPT_URL)?.[1];
  if (!url) return false;
  try {
    return new URL(url).origin !== window.location.origin;
  } catch {
    return false;
  }
}

/** A lazy page or another code chunk could not be loaded (usually: a new version was deployed meanwhile). */
export function isChunkLoadError(error: unknown): boolean {
  if (!(error instanceof Error)) return false;
  return (
    error.name === 'ChunkLoadError' ||
    /Failed to fetch dynamically imported module|error loading dynamically imported module|Importing a module script failed|Unable to preload CSS/i.test(
      error.message,
    )
  );
}

/**
 * The kind to report the error under, or null when it is not reported (B3): API and network errors (the server logged
 * them, or there is nothing to log), a cancelled request, errors of other origins and `ResizeObserver loop …` noise.
 */
export function classifyClientError(error: unknown, kind: ClientErrorKind): ClientErrorKind | null {
  if (error instanceof ApiError || error instanceof NetworkError) return null;
  if (error instanceof DOMException && error.name === 'AbortError') return null;
  if (isChunkLoadError(error)) return 'chunk-load';
  const details = detailsOf(error);
  if (details.message.startsWith('ResizeObserver loop')) return null;
  if (isFromOtherOrigin(framesOf(details))) return null;
  return kind;
}

/** The browser error id reported for this error on this page, or null. Read by `errorReference()`. */
export function browserErrorId(error: unknown): string | null {
  if (typeof error === 'object' && error !== null) {
    const id = idsByError.get(error);
    if (id) return id;
  }
  if (error === null || error === undefined) return null;
  return idsByKey.get(keyOf(detailsOf(error))) ?? null;
}

export interface ReportOptions {
  /** Overrides the session flag: the error page knows the auth state of the render that failed. */
  signedIn?: boolean;
}

/**
 * Reports a browser error and returns its error id, or null when it is not reported (signed out, not a browser error,
 * over the limit). Calling it again for the same error (or the same message and first frame) sends nothing and
 * returns the same id, so an error page that renders twice shows one reference.
 */
export function reportClientError(error: unknown, kind: ClientErrorKind, options: ReportOptions = {}): string | null {
  const known = browserErrorId(error);
  if (known) return known;
  if (!(options.signedIn ?? signedIn)) return null;

  const reportedKind = classifyClientError(error, kind);
  if (!reportedKind) return null;
  if (reportsSent >= MAX_REPORTS_PER_PAGE) return null;

  const details = detailsOf(error);
  const errorId = newErrorId();
  reportsSent += 1;
  idsByKey.set(keyOf(details), errorId);
  if (typeof error === 'object' && error !== null) idsByError.set(error, errorId);

  void sendWithSession(env.clientErrorsUrl, { method: 'POST', keepalive: true, body: reportBody(errorId, reportedKind, details) });
  return errorId;
}

function reportBody(errorId: string, kind: ClientErrorKind, details: ErrorDetails): string {
  let stack = details.stack?.slice(0, MAX_STACK_LENGTH) ?? null;
  let route: string | null = null;
  try {
    route = currentRoute();
  } catch {
    // The route is a hint only.
  }
  const body = () =>
    JSON.stringify({
      errorId,
      kind,
      type: details.type.slice(0, 200),
      message: details.message.slice(0, MAX_MESSAGE_LENGTH),
      stack,
      // Never the query string or the hash (§11).
      path: window.location.pathname,
      route,
      appVersion: env.appVersion,
      lastTraceId: lastTraceId(),
      occurredAt: new Date().toISOString(),
    });
  let json = body();
  // Non-Latin text takes up to 3 bytes a character: shorten the stack until the report fits.
  while (stack && new TextEncoder().encode(json).length > MAX_BODY_BYTES) {
    stack = stack.slice(0, Math.floor(stack.length / 2)) || null;
    json = body();
  }
  return json;
}

let removeListeners: (() => void) | null = null;

/**
 * Reports uncaught errors and unhandled rejections of the page (registered once, in main.tsx). Errors that reach an
 * error page are reported there instead (`AppErrorBoundary`). Returns a function that removes the listeners.
 */
export function installClientErrorListeners(target: Window = window): () => void {
  removeListeners?.();
  const onError = (event: ErrorEvent) => {
    // "Script error." with no error object: a script of another origin, whose details the browser hides.
    if (event.error === undefined || event.error === null) {
      if (!event.message || event.message === 'Script error.') return;
    }
    if (isFromOtherOrigin(event.filename)) return;
    reportClientError(event.error ?? event.message, 'uncaught');
  };
  const onRejection = (event: PromiseRejectionEvent) => {
    reportClientError(event.reason, 'promise');
  };
  target.addEventListener('error', onError);
  target.addEventListener('unhandledrejection', onRejection);
  removeListeners = () => {
    target.removeEventListener('error', onError);
    target.removeEventListener('unhandledrejection', onRejection);
    removeListeners = null;
  };
  return removeListeners;
}

/** Tests only: forget what this page load reported. */
export function resetClientErrors(): void {
  removeListeners?.();
  signedIn = false;
  currentRoute = () => null;
  reportsSent = 0;
  idsByKey.clear();
  idsByError = new WeakMap();
}
