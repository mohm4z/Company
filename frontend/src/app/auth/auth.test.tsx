import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import type { ReactElement } from 'react';
import { ErrorCodes } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';
import { problemResponse } from '@test/fixtures/problems';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { RequireAuth } from '../router/guards/RequireAuth';
import { RequirePermission } from '../router/guards/RequirePermission';
import type { CurrentUser } from './authApi';
import { browserNavigation } from './browserNavigation';
import { LoginPage } from './LoginPage';
import { AuthContext, type AuthContextValue } from './useAuth';

const authorizeUrl = `${window.location.origin}/identity/connect/authorize?client_id=web-bff&state=%2F`;
const loginRoute = `/login?returnUrl=${encodeURIComponent(authorizeUrl)}`;

function withAuth(ui: ReactElement, overrides: Partial<AuthContextValue> = {}) {
  const value: AuthContextValue = {
    status: 'anonymous',
    user: null,
    isAuthenticated: false,
    login: vi.fn(),
    completeLogin: vi.fn(),
    logout: vi.fn(() => Promise.resolve()),
    retry: vi.fn(),
    ...overrides,
  };
  return { value, ui: <AuthContext value={value}>{ui}</AuthContext> };
}

async function signIn(userName: string, password: string) {
  await userEvent.type(screen.getByLabelText(/user name/i), userName);
  await userEvent.type(screen.getByLabelText(/^password/i), password);
  await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));
}

describe('LoginPage', () => {
  it('posts the credentials with the returnUrl it was opened with, then continues to it', async () => {
    const assign = vi.spyOn(browserNavigation, 'assign').mockImplementation(() => {});
    let body: unknown;
    server.use(
      http.post(`${env.identityBaseUrl}/account/login`, async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ status: 'Succeeded', returnUrl: authorizeUrl });
      }),
    );
    const { ui } = withAuth(<LoginPage />);
    renderWithProviders(ui, { route: loginRoute, path: '/login' });

    await signIn('admin', 'secret');

    await vi.waitFor(() => expect(assign).toHaveBeenCalledWith(authorizeUrl));
    expect(body).toEqual({ userName: 'admin', password: 'secret', returnUrl: authorizeUrl });
  });

  it('shows one message for a wrong user name or password', async () => {
    server.use(
      http.post(`${env.identityBaseUrl}/account/login`, () =>
        HttpResponse.json({ status: 401, title: 'Unauthorized', codes: [ErrorCodes.Identity.Account.InvalidCredentials] }, { status: 401 }),
      ),
    );
    const { ui } = withAuth(<LoginPage />);
    renderWithProviders(ui, { route: loginRoute, path: '/login' });

    await signIn('admin', 'wrong');

    expect(await screen.findByText('Wrong user name or password.')).toBeInTheDocument();
  });

  it('tells a locked-out user until when', async () => {
    server.use(
      http.post(`${env.identityBaseUrl}/account/login`, () =>
        HttpResponse.json(
          { status: 401, title: 'Unauthorized', codes: [ErrorCodes.Identity.Account.LockedOut], lockedUntilUtc: '2026-12-08T10:15:00Z' },
          { status: 401 },
        ),
      ),
    );
    const { ui } = withAuth(<LoginPage />);
    renderWithProviders(ui, { route: loginRoute, path: '/login' });

    await signIn('admin', 'wrong');

    expect(await screen.findByText(/your account is locked until/i)).toBeInTheDocument();
  });

  it('asks for a new password when the password must be changed, then signs in', async () => {
    const assign = vi.spyOn(browserNavigation, 'assign').mockImplementation(() => {});
    let changeBody: unknown;
    server.use(
      http.post(`${env.identityBaseUrl}/account/login`, () => HttpResponse.json({ status: 'PasswordChangeRequired', returnUrl: null })),
      http.post(`${env.identityBaseUrl}/account/change-password`, async ({ request }) => {
        changeBody = await request.json();
        const { newPassword } = changeBody as { newPassword: string };
        return newPassword === 'short'
          ? problemResponse(400, [{ code: ErrorCodes.Identity.User.Password.TooShort, field: 'NewPassword', params: { min: 10 } }])
          : HttpResponse.json({ status: 'Succeeded', returnUrl: authorizeUrl });
      }),
    );
    const { ui } = withAuth(<LoginPage />);
    renderWithProviders(ui, { route: loginRoute, path: '/login' });

    await signIn('admin', 'Temporary-1');
    expect(await screen.findByRole('heading', { name: 'Change your password' })).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText(/^new password/i), 'short');
    await userEvent.type(screen.getByLabelText(/confirm new password/i), 'short');
    await userEvent.click(screen.getByRole('button', { name: 'Change password and sign in' }));
    expect(await screen.findByText('Password must be at least 10 characters.')).toBeInTheDocument();
    expect(screen.getByLabelText(/^new password/i)).toHaveAccessibleDescription(/Password must be at least 10 characters\./);

    await userEvent.clear(screen.getByLabelText(/^new password/i));
    await userEvent.clear(screen.getByLabelText(/confirm new password/i));
    await userEvent.type(screen.getByLabelText(/^new password/i), 'Brand-New-Pass1');
    await userEvent.type(screen.getByLabelText(/confirm new password/i), 'Brand-New-Pass1');
    await userEvent.click(screen.getByRole('button', { name: 'Change password and sign in' }));

    await vi.waitFor(() => expect(assign).toHaveBeenCalledWith(authorizeUrl));
    expect(changeBody).toEqual({ userName: 'admin', currentPassword: 'Temporary-1', newPassword: 'Brand-New-Pass1', returnUrl: authorizeUrl });
  });

  it('starts a sign-in when opened without a returnUrl, and ignores one from another origin', () => {
    const { ui, value } = withAuth(<LoginPage />);
    renderWithProviders(ui, { route: `/login?returnUrl=${encodeURIComponent('https://evil.example/connect/authorize')}`, path: '/login' });

    expect(value.login).toHaveBeenCalledWith('/');
    expect(screen.queryByRole('button', { name: 'Sign in' })).not.toBeInTheDocument();
  });
});

describe('RequireAuth', () => {
  const user = (permissions: string[]): CurrentUser => ({ id: '1', name: 'New SSO User', email: 'new@example.test', permissions });

  it('shows "no access yet" to a signed-in user without permissions', () => {
    const { ui } = withAuth(<RequireAuth>app</RequireAuth>, { status: 'authenticated', isAuthenticated: true, user: user([]) });
    renderWithProviders(ui);

    expect(screen.getByRole('heading', { name: 'No access yet' })).toBeInTheDocument();
    expect(screen.queryByText('app')).not.toBeInTheDocument();
  });

  it('renders the app for a user with permissions', () => {
    const { ui } = withAuth(<RequireAuth>app</RequireAuth>, {
      status: 'authenticated',
      isAuthenticated: true,
      user: user(['Sales.Customers.View']),
    });
    renderWithProviders(ui);

    expect(screen.getByText('app')).toBeInTheDocument();
  });
});

describe('RequirePermission', () => {
  const anyOf = ['Inventory.Warehouses.View', 'Inventory.Warehouses.Manage'];

  it('opens the page when the user has any of the permissions', () => {
    renderWithProviders(<RequirePermission permission={anyOf}>page</RequirePermission>, {
      permissions: ['Inventory.Warehouses.Manage'],
    });

    expect(screen.getByText('page')).toBeInTheDocument();
  });

  it('shows Forbidden when the user has none of them', () => {
    renderWithProviders(<RequirePermission permission={anyOf}>page</RequirePermission>, {
      permissions: ['Sales.Customers.View'],
    });

    expect(screen.getByText('403')).toBeInTheDocument();
    expect(screen.queryByText('page')).not.toBeInTheDocument();
  });
});
