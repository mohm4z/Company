import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { ErrorCodes } from '@shared/api/generated/errors/errorCodes';
import type { WarehouseDto, WarehouseRequest } from '@shared/api/generated/inventory/model';
import { env } from '@shared/config/env';
import { i18n } from '@shared/i18n/config';
import { problemResponse } from '@test/fixtures/problems';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { WarehousesPage } from '.';

const url = `${env.apiBaseUrl}/inventory/warehouses`;
const manage = ['Inventory.Warehouses.View', 'Inventory.Warehouses.Manage'];

/** In-memory backend for the warehouses endpoints, scoped to these tests (dev mode uses the real API). */
function mockWarehousesApi(initial: WarehouseDto[] = []) {
  let warehouses = [...initial];
  const requests: WarehouseRequest[] = [];
  const toDto = (id: string, body: WarehouseRequest, version = 1): WarehouseDto => ({
    id,
    code: body.code,
    name: body.name,
    location: body.location,
    createdAtUtc: '2026-12-07T10:00:00Z',
    updatedAtUtc: null,
    version,
  });

  server.use(
    http.get(url, () => HttpResponse.json({ items: warehouses, totalCount: warehouses.length, page: 1, pageSize: 10 })),
    http.post(url, async ({ request }) => {
      const body = (await request.json()) as WarehouseRequest;
      requests.push(body);
      if (warehouses.some((w) => w.code === body.code)) {
        return problemResponse(409, [{ code: ErrorCodes.Inventory.Warehouse.Code.Taken, field: 'Code' }]);
      }
      const created = toDto(`id-${warehouses.length + 1}`, body);
      warehouses = [...warehouses, created];
      return HttpResponse.json(created, { status: 201 });
    }),
    http.put(`${url}/:id`, async ({ params, request }) => {
      const body = (await request.json()) as WarehouseRequest;
      requests.push(body);
      const current = warehouses.find((w) => w.id === params.id);
      // Like the API (round-2 B-01): a version other than the current one is someone else's newer save.
      if (current && body.version !== current.version) {
        return problemResponse(409, [{ code: ErrorCodes.Platform.Concurrency.Conflict }]);
      }
      const updated = toDto(String(params.id), body, (current?.version ?? 0) + 1);
      warehouses = warehouses.map((w) => (w.id === params.id ? updated : w));
      return HttpResponse.json(updated);
    }),
    http.delete(`${url}/:id`, ({ params }) => {
      warehouses = warehouses.filter((w) => w.id !== params.id);
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return { requests };
}

const cairo: WarehouseDto = {
  id: 'id-1',
  code: 'WH-CAI-01',
  name: 'Cairo Main Warehouse',
  location: 'Cairo',
  createdAtUtc: '2026-12-07T10:00:00Z',
  updatedAtUtc: null,
  version: 3,
};

describe('warehouses', () => {
  it('lists warehouses with code, name and location', async () => {
    mockWarehousesApi([cairo]);
    renderWithProviders(<WarehousesPage />, { permissions: manage });

    expect(screen.getByRole('heading', { level: 1, name: 'Warehouses' })).toBeInTheDocument();
    const row = (await screen.findByText('WH-CAI-01')).closest('tr')!;
    expect(within(row).getByText('Cairo Main Warehouse')).toBeInTheDocument();
    expect(within(row).getByText('Cairo')).toBeInTheDocument();
  });

  it('shows the empty state when there are no warehouses', async () => {
    mockWarehousesApi();
    renderWithProviders(<WarehousesPage />, { permissions: manage });
    expect(await screen.findByText('No warehouses yet')).toBeInTheDocument();
  });

  it('creates a warehouse, validating input and upper-casing the code', async () => {
    const api = mockWarehousesApi();
    const user = userEvent.setup();
    renderWithProviders(<WarehousesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New warehouse' }));
    await user.type(screen.getByLabelText(/Code/), 'x!');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText("Use 2-20 characters: letters, digits and '-'.")).toBeInTheDocument();
    expect(screen.getByText('Name is required.')).toBeInTheDocument();

    await user.clear(screen.getByLabelText(/Code/));
    await user.type(screen.getByLabelText(/Code/), 'wh-alx-01');
    await user.type(screen.getByLabelText(/Name/), 'Alexandria Port');
    await user.type(screen.getByLabelText(/Location/), 'Alexandria');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('WH-ALX-01')).toBeInTheDocument();
    expect(api.requests[0]).toEqual({ code: 'WH-ALX-01', name: 'Alexandria Port', location: 'Alexandria' });
  });

  it('shows the server conflict on the code field', async () => {
    mockWarehousesApi([cairo]);
    const user = userEvent.setup();
    renderWithProviders(<WarehousesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New warehouse' }));
    await user.type(screen.getByLabelText(/Code/), 'wh-cai-01');
    await user.type(screen.getByLabelText(/Name/), 'Duplicate');
    await user.type(screen.getByLabelText(/Location/), 'Giza');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    // The catalog's message of BUS-INV-0001, on the code field.
    expect(await screen.findByText('Another warehouse already uses this code.')).toBeInTheDocument();
    expect(screen.getByLabelText(/Code/)).toHaveAccessibleDescription('Another warehouse already uses this code.');
  });

  it('shows the server conflict on the code field in Arabic', async () => {
    mockWarehousesApi([cairo]);
    await i18n.changeLanguage('ar');
    try {
      const user = userEvent.setup();
      renderWithProviders(<WarehousesPage />, { permissions: manage });

      await user.click(await screen.findByRole('button', { name: 'مستودع جديد' }));
      await user.type(screen.getByLabelText(/الكود/), 'wh-cai-01');
      await user.type(screen.getByLabelText(/الاسم/), 'Duplicate');
      await user.type(screen.getByLabelText(/الموقع/), 'Giza');
      await user.click(screen.getByRole('button', { name: 'حفظ' }));

      const message = 'يوجد مستودع آخر يستخدم هذا الرمز.';
      expect(await screen.findByText(message)).toBeInTheDocument();
      expect(screen.getByLabelText(/الكود/)).toHaveAccessibleDescription(message);
    } finally {
      await i18n.changeLanguage('en');
    }
  });

  it('edits a warehouse', async () => {
    mockWarehousesApi([cairo]);
    const user = userEvent.setup();
    renderWithProviders(<WarehousesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'Edit WH-CAI-01' }));
    const location = screen.getByLabelText(/Location/);
    expect(location).toHaveValue('Cairo');
    await user.clear(location);
    await user.type(location, '6th of October');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('6th of October')).toBeInTheDocument();
  });

  it('sends the version it read and says so when someone else saved first', async () => {
    // The list shows version 3; another user saves before this one does, so the API is already at 4.
    const { requests } = mockWarehousesApi([cairo]);
    const user = userEvent.setup();
    renderWithProviders(<WarehousesPage />, { permissions: manage });
    await user.click(await screen.findByRole('button', { name: 'Edit WH-CAI-01' }));
    server.use(
      http.put(`${url}/:id`, async ({ request }) => {
        requests.push((await request.json()) as WarehouseRequest);
        return problemResponse(409, [{ code: ErrorCodes.Platform.Concurrency.Conflict }]);
      }),
    );

    await user.type(screen.getByLabelText(/Location/), ' East');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    const alert = await screen.findByText('Someone else changed this record after you opened it');
    expect(alert.closest('[role="alert"]')).toHaveTextContent(ErrorCodes.Platform.Concurrency.Conflict);
    expect(requests.at(-1)?.version).toBe(3);
    // Not blamed on the code field.
    expect(screen.queryByText('Another warehouse already uses this code.')).not.toBeInTheDocument();
  });

  it('deletes a warehouse after confirmation', async () => {
    mockWarehousesApi([cairo]);
    const user = userEvent.setup();
    renderWithProviders(<WarehousesPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'Delete WH-CAI-01' }));
    expect(screen.getByText('Delete Cairo Main Warehouse (WH-CAI-01)? This cannot be undone.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Delete' }));

    await waitFor(() => expect(screen.queryByText('WH-CAI-01')).not.toBeInTheDocument());
    expect(await screen.findByText('No warehouses yet')).toBeInTheDocument();
  });

  it('hides write actions without the manage permission', async () => {
    mockWarehousesApi([cairo]);
    renderWithProviders(<WarehousesPage />, { permissions: ['Inventory.Warehouses.View'] });

    expect(await screen.findByText('WH-CAI-01')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New warehouse' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit WH-CAI-01' })).not.toBeInTheDocument();
  });

  it('links to the warehouse history in the audit module with Audit.Records.View', async () => {
    mockWarehousesApi([cairo]);
    renderWithProviders(<WarehousesPage />, { permissions: ['Inventory.Warehouses.View', 'Audit.Records.View'] });

    const link = await screen.findByRole('link', { name: 'History WH-CAI-01' });
    expect(link).toHaveAttribute('href', '/audit/history/Inventory/Warehouse/id-1');
  });

  it('hides the history link without Audit.Records.View', async () => {
    mockWarehousesApi([cairo]);
    renderWithProviders(<WarehousesPage />, { permissions: manage });

    expect(await screen.findByText('WH-CAI-01')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'History WH-CAI-01' })).not.toBeInTheDocument();
  });
});
