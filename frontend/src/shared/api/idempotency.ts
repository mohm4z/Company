import { useState } from 'react';
import { isApiError, isIdempotencyInProgress } from './problemDetails';

/**
 * `Idempotency-Key` on create requests (round-3 B-03, backend BB.Web `WithIdempotency`). One key per submit, and the
 * same key while the same values are sent again: pressing Save again after a timeout or a network error then gets the
 * first request's answer instead of creating the record twice. Other values, or a create that succeeded, start a new
 * key (a new key with the same values is a deliberate second record).
 */
export const IDEMPOTENCY_HEADER = 'Idempotency-Key';

export interface IdempotencyKeys {
  /** Headers for a submit of `body`: the previous key if `body` is unchanged since the last submit, else a new one. */
  headersFor(body: unknown): Record<string, string>;
  /** Call after a successful create: the next submit is a new request. */
  reset(): void;
}

export function createIdempotencyKeys(newKey: () => string = () => crypto.randomUUID()): IdempotencyKeys {
  let last: { body: string; key: string } | null = null;
  return {
    headersFor(body) {
      const json = JSON.stringify(body);
      if (last?.body !== json) last = { body: json, key: newKey() };
      return { [IDEMPOTENCY_HEADER]: last.key };
    },
    reset() {
      last = null;
    },
  };
}

/** One key set per create mutation (per form), kept across renders. */
export function useIdempotencyKeys(): IdempotencyKeys {
  const [keys] = useState(() => createIdempotencyKeys());
  return keys;
}

/** How often an in-progress answer is waited out (each after its `Retry-After`) before the error is shown. */
export const IN_PROGRESS_RETRIES = 5;

/** Wait for an in-progress answer without `Retry-After`, and the longest wait honoured. */
const DEFAULT_RETRY_AFTER_MS = 1000;
const MAX_RETRY_AFTER_MS = 30_000;

/**
 * True when `error` ends the user's action, so the next press is a new action with a new key: a definite answer (4xx),
 * except `409 SYS-PLT-0004` (`Idempotency.InProgress`), which means the first request with this key is still running. A lost answer
 * (network error, 5xx) keeps the key too: pressing again replays the same action.
 */
export function endsIdempotentAction(error: unknown): boolean {
  return isApiError(error) && error.status < 500 && !isIdempotencyInProgress(error);
}

/**
 * TanStack Query mutation options for an action sent with `keys` (operator actions, creates): while the server answers
 * `409 SYS-PLT-0004` (`Idempotency.InProgress`), the same request is sent again, with the same key, after the answer's `Retry-After`;
 * a success or a definite refusal resets the key; a lost answer keeps it.
 */
export function idempotentActionOptions(keys: IdempotencyKeys) {
  return {
    retry: (failureCount: number, error: unknown) => isIdempotencyInProgress(error) && failureCount < IN_PROGRESS_RETRIES,
    retryDelay: (_failureCount: number, error: unknown) =>
      Math.min(isApiError(error) && error.retryAfterMs !== null ? error.retryAfterMs : DEFAULT_RETRY_AFTER_MS, MAX_RETRY_AFTER_MS),
    /** Call from `onSuccess`. */
    succeeded: () => keys.reset(),
    /** Call from `onError` (after the retries). */
    failed: (error: unknown) => {
      if (endsIdempotentAction(error)) keys.reset();
    },
  };
}
