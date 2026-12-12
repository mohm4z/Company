import { use } from 'react';
import { useTranslation } from 'react-i18next';
import { isRouteErrorResponse, useRouteError } from 'react-router';
import { AuthContext } from '@app/auth/useAuth';
import { isApiError, NetworkError } from '@shared/api/problemDetails';
import { isChunkLoadError, reportClientError } from '@shared/errors/clientErrors';
import { Button, ErrorReference } from '@shared/ui';
import { ForbiddenPage } from './ForbiddenPage';
import { NotFoundPage } from './NotFoundPage';
import { StatusPage } from './StatusPage';

/**
 * Route `errorElement`: catches render, loader and lazy-import errors below it. A JavaScript error of a signed-in user
 * is reported to Web.Bff and its browser-made reference is shown (docs/plans/LOGGING-PLAN.md §10 "Browser errors"); API
 * errors show the server's reference; a code chunk that failed to load (new version deployed) offers a reload.
 */
export function AppErrorBoundary() {
  const error = useRouteError();
  const { t } = useTranslation();
  // Not useAuth(): an error page must not fail itself, also outside the auth provider.
  const signedIn = use(AuthContext)?.status === 'authenticated';

  if ((isRouteErrorResponse(error) && error.status === 404) || (isApiError(error) && error.isNotFound)) return <NotFoundPage />;
  if (isApiError(error) && error.isForbidden) return <ForbiddenPage />;

  if (import.meta.env.DEV) console.error(error);
  // Same error again (a second render) → same id, nothing sent. Route error responses are answers, not JS errors.
  if (!isRouteErrorResponse(error)) reportClientError(error, 'render', { signedIn });

  const chunkLoad = isChunkLoadError(error);
  const body = error instanceof NetworkError ? t('errors.network') : chunkLoad ? t('errors.chunkLoadBody') : t('errors.unexpectedBody');

  return (
    <StatusPage
      title={t('errors.unexpectedTitle')}
      actions={
        <Button variant="primary" onClick={() => window.location.reload()}>
          {chunkLoad ? t('actions.reload') : t('actions.retry')}
        </Button>
      }
    >
      <p>{body}</p>
      <ErrorReference error={error} />
    </StatusPage>
  );
}
