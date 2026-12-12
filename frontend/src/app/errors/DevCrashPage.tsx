import { useAuth } from '@app/auth/useAuth';
import { Spinner } from '@shared/ui';

/**
 * Development only (`/__dev/crash`, absent from production builds): throws while rendering, once the session is known,
 * to see the error page and the browser error report (docs/plans/LOGGING-PLAN.md §10 "Browser errors", §13 phase L5 demo).
 * Signed in: the page shows a reference and Web.Bff logs a `web-frontend` error. Signed out: no reference, nothing sent.
 */
export function DevCrashPage() {
  const { status } = useAuth();
  if (status === 'loading') return <Spinner />;
  throw new TypeError('Development crash: /__dev/crash always fails while rendering');
}
