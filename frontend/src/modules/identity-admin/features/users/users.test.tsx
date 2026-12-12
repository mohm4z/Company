import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import type { CreateUserRequest, UserDto } from '@shared/api/generated/identity/model';
import { ErrorCodes } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';
import { i18n } from '@shared/i18n/config';
import { problemResponse } from '@test/fixtures/problems';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { UsersPage } from '.';

const url = `${env.apiBaseUrl}/identity/users`;
const manage = ['Identity.Users.View', 'Identity.Users.Manage', 'Identity.Sessions.Manage', 'Authorization.UserRoles.Manage'];

const user = (overrides: Partial<UserDto>): UserDto => ({
  id: 'u-1',
  userName: 'admin',
  email: 'admin@company.local',
  displayName: 'Administrator',
  status: 'Active',
  source: 'Local',
  lockedUntilUtc: null,
  mustChangePassword: false,
  createdAtUtc: '2026-12-01T10:00:00Z',
  updatedAtUtc: null,
  lastSignInAtUtc: '2026-12-08T09:00:00Z',
  version: 1,
  ...overrides,
});

/** In-memory Identity users API, scoped to these tests. */
function mockUsersApi(initial: UserDto[]) {
  let users = [...initial];
  const created: CreateUserRequest[] = [];
  const calls: string[] = [];
  const update = (id: string, change: Partial<UserDto>) => {
    users = users.map((u) => (u.id === id ? { ...u, ...change } : u));
    return HttpResponse.json(users.find((u) => u.id === id));
  };

  server.use(
    http.get(url, ({ request }) => {
      const status = new URL(request.url).searchParams.get('status');
      const items = users.filter((u) => !status || u.status === status);
      return HttpResponse.json({ items, totalCount: items.length, page: 1, pageSize: 10 });
    }),
    http.post(url, async ({ request }) => {
      const body = (await request.json()) as CreateUserRequest;
      created.push(body);
      if (users.some((u) => u.userName === body.userName)) {
        return problemResponse(409, [{ code: ErrorCodes.Identity.User.UserName.Taken, field: 'UserName' }]);
      }
      if (body.initialPassword === 'short') {
        // The password policy names the field of the form that sent it, with the configured minimum as a param.
        return problemResponse(400, [{ code: ErrorCodes.Identity.User.Password.TooShort, field: 'InitialPassword', params: { min: 10 } }]);
      }
      const dto = user({ id: `u-${users.length + 1}`, userName: body.userName!, email: body.email!, displayName: body.displayName!, mustChangePassword: true, lastSignInAtUtc: null });
      users = [...users, dto];
      return HttpResponse.json(dto, { status: 201 });
    }),
    http.post(`${url}/:id/disable`, ({ params }) => {
      calls.push(`disable ${String(params.id)}`);
      return update(String(params.id), { status: 'Disabled' });
    }),
    http.post(`${url}/:id/enable`, ({ params }) => update(String(params.id), { status: 'Active' })),
    http.post(`${url}/:id/unlock`, ({ params }) => {
      calls.push(`unlock ${String(params.id)}`);
      return update(String(params.id), { lockedUntilUtc: null });
    }),
    http.post(`${url}/:id/reset-password`, async ({ params, request }) => {
      calls.push(`reset ${String(params.id)} ${((await request.json()) as { newPassword: string }).newPassword}`);
      return update(String(params.id), { mustChangePassword: true });
    }),
  );
  return { created, calls };
}

const admin = user({});
const sara = user({ id: 'u-2', userName: 'sara', email: 'sara@company.local', displayName: 'Sara', source: 'External', lastSignInAtUtc: null });
const locked = user({ id: 'u-3', userName: 'omar', email: 'omar@company.local', displayName: 'Omar', lockedUntilUtc: '2999-01-01T00:00:00Z' });

describe('users', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('lists users with their sign-in method and status', async () => {
    mockUsersApi([admin, sara, locked]);
    renderWithProviders(<UsersPage />, { permissions: manage });

    expect(screen.getByRole('heading', { level: 1, name: 'Users' })).toBeInTheDocument();
    const saraRow = (await screen.findByText('sara')).closest('tr')!;
    expect(within(saraRow).getByText('SSO')).toBeInTheDocument();
    expect(within(saraRow).getByText('Never')).toBeInTheDocument();
    const omarRow = screen.getByText('omar').closest('tr')!;
    expect(within(omarRow).getByText('Locked')).toBeInTheDocument();
    expect(within(screen.getByText('admin').closest('tr')!).getByText('Local')).toBeInTheDocument();
  });

  it('creates a local user, shows the server errors on the fields, and offers to assign roles', async () => {
    const api = mockUsersApi([admin]);
    const userEvents = userEvent.setup();
    renderWithProviders(<UsersPage />, { permissions: manage });

    await userEvents.click(await screen.findByRole('button', { name: 'New user' }));
    await userEvents.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('User name is required.')).toBeInTheDocument();

    await userEvents.type(screen.getByLabelText(/User name/), 'Ahmed');
    await userEvents.type(screen.getByLabelText(/Display name/), 'Ahmed');
    await userEvents.type(screen.getByLabelText(/Email/), 'ahmed@company.local');
    await userEvents.type(screen.getByLabelText(/Temporary password/), 'short');
    await userEvents.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Password must be at least 10 characters.')).toBeInTheDocument();
    expect(screen.getByLabelText(/Temporary password/)).toHaveAccessibleDescription('Password must be at least 10 characters.');

    await userEvents.clear(screen.getByLabelText(/Temporary password/));
    await userEvents.type(screen.getByLabelText(/Temporary password/), 'Temp-Pass-12345');
    await userEvents.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText(/User Ahmed was created/)).toBeInTheDocument();
    expect(api.created.at(-1)).toEqual({ userName: 'ahmed', displayName: 'Ahmed', email: 'ahmed@company.local', initialPassword: 'Temp-Pass-12345' });
    expect(screen.getByRole('link', { name: 'Assign roles' })).toHaveAttribute('href', '/authz-admin/user-roles?search=ahmed');
    expect(await screen.findByText('Must change password')).toBeInTheDocument();
  });

  it('shows a taken user name on its field', async () => {
    mockUsersApi([admin]);
    const userEvents = userEvent.setup();
    renderWithProviders(<UsersPage />, { permissions: manage });

    await userEvents.click(await screen.findByRole('button', { name: 'New user' }));
    await userEvents.type(screen.getByLabelText(/User name/), 'admin');
    await userEvents.type(screen.getByLabelText(/Display name/), 'Other');
    await userEvents.type(screen.getByLabelText(/Email/), 'other@company.local');
    await userEvents.type(screen.getByLabelText(/Temporary password/), 'Temp-Pass-12345');
    await userEvents.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Another user already uses this user name.')).toBeInTheDocument();
    expect(screen.getByLabelText(/User name/)).toHaveAccessibleDescription('Another user already uses this user name.');
  });

  it('shows the password policy on its field in Arabic, with its params', async () => {
    await i18n.changeLanguage('ar');
    try {
      mockUsersApi([admin]);
      const userEvents = userEvent.setup();
      renderWithProviders(<UsersPage />, { permissions: manage });

      await userEvents.click(await screen.findByRole('button', { name: 'مستخدم جديد' }));
      await userEvents.type(screen.getByLabelText(/اسم المستخدم/), 'ahmed');
      await userEvents.type(screen.getByLabelText(/الاسم الظاهر/), 'Ahmed');
      await userEvents.type(screen.getByLabelText(/البريد الإلكتروني/), 'ahmed@company.local');
      await userEvents.type(screen.getByLabelText(/كلمة مرور مؤقتة/), 'short');
      await userEvents.click(screen.getByRole('button', { name: 'حفظ' }));

      const message = 'يجب أن تتكون كلمة المرور من 10 أحرف على الأقل.';
      expect(await screen.findByText(message)).toBeInTheDocument();
      expect(screen.getByLabelText(/كلمة مرور مؤقتة/)).toHaveAccessibleDescription(message);
    } finally {
      await i18n.changeLanguage('en');
    }
  });

  it('disables after confirmation, enables, unlocks and resets a password', async () => {
    const api = mockUsersApi([admin, locked]);
    const userEvents = userEvent.setup();
    renderWithProviders(<UsersPage />, { permissions: manage });

    await userEvents.click(await screen.findByRole('button', { name: 'Disable omar' }));
    expect(screen.getByText(/Disable Omar \(omar\)\?/)).toBeInTheDocument();
    await userEvents.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Disable' }));
    expect(await screen.findByRole('button', { name: 'Enable omar' })).toBeInTheDocument();
    expect(within(screen.getByText('omar').closest('tr')!).getByText('Disabled')).toBeInTheDocument();

    await userEvents.click(screen.getByRole('button', { name: 'Unlock omar' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Unlock omar' })).not.toBeInTheDocument());

    await userEvents.click(screen.getByRole('button', { name: 'Reset password omar' }));
    await userEvents.type(screen.getByLabelText(/New temporary password/), 'New-Temp-Pass1');
    await userEvents.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Reset password' }));
    expect(await screen.findByText('A temporary password was set for Omar.')).toBeInTheDocument();
    expect(api.calls).toEqual(['disable u-3', 'unlock u-3', 'reset u-3 New-Temp-Pass1']);
  });

  it('is read-only without the manage permission', async () => {
    mockUsersApi([admin]);
    renderWithProviders(<UsersPage />, { permissions: ['Identity.Users.View'] });

    expect(await screen.findByText('admin')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New user' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit admin' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Sessions admin' })).not.toBeInTheDocument();
  });

  it('says so when the API refuses access', async () => {
    server.use(http.get(url, () => HttpResponse.json({ status: 403, title: 'Forbidden' }, { status: 403 })));
    renderWithProviders(<UsersPage />, { permissions: manage });

    expect(await screen.findByText('Access denied')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('renders in Arabic', async () => {
    await i18n.changeLanguage('ar');
    mockUsersApi([sara]);
    renderWithProviders(<UsersPage />, { permissions: manage });

    expect(screen.getByRole('heading', { level: 1, name: 'المستخدمون' })).toBeInTheDocument();
    expect(await screen.findByText('دخول موحد')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'مستخدم جديد' })).toBeInTheDocument();
  });
});
