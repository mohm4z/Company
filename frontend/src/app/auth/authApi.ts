import { httpRequestAbsolute } from '@shared/api/httpClient';
import type { StoredToken } from '@shared/auth/tokenStorage';
import { env } from '@shared/config/env';
import { browserNavigation } from './browserNavigation';

/**
 * Calls to the Web.Bff auth endpoints and to Identity's sign-in form endpoints (both through the gateway, same origin).
 * Flow: docs/plans/AUTH-PLAN.md §6.1.
 *
 *   GET  {auth}/login?returnUrl=&state=   browser redirect: Web.Bff starts code + PKCE, Identity shows /login when needed,
 *                                         and the browser comes back to /auth/callback?code=&state=&iss=
 *   POST {auth}/token   { code, state, iss } → { accessToken, expiresIn } (seconds) + HttpOnly refresh cookie
 *   POST {auth}/refresh                   → { accessToken, expiresIn } from the refresh cookie (rotated); 401 = session over, 503 = try again (cookie kept)
 *   GET  {auth}/me                        → CurrentUser
 *   POST {auth}/logout                    revokes the refresh token, ends the session (204)
 *
 *   POST {identity}/account/login            { userName, password, returnUrl } → { status, returnUrl }
 *   POST {identity}/account/change-password  { userName, currentPassword, newPassword, returnUrl } → { status, returnUrl }
 */

export interface CurrentUser {
  id: string;
  name: string;
  email: string;
  /** Permission strings as the backend defines them: `Sales.Orders.Approve`. */
  permissions: string[];
}

interface TokenResponse {
  accessToken: string;
  expiresIn: number;
}

/** `Succeeded`: go to `returnUrl`. `PasswordChangeRequired`: the password must be changed before signing in. */
export interface SignInResponse {
  status: 'Succeeded' | 'PasswordChangeRequired';
  returnUrl: string | null;
}

export interface CallbackParams {
  code: string;
  state: string | null;
  iss: string | null;
}

export const authKeys = {
  me: ['auth', 'me'] as const,
};

const toStoredToken = (response: TokenResponse): StoredToken => ({
  accessToken: response.accessToken,
  expiresAt: Date.now() + response.expiresIn * 1000,
});

export const authApi = {
  /** Leaves the SPA. `returnTo` is the in-app path to land on after login; it travels as `state`. */
  redirectToLogin(returnTo: string) {
    const callback = `${window.location.origin}/auth/callback`;
    const state = encodeURIComponent(returnTo);
    const url = env.apiMocking
      ? `/auth/callback?code=dev-mock-code&state=${state}`
      : `${env.authBaseUrl}/login?returnUrl=${encodeURIComponent(callback)}&state=${state}`;
    browserNavigation.assign(url);
  },

  async exchangeCode({ code, state, iss }: CallbackParams): Promise<StoredToken> {
    const response = await httpRequestAbsolute<TokenResponse>(`${env.authBaseUrl}/token`, {
      method: 'POST',
      body: JSON.stringify({ code, state, iss }),
      anonymous: true,
      credentials: 'include',
    });
    return toStoredToken(response);
  },

  /** New access token from the refresh cookie. Rejects with a 401 ApiError when the session is over. */
  async refresh(): Promise<StoredToken> {
    const response = await httpRequestAbsolute<TokenResponse>(`${env.authBaseUrl}/refresh`, {
      method: 'POST',
      anonymous: true,
      credentials: 'include',
    });
    return toStoredToken(response);
  },

  me(signal?: AbortSignal): Promise<CurrentUser> {
    return httpRequestAbsolute<CurrentUser>(`${env.authBaseUrl}/me`, { signal });
  },

  async logout(): Promise<void> {
    await httpRequestAbsolute<void>(`${env.authBaseUrl}/logout`, { method: 'POST', anonymous: true, credentials: 'include' });
  },

  signIn(body: { userName: string; password: string; returnUrl: string }): Promise<SignInResponse> {
    return httpRequestAbsolute<SignInResponse>(`${env.identityBaseUrl}/account/login`, {
      method: 'POST',
      body: JSON.stringify(body),
      anonymous: true,
      credentials: 'include',
    });
  },

  changePassword(body: { userName: string; currentPassword: string; newPassword: string; returnUrl: string }): Promise<SignInResponse> {
    return httpRequestAbsolute<SignInResponse>(`${env.identityBaseUrl}/account/change-password`, {
      method: 'POST',
      body: JSON.stringify(body),
      anonymous: true,
      credentials: 'include',
    });
  },
};
