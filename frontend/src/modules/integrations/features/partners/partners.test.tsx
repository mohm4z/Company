import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http } from 'msw';
import { ErrorCodes } from '@shared/api/problemDetails';
import { i18n } from '@shared/i18n/config';
import { problemResponse } from '@test/fixtures/problems';
import { createIntegrationMock, integrationBase, seedPartner, seedState } from '@test/msw/integrations/handlers';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { PartnerPage, PartnersPage } from '.';

const permissions = ['Integration.Connections.View', 'Integration.Connections.Manage', 'Integration.Secrets.Manage'];

function setupPartner(state = seedState()) {
  const mock = createIntegrationMock(state);
  server.use(...mock.handlers);
  renderWithProviders(<PartnerPage />, { route: '/integrations/partners/acme', path: '/integrations/partners/:partnerId', permissions });
  return { ...mock, user: userEvent.setup() };
}

describe('integration partners', () => {
  it('lists partners with their active keys', async () => {
    const mock = createIntegrationMock();
    server.use(...mock.handlers);
    renderWithProviders(<PartnersPage />, { permissions });

    const row = (await screen.findByRole('link', { name: 'Acme Registry' })).closest('tr')!;
    expect(row).toHaveTextContent('acme');
    expect(row).toHaveTextContent('Enabled');
    expect(screen.getByRole('button', { name: 'New partner' })).toBeInTheDocument();
  });

  it('creates a partner and opens it', async () => {
    const mock = createIntegrationMock();
    server.use(...mock.handlers);
    const user = userEvent.setup();
    renderWithProviders(<PartnersPage />, { route: '/integrations/partners', path: '/integrations/partners', permissions });

    await user.click(await screen.findByRole('button', { name: 'New partner' }));
    await waitFor(() => expect(screen.getByRole('combobox', { name: /Connector/ })).toHaveValue('mockpartner'));
    await user.type(screen.getByRole('textbox', { name: /Partner id/ }), 'Bad Id');
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Globex');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(screen.getAllByText(/Lower-case letters/).length).toBeGreaterThan(0);
    expect(mock.requests.some((r) => r.method === 'PUT')).toBe(false);

    await user.clear(screen.getByRole('textbox', { name: /Partner id/ }));
    await user.type(screen.getByRole('textbox', { name: /Partner id/ }), 'globex');
    await user.click(screen.getByRole('checkbox', { name: 'party.verification-revoked' }));
    await user.type(screen.getByRole('textbox', { name: /Allowed addresses/ }), '10.0.0.0/8{enter}192.168.1.5');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/integrations/partners/globex'));
    const put = mock.requests.find((r) => r.method === 'PUT' && r.path === '/partners/globex')!;
    expect(put.headers.get('If-Match')).toBeNull();
    expect(put.body).toEqual({
      connectorId: 'mockpartner',
      name: 'Globex',
      allowedEvents: ['party.verification-revoked'],
      allowedQueries: [],
      ipAllowList: ['10.0.0.0/8', '192.168.1.5'],
      rateLimitPerMinute: 600,
    });
  });

  it.each([
    ['en', 'New partner', 'Save', 'The rate limit must be between 1 and 10000 requests per minute.'],
    ['ar', 'شريك جديد', 'حفظ', 'يجب أن يكون حد الطلبات بين 1 و10000 طلبًا في الدقيقة.'],
  ])('lists the reasons a save was refused in %s, with their params', async (lng, newPartner, save, message) => {
    await i18n.changeLanguage(lng);
    try {
      const mock = createIntegrationMock();
      // The first matching handler answers: the refusal goes before the mock's own.
      server.use(
        http.put(`${integrationBase}/partners/:id`, () =>
          problemResponse(400, [{ code: ErrorCodes.Integration.Partner.RateLimit.Invalid, field: 'RateLimitPerMinute', params: { max: 10000 } }]),
        ),
        ...mock.handlers,
      );
      const user = userEvent.setup();
      renderWithProviders(<PartnersPage />, { route: '/integrations/partners', path: '/integrations/partners', permissions });

      await user.click(await screen.findByRole('button', { name: newPartner }));
      await waitFor(() => expect(screen.getAllByRole('combobox')[0]).toHaveValue('mockpartner'));
      await user.type(screen.getAllByRole('textbox')[0]!, 'globex');
      await user.type(screen.getAllByRole('textbox')[1]!, 'Globex');
      await user.click(screen.getByRole('button', { name: save }));

      expect(await screen.findByText(message)).toBeInTheDocument();
    } finally {
      await i18n.changeLanguage('en');
    }
  });

  it('creates a key and shows its secret once, with a copy button', async () => {
    const mock = setupPartner();
    const { user } = mock;

    await user.click(await screen.findByRole('button', { name: 'Create key' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Create key' }));

    const dialog = await screen.findByRole('dialog', { name: 'Key created' });
    expect(within(dialog).getByText('Copy the secret now')).toBeInTheDocument();
    expect(within(dialog).getByText('whsec_mock_ONLY_SHOWN_ONCE')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Copy secret' })).toBeInTheDocument();
    const post = mock.requests.find((r) => r.method === 'POST' && r.path === '/partners/acme/keys')!;
    expect(post.headers.get('Idempotency-Key')).toBeNull();
    expect(post.body).toEqual({ expiresAtUtc: null });

    await user.click(within(dialog).getByRole('button', { name: 'I have stored it' }));
    await waitFor(() => expect(screen.queryByText('whsec_mock_ONLY_SHOWN_ONCE')).not.toBeInTheDocument());
    expect(await screen.findByText('key-2')).toBeInTheDocument();
  });

  it('revokes a key after confirmation', async () => {
    const mock = setupPartner();
    const { user } = mock;

    await user.click(await screen.findByRole('button', { name: 'Revoke key-old' }));
    const confirm = screen.getByRole('dialog', { name: 'Revoke this key?' });
    await user.click(within(confirm).getByRole('button', { name: 'Revoke' }));

    expect(await screen.findByText(/^Revoked /)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Revoke key-old' })).not.toBeInTheDocument();
    expect(mock.requests.find((r) => r.path === '/partners/acme/keys/key-old/revoke')!.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('disables a partner with If-Match and an Idempotency-Key', async () => {
    const mock = setupPartner();
    const { user } = mock;

    await user.click(await screen.findByRole('button', { name: 'Disable' }));

    expect(await screen.findByRole('button', { name: 'Enable' })).toBeInTheDocument();
    const post = mock.requests.find((r) => r.path === '/partners/acme/disable')!;
    expect(post.headers.get('If-Match')).toBe('"2"');
    expect(post.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('shows no change buttons when the partner allows none', async () => {
    setupPartner(seedState({ partners: [seedPartner({ actions: [], keys: [] })] }));

    expect(await screen.findByRole('heading', { level: 1, name: 'Acme Registry' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Edit|Disable|Create key/ })).not.toBeInTheDocument();
    expect(screen.getByText('No keys. Create one so the partner can sign its calls.')).toBeInTheDocument();
  });
});
