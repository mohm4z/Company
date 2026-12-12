import { ErrorCodes, isApiError, isConcurrencyConflict } from '@shared/api/problemDetails';

/**
 * Request rules of the Integration API (docs/plans/INTEGRATION-PLAN.md §11, §13): `If-Match` carries the version the screen
 * loaded (the API's ETag is the quoted version); a 412 means someone else changed the record since, and the answer is to
 * reload it. Every user action sends an `Idempotency-Key` (shared/api/idempotency: the same key while the same action is
 * retried, a new one after it succeeded).
 */
export const IF_MATCH_HEADER = 'If-Match';

export const ifMatch = (version: number | null | undefined): Record<string, string> =>
  version == null ? {} : { [IF_MATCH_HEADER]: `"${version}"` };

/**
 * The record changed since it was loaded: 412 (stale `If-Match`, `SYS-PLT-0014` `Precondition.Failed`) or 409
 * `SYS-PLT-0002` (`Concurrency.Conflict`). The status decides, so an answer without its code is still stale.
 */
export const isStale = (error: unknown): boolean =>
  (isApiError(error) && (error.status === 412 || error.codes.includes(ErrorCodes.Platform.Precondition.Failed))) ||
  isConcurrencyConflict(error);

/** Lists and the overview refresh every 10 s while the tab is visible (React Query pauses in the background). */
export const LIST_POLL_MS = 10_000;

/** An open details panel refreshes this often until its request or message reaches a final state. */
export const DETAILS_POLL_MS = 3_000;

/** True when the DTO allows `action` (the server's `actions`); buttons are shown only then. */
export const allows = (dto: { actions: readonly string[] } | null | undefined, action: string): boolean => !!dto?.actions.includes(action);
