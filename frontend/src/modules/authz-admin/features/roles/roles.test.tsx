import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import type { RoleDto, RoleRequest } from '@shared/api/generated/authz/model';
import { ErrorCodes } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';
import { i18n } from '@shared/i18n/config';
import { accessUser, catalog, platformAdministrator, role } from '@test/fixtures/authz';
import { problemResponse } from '@test/fixtures/problems';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { RolesPage } from '.';

const base = `${env.apiBaseUrl}/authz`;
const manage = ['Authorization.Roles.View', 'Authorization.Roles.Manage'];

const viewer = role({ id: 'r-2', name: 'Customers viewer', permissions: ['Sales.Customers.View'], userCount: 1 });

/** In-memory roles API, scoped to these tests. */
function mockRolesApi(initial: RoleDto[]) {
  let roles = [...initial];
  const requests: RoleRequest[] = [];
  server.use(
    http.get(`${base}/catalog`, () => HttpResponse.json(catalog)),
    http.get(`${base}/roles`, () => HttpResponse.json(roles)),
    http.get(`${base}/roles/:id/users`, ({ params }) =>
      HttpResponse.json(params.id === viewer.id ? [accessUser({ roles: [{ id: viewer.id, name: viewer.name }] })] : []),
    ),
    http.post(`${base}/roles`, async ({ request }) => {
      const body = (await request.json()) as RoleRequest;
      requests.push(body);
      if (roles.some((r) => r.name.toLowerCase() === body.name?.toLowerCase())) {
        return problemResponse(409, [{ code: ErrorCodes.Authorization.Role.Name.Taken, field: 'Name' }]);
      }
      const created = role({ id: `r-${roles.length + 1}`, name: body.name!, description: body.description, permissions: body.permissions! });
      roles = [...roles, created];
      return HttpResponse.json(created, { status: 201 });
    }),
    http.put(`${base}/roles/:id`, async ({ params, request }) => {
      const body = (await request.json()) as RoleRequest;
      requests.push(body);
      roles = roles.map((r) => (r.id === params.id ? { ...r, name: body.name!, permissions: body.permissions! } : r));
      return HttpResponse.json(roles.find((r) => r.id === params.id));
    }),
    http.delete(`${base}/roles/:id`, ({ params }) => {
      roles = roles.filter((r) => r.id !== params.id);
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return { requests };
}

describe('roles', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('lists roles with their services and users, the system role first and read-only', async () => {
    mockRolesApi([platformAdministrator, viewer]);
    renderWithProviders(<RolesPage />, { permissions: manage });

    const adminRow = (await screen.findByText('Platform Administrator')).closest('tr')!;
    expect(within(adminRow).getByText('System')).toBeInTheDocument();
    expect(within(adminRow).getByRole('button', { name: 'View Platform Administrator' })).toBeInTheDocument();
    expect(within(adminRow).queryByRole('button', { name: 'Delete Platform Administrator' })).not.toBeInTheDocument();
    const viewerRow = screen.getByText('Customers viewer').closest('tr')!;
    expect(within(viewerRow).getByText('Sales')).toBeInTheDocument();
    expect(within(viewerRow).getByText('1 users')).toBeInTheDocument();
  });

  it('creates a role from the Sales and Inventory sections', async () => {
    const api = mockRolesApi([platformAdministrator]);
    const user = userEvent.setup();
    renderWithProviders(<RolesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New role' }));
    await user.type(screen.getByLabelText(/Name/), 'Sales viewer + Warehouse manager');

    const sales = await screen.findByRole('group', { name: /Sales/ });
    // The deprecated Sales.Customers.Export is not offered for a new role.
    expect(within(sales).queryByText('Sales.Customers.Export')).not.toBeInTheDocument();
    await user.click(within(sales).getByRole('checkbox', { name: /View customers/ }));
    const inventory = screen.getByRole('group', { name: /Inventory/ });
    await user.click(within(inventory).getByRole('checkbox', { name: 'Select all in Inventory' }));
    expect(within(inventory).getByText('2 of 2 selected')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Sales viewer + Warehouse manager')).toBeInTheDocument();
    expect(api.requests[0]).toEqual({
      name: 'Sales viewer + Warehouse manager',
      description: null,
      permissions: ['Sales.Customers.View', 'Inventory.Warehouses.Manage', 'Inventory.Warehouses.View'],
    });
  });

  it('validates the name and shows a taken name on its field', async () => {
    mockRolesApi([platformAdministrator, viewer]);
    const user = userEvent.setup();
    renderWithProviders(<RolesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New role' }));
    await screen.findByRole('group', { name: /Sales/ });
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Name is required.')).toBeInTheDocument();

    await user.type(screen.getByLabelText(/Name/), 'customers viewer');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Another role already has this name.')).toBeInTheDocument();
    expect(screen.getByLabelText(/Name/)).toHaveAccessibleDescription('Another role already has this name.');
  });

  it('shows a taken name on its field in Arabic', async () => {
    await i18n.changeLanguage('ar');
    mockRolesApi([platformAdministrator, viewer]);
    const user = userEvent.setup();
    renderWithProviders(<RolesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'دور جديد' }));
    await screen.findByRole('group', { name: /المبيعات/ });
    await user.type(screen.getByLabelText(/الاسم/), 'customers viewer');
    await user.click(screen.getByRole('button', { name: 'حفظ' }));

    expect(await screen.findByText('يوجد دور آخر بهذا الاسم.')).toBeInTheDocument();
    expect(screen.getByLabelText(/الاسم/)).toHaveAccessibleDescription('يوجد دور آخر بهذا الاسم.');
  });

  it("names a refused permission from the error's params, and shows a refusal no field owns above the form with its code", async () => {
    mockRolesApi([platformAdministrator, viewer]);
    const user = userEvent.setup();
    renderWithProviders(<RolesPage />, { permissions: manage });
    server.use(
      http.post(`${base}/roles`, () =>
        problemResponse(400, [{ code: ErrorCodes.Authorization.Role.Permission.Unknown, field: 'Permissions', params: { code: 'Sales.Customers.Export' } }]),
      ),
    );

    await user.click(await screen.findByRole('button', { name: 'New role' }));
    await screen.findByRole('group', { name: /Sales/ });
    await user.type(screen.getByLabelText(/Name/), 'Exporters');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText("'Sales.Customers.Export' is not in the permission catalog, or it is deprecated.")).toBeInTheDocument();

    server.use(http.post(`${base}/roles`, () => problemResponse(409, [{ code: ErrorCodes.Authorization.Role.SystemReadOnly }])));
    await user.click(screen.getByRole('button', { name: 'Save' }));

    const alert = await screen.findByText('The role could not be saved.');
    const box = alert.closest('[role="alert"]')!;
    expect(box).toHaveTextContent('A system role cannot be changed or deleted. Create another role instead.');
    expect(box).toHaveTextContent(ErrorCodes.Authorization.Role.SystemReadOnly);
  });

  it('edits a role and keeps a deprecated permission only as removable', async () => {
    const legacy = role({ id: 'r-3', name: 'Legacy', permissions: ['Sales.Customers.Export', 'Sales.Customers.View'] });
    const api = mockRolesApi([legacy]);
    const user = userEvent.setup();
    renderWithProviders(<RolesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'Edit Legacy' }));
    const exportBox = await screen.findByRole('checkbox', { name: /Export customers/ });
    expect(exportBox).toBeChecked();
    await user.click(exportBox);
    expect(exportBox).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(api.requests[0]?.permissions).toEqual(['Sales.Customers.View']));
  });

  it('opens the system role read-only', async () => {
    mockRolesApi([platformAdministrator]);
    const user = userEvent.setup();
    renderWithProviders(<RolesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'View Platform Administrator' }));
    expect(await screen.findByText('System role: read-only.')).toBeInTheDocument();
    expect(await screen.findByRole('checkbox', { name: /Manage roles/ })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
  });

  it('shows who holds a role, and deletes a role after confirmation', async () => {
    mockRolesApi([platformAdministrator, viewer]);
    const user = userEvent.setup();
    renderWithProviders(<RolesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'Users Customers viewer' }));
    const dialog = screen.getByRole('dialog');
    expect(await within(dialog).findByText('ahmed')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Close' }));

    await user.click(screen.getByRole('button', { name: 'Delete Customers viewer' }));
    expect(screen.getByText('Delete the role Customers viewer? Its 1 users lose its permissions at once.')).toBeInTheDocument();
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(screen.queryByText('Customers viewer')).not.toBeInTheDocument());
  });

  it('is read-only without Roles.Manage', async () => {
    mockRolesApi([viewer]);
    renderWithProviders(<RolesPage />, { permissions: ['Authorization.Roles.View'] });

    expect(await screen.findByRole('button', { name: 'View Customers viewer' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New role' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete Customers viewer' })).not.toBeInTheDocument();
  });

  it('groups permissions by service in Arabic', async () => {
    await i18n.changeLanguage('ar');
    mockRolesApi([]);
    const user = userEvent.setup();
    renderWithProviders(<RolesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'دور جديد' }));
    const sales = await screen.findByRole('group', { name: /المبيعات/ });
    expect(within(sales).getByRole('checkbox', { name: /عرض العملاء/ })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: /المخزون/ })).toBeInTheDocument();
  });
});
