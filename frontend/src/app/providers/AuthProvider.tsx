import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { authApi, authKeys, type CallbackParams } from '@app/auth/authApi';
import { AuthContext, type AuthContextValue, type AuthStatus } from '@app/auth/useAuth';
import { onForbidden, onUnauthorized, refreshSession, setSessionRefresher } from '@shared/api/httpClient';
import { isApiError } from '@shared/api/problemDetails';
import { PermissionsProvider } from '@shared/auth/permissions';
import { tokenStorage } from '@shared/auth/tokenStorage';
import { setClientErrorSession } from '@shared/errors/clientErrors';

const NO_PERMISSIONS: string[] = [];
const AUTH_PAGES = ['/login', '/auth/callback', '/auth/logged-out'];

/**
 * How httpClient renews the access token: POST /bff/auth/refresh with the HttpOnly refresh cookie. False when the
 * session is over (401); other failures (503 while Identity or Web.Bff's coordination store is unavailable, network)
 * reject: httpClient passes them on as retryable errors and keeps the session.
 */
async function refreshStoredSession(): Promise<boolean> {
  try {
    await tokenStorage.save(await authApi.refresh());
    return true;
  } catch (error) {
    await tokenStorage.clear();
    if (isApiError(error) && error.isUnauthorized) return false;
    throw error;
  }
}

/** Current user + authenticated state. Also feeds the permissions context used by <Can>. */
export function AuthProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();
  // null = still finding out (stored token, else a silent refresh from the cookie).
  const [hasToken, setHasToken] = useState<boolean | null>(null);

  useEffect(() => setSessionRefresher(refreshStoredSession), []);

  useEffect(() => {
    let active = true;
    void (async () => {
      // A reload after the access token expired continues the session from the refresh cookie. Not on the sign-in
      // pages: there is no session to continue, and on /auth/callback the code exchange sets the cookie itself.
      const onAuthPage = AUTH_PAGES.includes(window.location.pathname);
      // A refresh that fails for a passing reason (503, network) keeps the session: /me then fails the same way and the
      // "try again" page is shown instead of the sign-in.
      const restored =
        Boolean(await tokenStorage.get()) || (!onAuthPage && (await refreshSession().catch(() => true)));
      // completeLogin may have finished meanwhile (on /auth/callback): it wins.
      if (active) setHasToken((current) => current ?? restored);
    })();
    return () => {
      active = false;
    };
  }, []);

  useEffect(
    () =>
      onUnauthorized(() => {
        setHasToken(false);
        queryClient.clear();
      }),
    [queryClient],
  );

  // A 403 may mean the user's roles changed since /me was read: read the permissions again, so the menu and the route
  // guards follow (the API already refuses). Several 403s at once share one refetch.
  useEffect(
    () =>
      onForbidden(() => {
        if (!queryClient.isFetching({ queryKey: authKeys.me })) void queryClient.invalidateQueries({ queryKey: authKeys.me });
      }),
    [queryClient],
  );

  const {
    data: user,
    isError,
    error,
    refetch,
  } = useQuery({
    queryKey: authKeys.me,
    queryFn: ({ signal }) => authApi.me(signal),
    enabled: hasToken === true,
    staleTime: 5 * 60_000,
    // Coming back to the tab picks up role changes made meanwhile.
    refetchOnWindowFocus: 'always',
    retry: false,
  });

  const login = useCallback((returnTo?: string) => {
    authApi.redirectToLogin(returnTo ?? `${window.location.pathname}${window.location.search}`);
  }, []);

  const completeLogin = useCallback(
    async (params: CallbackParams) => {
      await tokenStorage.save(await authApi.exchangeCode(params));
      await queryClient.invalidateQueries({ queryKey: authKeys.me });
      setHasToken(true);
    },
    [queryClient],
  );

  const logout = useCallback(async () => {
    try {
      await authApi.logout();
    } catch {
      // The local session is cleared regardless.
    }
    await tokenStorage.clear();
    queryClient.clear();
    window.location.replace('/auth/logged-out');
  }, [queryClient]);

  const status: AuthStatus = (() => {
    if (hasToken === null) return 'loading';
    if (!hasToken) return 'anonymous';
    if (user) return 'authenticated';
    if (isError) return isApiError(error) && error.isUnauthorized ? 'anonymous' : 'error';
    return 'loading';
  })();

  // Browser errors are reported only while a user is signed in (docs/plans/LOGGING-PLAN.md §10, B1).
  useEffect(() => setClientErrorSession(status === 'authenticated'), [status]);

  const value = useMemo<AuthContextValue>(
    () => ({
      status,
      user: user ?? null,
      isAuthenticated: status === 'authenticated',
      login,
      completeLogin,
      logout,
      retry: () => void refetch(),
    }),
    [status, user, login, completeLogin, logout, refetch],
  );

  return (
    <AuthContext value={value}>
      <PermissionsProvider permissions={user?.permissions ?? NO_PERMISSIONS}>{children}</PermissionsProvider>
    </AuthContext>
  );
}
