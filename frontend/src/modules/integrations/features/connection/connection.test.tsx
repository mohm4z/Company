import { ErrorCodes } from '@shared/api/problemDetails';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http } from 'msw';
import { i18n } from '@shared/i18n/config';
import { problemResponse } from '@test/fixtures/problems';
import { createIntegrationMock, integrationBase, seedConnection, seedState } from '@test/msw/integrations/handlers';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { ConnectionPage } from '.';
import { fieldsOf, fromText } from './lib/schemaForm';

const permissions = ['Integration.Connections.View', 'Integration.Connections.Manage', 'Integration.Secrets.Manage'];

function setup(state = seedState(), tab?: string) {
  const mock = createIntegrationMock(state);
  server.use(...mock.handlers);
  const user = userEvent.setup();
  renderWithProviders(<ConnectionPage />, {
    route: `/integrations/connections/mock-main${tab ? `?tab=${tab}` : ''}`,
    path: '/integrations/connections/:connectionId',
    permissions,
  });
  return { ...mock, user };
}

const last = (mock: ReturnType<typeof createIntegrationMock>, method: string, path: string) =>
  mock.requests.filter((r) => r.method === method && r.path === path).at(-1);

describe('integration connection', () => {
  it('builds the settings form from the connector schema and saves with If-Match', async () => {
    const mock = setup();
    const { user } = mock;

    expect(await screen.findByRole('heading', { level: 1, name: 'Mock partner (main)' })).toBeInTheDocument();
    const baseUrl = await screen.findByRole('textbox', { name: /baseUrl/ });
    expect(baseUrl).toHaveValue('http://mockpartner:8080');
    expect(screen.getByRole('combobox', { name: 'scenario' })).toHaveValue('ok');
    expect(screen.getByRole('spinbutton', { name: 'pageSize' })).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'verbose' })).not.toBeChecked();

    await user.clear(baseUrl);
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Required.')).toBeInTheDocument();
    expect(last(mock, 'PUT', '/connections/mock-main/settings')).toBeUndefined();

    await user.type(baseUrl, 'https://partner.example.com');
    await user.selectOptions(screen.getByRole('combobox', { name: 'scenario' }), 'all503');
    await user.type(screen.getByRole('spinbutton', { name: 'pageSize' }), '50');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Settings saved.')).toBeInTheDocument();
    const put = last(mock, 'PUT', '/connections/mock-main/settings')!;
    expect(put.headers.get('If-Match')).toBe('"3"');
    expect(put.body).toEqual({
      name: 'Mock partner (main)',
      logLevel: 'Masked',
      settings: { baseUrl: 'https://partner.example.com', scenario: 'all503', pageSize: 50, verbose: false },
    });
  });

  it.each([
    ['en', 'Save', 'A setting of the connection is not valid. Correct it and try again.', 'The name can be at most 200 characters.'],
    ['ar', 'حفظ', 'أحد إعدادات الاتصال غير صالح. صححه وحاول مرة أخرى.', 'يمكن أن يكون الاسم 200 حرفًا على الأكثر.'],
  ])("shows a refused save's errors in %s: a setting's on that setting, the others listed", async (lng, save, settingMessage, nameMessage) => {
    await i18n.changeLanguage(lng);
    try {
      const { user } = setup();
      const baseUrl = await screen.findByRole('textbox', { name: /baseUrl/ });
      server.use(
        http.put(`${integrationBase}/connections/:id/settings`, () =>
          problemResponse(400, [
            // A connector's own reason stays the English detail; the screen shows the catalog's message.
            { code: ErrorCodes.Integration.Connection.Settings.Invalid, field: 'settings.baseUrl' },
            { code: ErrorCodes.Integration.Connection.Name.TooLong, field: 'Name', params: { max: 200 } },
          ]),
        ),
      );

      await user.click(screen.getByRole('button', { name: save }));

      expect(await screen.findByText(settingMessage)).toBeInTheDocument();
      expect(baseUrl).toHaveAccessibleDescription(settingMessage);
      expect(screen.getByText(nameMessage).closest('[role="alert"]')).not.toHaveTextContent(settingMessage);
    } finally {
      await i18n.changeLanguage('en');
    }
  });

  it('says the connection was changed by someone else on 412 and reloads it', async () => {
    const mock = setup();
    server.use(http.put(`${integrationBase}/connections/:id/settings`, () => Response.json({ status: 412, title: 'Precondition Failed', codes: [ErrorCodes.Platform.Precondition.Failed] }, { status: 412 })));
    const { user } = mock;

    await screen.findByRole('textbox', { name: /baseUrl/ });
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Changed by someone else')).toBeInTheDocument();
    const before = mock.requests.filter((r) => r.method === 'GET' && r.path === '/connections/mock-main').length;
    await user.click(screen.getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(mock.requests.filter((r) => r.method === 'GET' && r.path === '/connections/mock-main').length).toBeGreaterThan(before));
  });

  it('sets a secret without ever showing its value', async () => {
    const mock = setup(seedState(), 'secrets');
    const { user } = mock;

    const row = (await screen.findByText('ApiKey')).closest('tr')!;
    expect(within(row).getByText('Set')).toBeInTheDocument();
    await user.click(within(row).getByRole('button', { name: 'Replace ApiKey' }));
    const value = screen.getByLabelText(/New value/);
    expect(value).toHaveAttribute('type', 'password');
    await user.type(value, 's3cr3t-value');
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    const put = last(mock, 'PUT', '/connections/mock-main/secrets/ApiKey')!;
    expect(put.body).toEqual({ value: 's3cr3t-value' });
    expect(put.headers.get('If-Match')).toBe('"3"');
    expect(screen.queryByText('s3cr3t-value')).not.toBeInTheDocument();
  });

  it('edits a policy within the API limits', async () => {
    const mock = setup(seedState(), 'policies');
    const { user } = mock;

    const row = (await screen.findByText('crm.create-customer')).closest('tr')!;
    await user.click(within(row).getByRole('button', { name: 'Edit crm.create-customer' }));
    const timeout = screen.getByRole('spinbutton', { name: 'Timeout (ms)' });
    await user.clear(timeout);
    await user.type(timeout, '50');
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('A whole number from 100 to 120000.')).toBeInTheDocument();

    await user.clear(timeout);
    await user.type(timeout, '8000');
    await user.click(screen.getByRole('checkbox', { name: /Keep requests/ }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    const put = last(mock, 'PUT', '/connections/mock-main/policies/crm.create-customer')!;
    expect(put.headers.get('If-Match')).toBe('"3"');
    expect(put.body).toMatchObject({ timeoutMs: 8000, maxAttempts: 8, ordered: true });
  });

  it('disables after confirmation and tests the connection', async () => {
    const mock = setup();
    const { user } = mock;

    await user.click(await screen.findByRole('button', { name: 'Disable' }));
    const dialog = screen.getByRole('dialog', { name: 'Disable Mock partner (main)?' });
    await user.click(within(dialog).getByRole('button', { name: 'Disable' }));

    expect(await screen.findByRole('button', { name: 'Enable' })).toBeInTheDocument();
    const post = last(mock, 'POST', '/connections/mock-main/disable')!;
    expect(post.headers.get('If-Match')).toBe('"3"');
    expect(post.headers.get('Idempotency-Key')).toBeTruthy();

    await user.click(screen.getByRole('button', { name: 'Test connection' }));
    expect(within(await screen.findByRole('status')).getByText('Success')).toBeInTheDocument();
  });

  it('shows no change buttons when the connection allows none', async () => {
    setup(seedState({ connections: [seedConnection({ actions: [] })] }));

    expect(await screen.findByText('You can view these settings but not change them.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /baseUrl/ })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Disable' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Test connection' })).not.toBeInTheDocument();
  });

  it('lists the bindings and the connection calls', async () => {
    const { user } = setup(seedState(), 'bindings');

    const crm = (await screen.findByText('crm')).closest('tr')!;
    expect(within(crm).getByText('Not bound')).toBeInTheDocument();
    expect(within(screen.getByText('party-verification').closest('tr')!).getByText('Uses this connection')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: 'Activity' }));
    expect(await screen.findAllByText('party-verification.verify')).toHaveLength(2);
    expect(screen.getByRole('link', { name: 'Open in the calls log' })).toHaveAttribute('href', '/integrations/activity?connectionId=mock-main');
  });
});

describe('settings schema form', () => {
  const fields = fieldsOf({
    type: 'object',
    properties: {
      url: { type: 'string', format: 'uri', maxLength: 20 },
      count: { type: ['integer', 'null'], minimum: 1, maximum: 5 },
      code: { type: 'string', pattern: '^[A-Z]{2}$' },
      extra: { type: 'object' },
    },
    required: ['url'],
  });
  const field = (name: string) => fields.find((f) => f.name === name)!;

  it('reads the kinds, limits and required names', () => {
    expect(fields.map((f) => [f.name, f.kind, f.required])).toEqual([
      ['url', 'url', true],
      ['count', 'integer', false],
      ['code', 'string', false],
      ['extra', 'json', false],
    ]);
  });

  it('checks values like the schema does', () => {
    expect(fromText(field('url'), '')).toEqual({ error: 'required' });
    expect(fromText(field('url'), 'not a url')).toEqual({ error: 'notUrl' });
    expect(fromText(field('url'), 'https://a.example/very/long/path')).toEqual({ error: 'tooLong' });
    expect(fromText(field('count'), '')).toEqual({ value: null });
    expect(fromText(field('count'), '2.5')).toEqual({ error: 'notNumber' });
    expect(fromText(field('count'), '9')).toEqual({ error: 'tooLarge' });
    expect(fromText(field('code'), 'abc')).toEqual({ error: 'pattern' });
    expect(fromText(field('extra'), '{"a":1}')).toEqual({ value: { a: 1 } });
    expect(fromText(field('extra'), '{oops')).toEqual({ error: 'notJson' });
  });
});
