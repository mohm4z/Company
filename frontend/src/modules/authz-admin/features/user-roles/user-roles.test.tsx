import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import type { UserAccessDto } from '@shared/api/generated/authz/model';
import { ErrorCodes } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';
import { i18n } from '@shared/i18n/config';
import { accessUser, platformAdministrator, role, userAccess } from '@test/fixtures/authz';
import { problemResponse } from '@test/fixtures/problems';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { UserRolesPage } from '.';

const base = `${env.apiBaseUrl}/authz`;
const permissions = ['Authorization.UserRoles.Manage', 'Authorization.Roles.View'];
const demoRole = role({ id: 'r-demo', name: 'Sales viewer + Warehouse manager', permissions: ['Sales.Customers.View'] });

/** In-memory users and roles API: assignments change what the list and the dialog return. */
function mockAccessApi() {
  const users: Record<string, UserAccessDto> = {
    'u-1': userAccess({ id: 'u-1', userName: 'ahmed', displayName: 'Ahmed' }),
    'u-2': userAccess({
      id: 'u-2',
      userName: 'admin',
      displayName: 'Administrator',
      roles: [{ id: platformAdministrator.id, name: platformAdministrator.name, isSystem: true, assignedBy: null, assignedAtUtc: '2026-12-08T08:00:00Z' }],
    }),
  };
  const queries: string[] = [];
  const summary = (u: UserAccessDto) => accessUser({ id: u.id, userName: u.userName, displayName: u.displayName, roles: u.roles.map((r) => ({ id: r.id, name: r.name })) });
  server.use(
    http.get(`${base}/roles`, () => HttpResponse.json([platformAdministrator, demoRole])),
    http.get(`${base}/users`, ({ request }) => {
      const query = new URL(request.url).searchParams;
      queries.push(query.toString());
      const items = Object.values(users)
        .filter((u) => query.get('withoutRoles') !== 'true' || u.roles.length === 0)
        .filter((u) => !query.get('search') || u.userName.includes(query.get('search')!))
        .map(summary);
      return HttpResponse.json({ items, totalCount: items.length, page: 1, pageSize: 10 });
    }),
    http.get(`${base}/users/:id`, ({ params }) => HttpResponse.json(users[String(params.id)])),
    http.post(`${base}/users/:id/roles`, async ({ params, request }) => {
      const { roleId } = (await request.json()) as { roleId: string };
      const user = users[String(params.id)]!;
      user.roles = [...user.roles, { id: roleId, name: demoRole.name, isSystem: false, assignedBy: 'u-2', assignedAtUtc: '2026-12-08T10:00:00Z' }];
      return HttpResponse.json(user);
    }),
    http.delete(`${base}/users/:id/roles/:roleId`, ({ params }) => {
      if (params.roleId === platformAdministrator.id) {
        return problemResponse(409, [{ code: ErrorCodes.Authorization.User.LastAdministrator }]);
      }
      const user = users[String(params.id)]!;
      user.roles = user.roles.filter((r) => r.id !== params.roleId);
      return HttpResponse.json(user);
    }),
  );
  return { queries };
}

describe('user-roles', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('lists users with their roles and marks users with no role', async () => {
    mockAccessApi();
    renderWithProviders(<UserRolesPage />, { permissions });

    const ahmed = (await screen.findByText('ahmed')).closest('tr')!;
    expect(within(ahmed).getByText('No role')).toBeInTheDocument();
    expect(within(screen.getByText('admin').closest('tr')!).getByText('Platform Administrator')).toBeInTheDocument();
    expect(within(ahmed).getByRole('link', { name: 'Permissions ahmed' })).toHaveAttribute('href', '/authz-admin/user-permissions?userId=u-1');
  });

  it('filters users with no role, preset from the URL', async () => {
    const api = mockAccessApi();
    renderWithProviders(<UserRolesPage />, { permissions, route: '/user-roles?withoutRoles=true', path: '/user-roles' });

    expect(await screen.findByText('ahmed')).toBeInTheDocument();
    expect(screen.queryByText('admin')).not.toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Only users with no role' })).toBeChecked();
    expect(api.queries[0]).toContain('withoutRoles=true');
  });

  it('assigns a role and removes it again', async () => {
    mockAccessApi();
    const user = userEvent.setup();
    renderWithProviders(<UserRolesPage />, { permissions });

    await user.click(await screen.findByRole('button', { name: 'Manage roles of Ahmed' }));
    const dialog = screen.getByRole('dialog');
    expect(await within(dialog).findByText('This user has no role, so no access.')).toBeInTheDocument();
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Role to assign' }), demoRole.name);
    await user.click(within(dialog).getByRole('button', { name: 'Assign' }));

    expect(await within(dialog).findByRole('button', { name: `Remove role ${demoRole.name}` })).toBeInTheDocument();
    await waitFor(() => expect(within(screen.getByText('ahmed').closest('tr')!).getByText(demoRole.name)).toBeInTheDocument());

    await user.click(within(dialog).getByRole('button', { name: `Remove role ${demoRole.name}` }));
    expect(await within(dialog).findByText('This user has no role, so no access.')).toBeInTheDocument();
  });

  it('explains why the last administrator keeps the role', async () => {
    mockAccessApi();
    const user = userEvent.setup();
    renderWithProviders(<UserRolesPage />, { permissions });

    await user.click(await screen.findByRole('button', { name: 'Manage roles of Administrator' }));
    await user.click(await within(screen.getByRole('dialog')).findByRole('button', { name: 'Remove role Platform Administrator' }));
    // The catalog's message of BUS-AZN-0005 with its code, under the screen's own title.
    const alert = (await screen.findByText('At least one active user must keep the Platform Administrator role.')).closest('[role="alert"]')!;
    expect(alert).toHaveTextContent('The role could not be changed.');
    expect(alert).toHaveTextContent(ErrorCodes.Authorization.User.LastAdministrator);
  });

  it('explains it in Arabic', async () => {
    await i18n.changeLanguage('ar');
    mockAccessApi();
    const user = userEvent.setup();
    renderWithProviders(<UserRolesPage />, { permissions });

    await user.click(await screen.findByRole('button', { name: /Administrator/ }));
    const dialog = screen.getByRole('dialog');
    await user.click(await within(dialog).findByRole('button', { name: /Platform Administrator/ }));
    const alert = (await screen.findByText('يجب أن يحتفظ مستخدم نشط واحد على الأقل بدور مدير المنصة.')).closest('[role="alert"]')!;
    expect(alert).toHaveTextContent('تعذر تغيير الدور.');
    expect(alert).toHaveTextContent('رمز الخطأ');
  });

  it('renders in Arabic', async () => {
    await i18n.changeLanguage('ar');
    mockAccessApi();
    renderWithProviders(<UserRolesPage />, { permissions });

    expect(screen.getByRole('heading', { level: 1, name: 'أدوار المستخدمين' })).toBeInTheDocument();
    expect(await screen.findByText('بلا دور')).toBeInTheDocument();
  });
});
