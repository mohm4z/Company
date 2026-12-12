import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import type { CustomerDto, CustomerRequest, WarehouseDto } from '@shared/api/generated/sales/model';
import { ErrorCodes } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';
import { i18n } from '@shared/i18n/config';
import { problemResponse } from '@test/fixtures/problems';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { CustomersPage } from '.';

const url = `${env.apiBaseUrl}/sales/customers`;
const warehousesUrl = `${env.apiBaseUrl}/sales/warehouses`;
const manage = ['Sales.Customers.View', 'Sales.Customers.Manage'];

const cairo: WarehouseDto = { id: 'wh-1', code: 'WH-CAI-01', name: 'Cairo Main', location: 'Nasr City', syncedAtUtc: '2026-12-08T05:00:00Z' };
const alex: WarehouseDto = { id: 'wh-2', code: 'WH-ALX-01', name: 'Alexandria Port', location: 'Alexandria', syncedAtUtc: '2026-12-08T05:00:00Z' };

/** In-memory backend for the customers endpoints (+ Sales' warehouse copy), scoped to these tests (dev mode uses the real API). */
function mockCustomersApi(initial: CustomerDto[] = [], warehouses: WarehouseDto[] = [cairo, alex]) {
  let customers = [...initial];
  const requests: CustomerRequest[] = [];
  const listRequests: URLSearchParams[] = [];
  const toDto = (id: string, body: CustomerRequest): CustomerDto => {
    const warehouse = warehouses.find((w) => w.id === body.defaultWarehouseId);
    return {
      id,
      ...body,
      email: body.email.toLowerCase(),
      defaultWarehouseId: warehouse?.id ?? null,
      defaultWarehouseName: warehouse ? `${warehouse.code} - ${warehouse.name}` : null,
      defaultWarehouseActive: warehouse ? true : null,
      // Like the API with the mock registry: a given tax number comes back Verified with the registry's name.
      taxNumber: body.taxNumber ?? null,
      taxNumberStatus: body.taxNumber ? 'Verified' : null,
      verifiedLegalName: body.taxNumber ? 'Registry Name LLC' : null,
      taxNumberVerifiedAtUtc: body.taxNumber ? '2026-12-12T10:00:00Z' : null,
      crmCustomerId: null,
      createdAtUtc: '2026-12-07T10:00:00Z',
      version: (body.version ?? 0) + 1,
      updatedAtUtc: null,
    };
  };

  server.use(
    http.get(warehousesUrl, () => HttpResponse.json(warehouses)),
    // Cursor paging like the API: the cursor here is simply the index of the next row; the total only when asked.
    http.get(url, ({ request }) => {
      const query = new URL(request.url).searchParams;
      listRequests.push(query);
      const pageSize = Number(query.get('pageSize') ?? 10);
      const start = Number(query.get('cursor') ?? 0);
      const items = customers.slice(start, start + pageSize);
      const nextCursor = start + pageSize < customers.length ? String(start + pageSize) : null;
      const totalCount = query.get('includeTotal') === 'true' ? customers.length : null;
      return HttpResponse.json({ items, nextCursor, totalCount });
    }),
    http.post(url, async ({ request }) => {
      const body = (await request.json()) as CustomerRequest;
      requests.push(body);
      if (customers.some((c) => c.email === body.email.toLowerCase())) {
        return problemResponse(409, [{ code: ErrorCodes.Sales.Customer.Email.Taken, field: 'Email' }]);
      }
      const created = toDto(`id-${customers.length + 1}`, body);
      customers = [...customers, created];
      return HttpResponse.json(created, { status: 201 });
    }),
    http.put(`${url}/:id`, async ({ params, request }) => {
      const body = (await request.json()) as CustomerRequest;
      requests.push(body);
      const updated = toDto(String(params.id), body);
      customers = customers.map((c) => (c.id === params.id ? updated : c));
      return HttpResponse.json(updated);
    }),
    http.delete(`${url}/:id`, ({ params }) => {
      customers = customers.filter((c) => c.id !== params.id);
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return { requests, listRequests };
}

const ahmed: CustomerDto = {
  id: 'id-1',
  name: 'Ahmed Ali',
  email: 'ahmed@example.com',
  phone: '+20 100 123 4567',
  defaultWarehouseId: null,
  defaultWarehouseName: null,
  defaultWarehouseActive: null,
  taxNumber: null,
  taxNumberStatus: null,
  verifiedLegalName: null,
  taxNumberVerifiedAtUtc: null,
  crmCustomerId: null,
  version: 1,
  createdAtUtc: '2026-12-07T10:00:00Z',
  updatedAtUtc: null,
};

describe('customers', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('lists customers with name, email and phone', async () => {
    mockCustomersApi([ahmed]);
    renderWithProviders(<CustomersPage />, { permissions: manage });

    expect(screen.getByRole('heading', { level: 1, name: 'Customers' })).toBeInTheDocument();
    const row = (await screen.findByText('Ahmed Ali')).closest('tr')!;
    expect(within(row).getByText('ahmed@example.com')).toBeInTheDocument();
    expect(within(row).getByText('+20 100 123 4567')).toBeInTheDocument();
  });

  it('shows the empty state when there are no customers', async () => {
    mockCustomersApi();
    renderWithProviders(<CustomersPage />, { permissions: manage });
    expect(await screen.findByText('No customers yet')).toBeInTheDocument();
  });

  it('creates a customer, validating input first', async () => {
    mockCustomersApi();
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Name is required.')).toBeInTheDocument();

    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Sara Hassan')).toBeInTheDocument();
  });

  it('offers the warehouses copied from Inventory and saves the chosen one', async () => {
    const { requests } = mockCustomersApi();
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    const select = await screen.findByLabelText('Default warehouse');
    expect(within(select).getByRole('option', { name: 'WH-CAI-01 - Cairo Main (Nasr City)' })).toBeInTheDocument();
    expect(within(select).getByRole('option', { name: 'WH-ALX-01 - Alexandria Port (Alexandria)' })).toBeInTheDocument();

    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.selectOptions(select, 'wh-2');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    const row = (await screen.findByText('Sara Hassan')).closest('tr')!;
    expect(within(row).getByText('WH-ALX-01 - Alexandria Port')).toBeInTheDocument();
    expect(requests.at(-1)?.defaultWarehouseId).toBe('wh-2');
  });

  it('sends no warehouse when none is picked, and flags one deleted in Inventory', async () => {
    const deletedOne: CustomerDto = {
      ...ahmed,
      defaultWarehouseId: 'wh-old',
      defaultWarehouseName: 'WH-OLD-01 - Old Depot',
      defaultWarehouseActive: false,
    };
    const { requests } = mockCustomersApi([deletedOne]);
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    const row = (await screen.findByText('Ahmed Ali')).closest('tr')!;
    expect(within(row).getByText('deleted in Inventory')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Edit Ahmed Ali' }));
    const select = await screen.findByLabelText('Default warehouse');
    expect(select).toHaveValue('wh-old');
    await user.selectOptions(select, '');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(requests.at(-1)?.defaultWarehouseId).toBeNull());
  });

  it('pages with the cursor and counts once per search', async () => {
    const many = Array.from({ length: 12 }, (_, i) => ({ ...ahmed, id: `id-${i}`, name: `Customer ${String(i).padStart(2, '0')}`, email: `c${i}@example.com` }));
    const { listRequests } = mockCustomersApi(many);
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    expect(await screen.findByText('Customer 00')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText('Customer 11')).toBeInTheDocument();
    expect(screen.queryByText('Customer 00')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled();

    await user.click(screen.getByRole('button', { name: 'Previous' }));
    expect(await screen.findByText('Customer 00')).toBeInTheDocument();

    // Only first-page requests count; the second page reuses that total.
    const pageTwo = listRequests.filter((q) => q.get('cursor') === '10');
    expect(pageTwo).toHaveLength(1);
    expect(pageTwo[0]?.get('includeTotal')).toBeNull();
    expect(listRequests.filter((q) => q.get('includeTotal') === 'true').every((q) => q.get('cursor') === null)).toBe(true);
  });

  it('shows the server conflict on the email field', async () => {
    mockCustomersApi([ahmed]);
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    await user.type(screen.getByLabelText(/Name/), 'Someone');
    await user.type(screen.getByLabelText(/Email/), 'AHMED@example.com');
    await user.type(screen.getByLabelText(/Phone/), '0123456');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    // The catalog's message of BUS-SAL-0001, on the email field.
    expect(await screen.findByText('Another customer already uses this email.')).toBeInTheDocument();
    expect(screen.getByLabelText(/Email/)).toHaveAccessibleDescription('Another customer already uses this email.');
  });

  it('shows the error reference when the list fails on the server', async () => {
    server.use(
      http.get(url, () =>
        HttpResponse.json({ title: 'An unexpected error occurred.', status: 500, errorId: '7K3Q-9XMA', traceId: '4bf92f3577b34da6a3ce929d0e0e4736' }, { status: 500 }),
      ),
    );
    renderWithProviders(<CustomersPage />, { permissions: manage });

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('7K3Q-9XMA');
    expect(within(alert).getByRole('button', { name: 'Copy the reference number' })).toBeInTheDocument();
    expect(within(alert).getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });

  it('shows the error reference under the form when a save fails on the server', async () => {
    mockCustomersApi();
    server.use(http.post(url, () => HttpResponse.json({ title: 'Bad Gateway', status: 502, errorId: 'X2M4-PQ7T' }, { status: 502 })));
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('X2M4-PQ7T')).toBeInTheDocument();
  });

  it('sends the same idempotency key when a failed save is sent again, and a new one after a create', async () => {
    mockCustomersApi();
    const keys: (string | null)[] = [];
    let failNext = true;
    server.use(
      http.post(url, async ({ request }) => {
        keys.push(request.headers.get('Idempotency-Key'));
        if (failNext) {
          failNext = false;
          return HttpResponse.json({ title: 'Gateway Timeout', status: 504, errorId: 'T1M3-0UT0' }, { status: 504 });
        }
        const body = (await request.json()) as CustomerRequest;
        return HttpResponse.json({ ...ahmed, id: 'id-9', ...body }, { status: 201 });
      }),
    );
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('T1M3-0UT0')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    await user.click(screen.getByRole('button', { name: 'New customer' }));
    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(keys).toHaveLength(3));
    expect(keys[0]).toBeTruthy();
    expect(keys[1]).toBe(keys[0]);
    expect(keys[2]).not.toBe(keys[0]);
  });

  it('shows the server validation messages on their fields and no reference', async () => {
    mockCustomersApi();
    server.use(
      http.post(url, () =>
        problemResponse(400, [
          { code: ErrorCodes.Sales.Customer.Phone.Invalid, field: 'Phone' },
          { code: ErrorCodes.Sales.Customer.Name.TooLong, field: 'Name', params: { max: 200 } },
        ]),
      ),
    );
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    const phoneMessage = "Phone may contain only digits, spaces, '+', '-' and parentheses.";
    expect(await screen.findByText(phoneMessage)).toBeInTheDocument();
    expect(screen.getByLabelText(/Phone/)).toHaveAccessibleDescription(phoneMessage);
    // The params fill the catalog message's placeholders.
    expect(screen.getByLabelText(/Name/)).toHaveAccessibleDescription('Name can be at most 200 characters.');
    expect(screen.queryByText('Reference number:')).not.toBeInTheDocument();
  });

  it('sends the tax number and shows the verified chip', async () => {
    const { requests } = mockCustomersApi();
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.type(screen.getByLabelText(/Tax number/), '300123456700003');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    const row = (await screen.findByText('Sara Hassan')).closest('tr')!;
    expect(within(row).getByText('300123456700003')).toBeInTheDocument();
    expect(within(row).getByText('Verified')).toBeInTheDocument();
    expect(requests.at(-1)?.taxNumber).toBe('300123456700003');
  });

  it('shows a revoked tax number and the CRM id once the CRM has the customer', async () => {
    mockCustomersApi([
      { ...ahmed, taxNumber: '300999888700003', taxNumberStatus: 'Revoked', crmCustomerId: 'CRM-000123' },
      { ...ahmed, id: 'id-2', name: 'Mona Saleh', email: 'mona@example.com' },
    ]);
    renderWithProviders(<CustomersPage />, { permissions: manage });

    const revoked = (await screen.findByText('Ahmed Ali')).closest('tr')!;
    expect(within(revoked).getByText('300999888700003')).toBeInTheDocument();
    expect(within(revoked).getByText('Revoked')).toBeInTheDocument();
    expect(within(revoked).getByText('CRM-000123')).toBeInTheDocument();
    const pending = screen.getByText('Mona Saleh').closest('tr')!;
    expect(within(pending).getByTitle('Not in the CRM yet (sent in the background).')).toBeInTheDocument();
  });

  it('sends no tax number when the field is empty, and checks its format before saving', async () => {
    const { requests } = mockCustomersApi();
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.type(screen.getByLabelText(/Tax number/), 'a!');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText("Tax number: 3-30 letters, digits or '-'.")).toBeInTheDocument();
    expect(requests).toHaveLength(0);

    await user.clear(screen.getByLabelText(/Tax number/));
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(requests).toHaveLength(1));
    expect(requests[0]?.taxNumber).toBeNull();
  });

  it('shows the registry refusal (422) on the tax number field, without a reference', async () => {
    mockCustomersApi();
    server.use(
      http.post(url, () => problemResponse(422, [{ code: ErrorCodes.Sales.Customer.TaxNumber.Rejected, field: 'TaxNumber' }])),
    );
    await i18n.changeLanguage('ar');
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'عميل جديد' }));
    await user.type(screen.getByLabelText(/الاسم/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/البريد/), 'sara@example.com');
    await user.type(screen.getByLabelText(/الهاتف/), '01012345678');
    await user.type(screen.getByLabelText(/الرقم الضريبي/), '300123456789000');
    await user.click(screen.getByRole('button', { name: 'حفظ' }));

    // The Arabic catalog message of INT-SAL-0001, on the tax number field.
    const message = 'سجل الضرائب لا يعرف هذا الرقم الضريبي. تحقق منه وحاول مرة أخرى.';
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.getByLabelText(/الرقم الضريبي/)).toHaveAccessibleDescription(message);
    expect(screen.queryByText(/رقم المرجع/)).not.toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it.each([
    [ErrorCodes.Sales.Customer.TaxNumber.VerificationUnavailable, 'Tax number verification is unavailable. Nothing was saved; try again later.'],
    [ErrorCodes.Sales.Customer.TaxNumber.VerificationTimedOut, 'The tax registry did not answer in time. Nothing was saved; try again later.'],
  ])('explains a 503 %s with its code and error reference', async (code, message) => {
    mockCustomersApi();
    server.use(http.post(url, () => problemResponse(503, [{ code }], { errorId: 'V3R1-FY00' })));
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'New customer' }));
    await user.type(screen.getByLabelText(/Name/), 'Sara Hassan');
    await user.type(screen.getByLabelText(/Email/), 'sara@example.com');
    await user.type(screen.getByLabelText(/Phone/), '01012345678');
    await user.type(screen.getByLabelText(/Tax number/), '300123456799999');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The customer could not be saved.');
    expect(within(alert).getByText(message)).toBeInTheDocument();
    expect(within(alert).getByText(code)).toBeInTheDocument();
    expect(within(alert).getByText('V3R1-FY00')).toBeInTheDocument();
  });

  it('shows the error reference when a delete fails on the server', async () => {
    mockCustomersApi([ahmed]);
    server.use(http.delete(`${url}/:id`, () => HttpResponse.json({ status: 500, errorId: 'Q9W8-E7R6' }, { status: 500 })));
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'Delete Ahmed Ali' }));
    await user.click(screen.getByRole('button', { name: 'Delete' }));

    expect(await screen.findByText('Q9W8-E7R6')).toBeInTheDocument();
  });

  it('edits a customer', async () => {
    mockCustomersApi([ahmed]);
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'Edit Ahmed Ali' }));
    const name = screen.getByLabelText(/Name/);
    expect(name).toHaveValue('Ahmed Ali');
    await user.clear(name);
    await user.type(name, 'Ahmed Mostafa');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Ahmed Mostafa')).toBeInTheDocument();
  });

  it('deletes a customer after confirmation', async () => {
    mockCustomersApi([ahmed]);
    const user = userEvent.setup();
    renderWithProviders(<CustomersPage />, { permissions: manage });

    await user.click(await screen.findByRole('button', { name: 'Delete Ahmed Ali' }));
    expect(screen.getByText('Delete Ahmed Ali? This cannot be undone.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Delete' }));

    await waitFor(() => expect(screen.queryByText('Ahmed Ali')).not.toBeInTheDocument());
    expect(await screen.findByText('No customers yet')).toBeInTheDocument();
  });

  it('hides write actions without the manage permission', async () => {
    mockCustomersApi([ahmed]);
    renderWithProviders(<CustomersPage />, { permissions: ['Sales.Customers.View'] });

    expect(await screen.findByText('Ahmed Ali')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New customer' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit Ahmed Ali' })).not.toBeInTheDocument();
  });

  it('links to the customer history in the audit module with Audit.Records.View', async () => {
    mockCustomersApi([ahmed]);
    renderWithProviders(<CustomersPage />, { permissions: ['Sales.Customers.View', 'Audit.Records.View'] });

    const link = await screen.findByRole('link', { name: 'History Ahmed Ali' });
    expect(link).toHaveAttribute('href', '/audit/history/Sales/Customer/id-1');
  });

  it('hides the history link without Audit.Records.View', async () => {
    mockCustomersApi([ahmed]);
    renderWithProviders(<CustomersPage />, { permissions: manage });

    expect(await screen.findByText('Ahmed Ali')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'History Ahmed Ali' })).not.toBeInTheDocument();
  });
});
