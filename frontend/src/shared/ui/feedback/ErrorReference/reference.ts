import { isApiError } from '@shared/api/problemDetails';
import { browserErrorId } from '@shared/errors/clientErrors';

/**
 * The reference the user gives support (docs/plans/LOGGING-PLAN.md §6, §10): for a failed call, the server's error id
 * (`7K3Q-9XMA`) of a 5xx answer, or its trace id when a 5xx has no error id (should not happen); for a JavaScript
 * error, the browser-made id it was reported under (`reportClientError`, signed-in users only). Null for 4xx answers
 * (the user already has a clear message), network errors (nothing was logged) and errors that were not reported.
 */
export function errorReference(error: unknown): string | null {
  if (isApiError(error)) return error.isServerError ? (error.errorId ?? error.traceId) : null;
  return browserErrorId(error);
}
