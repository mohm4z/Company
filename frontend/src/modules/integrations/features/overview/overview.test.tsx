import { ErrorCodes } from '@shared/api/problemDetails';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http } from 'msw';
import { i18n } from '@shared/i18n/config';
import { createIntegrationMock, integrationBase, seedConnection, seedState } from '@test/msw/integrations/handlers';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { OverviewPage } from '.';

const permissions = ['Integration.Connections.View', 'Integration.Connections.Manage'];

function setup(state = seedState()) {
  const mock = createIntegrationMock(state);
  server.use(...mock.handlers);
  return mock;
}

const card = async (name: string) => (await screen.findByRole('link', { name })).closest('article')!;

describe('integrations overview', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('shows a card per connection with its counts and the totals', async () => {
    setup();
    renderWithProviders(<OverviewPage />, { permissions });

    expect(screen.getByRole('heading', { level: 1, name: 'Integrations' })).toBeInTheDocument();
    const c = await card('Mock partner (main)');
    expect(within(c).getByText('Degraded')).toBeInTheDocument();
    expect(within(c).getByRole('switch')).toBeChecked();
    expect(within(c).getByRole('button', { name: 'Test connection Mock partner (main)' })).toBeInTheDocument();
    const totals = screen.getByLabelText('Queue totals');
    expect(within(totals).getByText('Async failed').nextElementSibling).toHaveTextContent('1');
  });

  it('shows the Disabled, Circuit open and Not bound badges', async () => {
    const state = seedState({ connections: [seedConnection({ enabled: false })], circuitOpen: ['mock-main'] });
    state.bindings.forEach((b) => (b.connectionId = null));
    setup(state);
    renderWithProviders(<OverviewPage />, { permissions });

    const badges = within(await card('Mock partner (main)')).getByRole('list', { name: 'Warnings' });
    expect(within(badges).getByText('Disabled')).toBeInTheDocument();
    expect(within(badges).getByText('Circuit open')).toBeInTheDocument();
    expect(within(badges).getByText('Not bound')).toBeInTheDocument();
  });

  it('disables with the loaded version in If-Match and an Idempotency-Key, then shows the new state', async () => {
    const mock = setup();
    const user = userEvent.setup();
    renderWithProviders(<OverviewPage />, { permissions });

    await user.click(within(await card('Mock partner (main)')).getByRole('switch'));

    await waitFor(() => expect(within(screen.getByRole('article')).getByRole('switch')).not.toBeChecked());
    const post = mock.requests.find((r) => r.method === 'POST' && r.path === '/connections/mock-main/disable')!;
    expect(post.headers.get('If-Match')).toBe('"3"');
    expect(post.headers.get('Idempotency-Key')).toBeTruthy();
    expect(mock.state.connections[0]!.enabled).toBe(false);
  });

  it('says the connection changed when the API answers 412, and reloads on request', async () => {
    const mock = setup();
    server.use(http.post(`${integrationBase}/connections/:id/disable`, () => Response.json({ status: 412, title: 'Precondition Failed', codes: [ErrorCodes.Platform.Precondition.Failed] }, { status: 412 })));
    const user = userEvent.setup();
    renderWithProviders(<OverviewPage />, { permissions });

    await user.click(within(await card('Mock partner (main)')).getByRole('switch'));

    expect(await screen.findByText('Changed by someone else')).toBeInTheDocument();
    const before = mock.requests.filter((r) => r.path === '/overview').length;
    await user.click(screen.getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(mock.requests.filter((r) => r.path === '/overview').length).toBeGreaterThan(before));
  });

  it('runs a connection test and shows its outcome', async () => {
    const mock = setup(seedState({ circuitOpen: ['mock-main'] }));
    const user = userEvent.setup();
    renderWithProviders(<OverviewPage />, { permissions });

    await user.click(within(await card('Mock partner (main)')).getByRole('button', { name: /Test connection/ }));

    const status = await screen.findByRole('status');
    expect(within(status).getByText('Unavailable')).toBeInTheDocument();
    expect(within(status).getByText('ERR-TEST')).toBeInTheDocument();
    expect(mock.requests.find((r) => r.path === '/connections/mock-main/test')!.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('offers no switch or test without those actions', async () => {
    setup();
    server.use(
      http.get(`${integrationBase}/overview`, () =>
        Response.json({
          generatedAtUtc: '2026-12-12T09:00:00Z',
          totals: { asyncPending: 0, asyncWaitingRetry: 0, asyncPaused: 0, asyncFailed: 0, inboundReceived: 0, inboundFailed: 0 },
          connections: [{ ...overviewCard(), actions: [] }],
        }),
      ),
    );
    renderWithProviders(<OverviewPage />, { permissions: ['Integration.Connections.View'] });

    const c = await card('Mock partner (main)');
    expect(within(c).queryByRole('switch')).not.toBeInTheDocument();
    expect(within(c).queryByRole('button')).not.toBeInTheDocument();
    expect(within(c).getByText('Enabled')).toBeInTheDocument();
  });

  it('refreshes every 10 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const mock = setup();
      renderWithProviders(<OverviewPage />, { permissions });
      await card('Mock partner (main)');
      const before = mock.requests.filter((r) => r.path === '/overview').length;
      await vi.advanceTimersByTimeAsync(10_000);
      await waitFor(() => expect(mock.requests.filter((r) => r.path === '/overview').length).toBe(before + 1));
    } finally {
      vi.useRealTimers();
    }
  });

  it('renders in Arabic', async () => {
    await i18n.changeLanguage('ar');
    setup(seedState({ circuitOpen: ['mock-main'] }));
    renderWithProviders(<OverviewPage />, { permissions });

    expect(screen.getByRole('heading', { level: 1, name: 'التكاملات' })).toBeInTheDocument();
    expect(await screen.findByText('القاطع مفتوح')).toBeInTheDocument();
  });
});

function overviewCard() {
  return {
    id: 'mock-main',
    name: 'Mock partner (main)',
    connectorId: 'mockpartner',
    connectorName: 'Mock partner',
    enabled: true,
    boundCapabilities: ['party-verification'],
    health: 'Healthy',
    lastTest: null,
    lastCallAtUtc: null,
    lastCallOutcome: null,
    circuitOpen: false,
    lastCircuitOpenAtUtc: null,
    calls24h: 0,
    failures24h: 0,
    asyncWaitingRetry: 0,
    asyncPaused: 0,
    asyncFailed: 0,
    inboundFailed: 0,
    badges: [],
    actions: ['disable', 'test'],
  };
}
