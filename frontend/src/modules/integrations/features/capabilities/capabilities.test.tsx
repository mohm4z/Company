import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createIntegrationMock, seedState } from '@test/msw/integrations/handlers';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { CapabilitiesPage } from '.';

const permissions = ['Integration.Connections.View', 'Integration.Connections.Manage'];

const row = async (capability: string) => (await within(await screen.findByRole('table', { name: 'Capabilities' })).findByText(capability)).closest('tr')!;

function setup(state = seedState()) {
  const mock = createIntegrationMock(state);
  server.use(...mock.handlers);
  renderWithProviders(<CapabilitiesPage />, { permissions });
  return { ...mock, user: userEvent.setup() };
}

describe('integration capabilities', () => {
  it('lists each capability with its connection and operations, and the callers read-only', async () => {
    setup();

    const verify = await row('party-verification');
    expect(within(verify).getByRole('link', { name: 'Mock partner (main)' })).toHaveAttribute('href', '/integrations/connections/mock-main');
    expect(within(verify).getByText('party-verification.verify')).toBeInTheDocument();
    expect(within(await row('crm')).getByText('Not bound')).toBeInTheDocument();

    const callers = screen.getByRole('table', { name: 'Callers' });
    expect(within(callers).getByText('integration.results.sales')).toBeInTheDocument();
    expect(within(callers).getByText('payments (unknown)')).toBeInTheDocument();
    expect(within(callers).queryByRole('button')).not.toBeInTheDocument();
  });

  it('binds a capability to a connection (no If-Match for a binding never saved)', async () => {
    const mock = setup();
    const { user } = mock;

    await user.click(await screen.findByRole('button', { name: 'Change crm' }));
    await user.selectOptions(screen.getByRole('combobox', { name: /Connection/ }), 'mock-main');
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Save' }));

    expect(await within(await row('crm')).findByRole('link', { name: 'Mock partner (main)' })).toBeInTheDocument();
    const put = mock.requests.find((r) => r.method === 'PUT' && r.path === '/bindings/crm')!;
    expect(put.body).toEqual({ connectionId: 'mock-main', enabled: true });
    expect(put.headers.get('If-Match')).toBeNull();
  });

  it('sends the binding version when changing a saved binding', async () => {
    const mock = setup();
    const { user } = mock;

    await user.click(await screen.findByRole('button', { name: 'Change party-verification' }));
    await user.click(screen.getByRole('checkbox', { name: 'Binding on' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(mock.requests.some((r) => r.method === 'PUT' && r.path === '/bindings/party-verification')).toBe(true));
    const put = mock.requests.find((r) => r.method === 'PUT' && r.path === '/bindings/party-verification')!;
    expect(put.headers.get('If-Match')).toBe('"1"');
    expect(put.body).toEqual({ connectionId: 'mock-main', enabled: false });
  });

  it('offers Change only where the binding allows it', async () => {
    const state = seedState();
    state.bindings.forEach((b) => (b.actions = []));
    setup(state);

    await row('party-verification');
    expect(screen.queryByRole('button', { name: /Change/ })).not.toBeInTheDocument();
  });
});
