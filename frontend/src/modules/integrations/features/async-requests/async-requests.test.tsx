import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http } from 'msw';
import { ErrorCodes } from '@shared/api/problemDetails';
import { createIntegrationMock, integrationBase, seedState } from '@test/msw/integrations/handlers';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { AsyncRequestsPage } from '.';

const permissions = ['Integration.Connections.View', 'Integration.Messages.Replay', 'Integration.Payloads.View'];

function setup(state = seedState()) {
  const mock = createIntegrationMock(state);
  server.use(...mock.handlers);
  renderWithProviders(<AsyncRequestsPage />, { route: '/integrations/requests', path: '/integrations/requests', permissions });
  return { ...mock, user: userEvent.setup() };
}

const row = async (id: string) => (await screen.findByRole('button', { name: new RegExp(`Details .* ${id}$`) })).closest('tr')!;

describe('integration async requests', () => {
  it('shows Replay and Cancel only where the request allows them', async () => {
    setup();

    const failed = await row('req-1');
    expect(within(failed).getByText('Failed')).toBeInTheDocument();
    expect(within(failed).getByRole('button', { name: 'Replay req-1' })).toBeInTheDocument();
    expect(within(failed).queryByRole('button', { name: /Cancel/ })).not.toBeInTheDocument();

    const waiting = await row('req-2');
    expect(within(waiting).getByText('Waiting to retry')).toBeInTheDocument();
    expect(within(waiting).getByRole('button', { name: 'Cancel request req-2' })).toBeInTheDocument();
    expect(within(waiting).queryByRole('button', { name: /Replay/ })).not.toBeInTheDocument();
  });

  it('replays a failed request with an Idempotency-Key and shows it pending', async () => {
    const mock = setup();
    const { user } = mock;

    await user.click(within(await row('req-1')).getByRole('button', { name: 'Replay req-1' }));

    await waitFor(async () => expect(within(await row('req-1')).getByText('Pending')).toBeInTheDocument());
    const post = mock.requests.find((r) => r.method === 'POST' && r.path === '/async-requests/req-1/replay')!;
    expect(post.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('cancels a waiting request', async () => {
    const mock = setup();
    const { user } = mock;

    await user.click(within(await row('req-2')).getByRole('button', { name: 'Cancel request req-2' }));

    await waitFor(async () => expect(within(await row('req-2')).getByText('Cancelled')).toBeInTheDocument());
    expect(mock.requests.some((r) => r.method === 'POST' && r.path === '/async-requests/req-2/cancel')).toBe(true);
  });

  it('shows the refusal when a request can no longer be replayed', async () => {
    setup();
    server.use(
      http.post(`${integrationBase}/async-requests/:id/replay`, () =>
        Response.json({ status: 409, title: 'Conflict', codes: [ErrorCodes.Integration.AsyncRequest.State.Wrong] }, { status: 409 }),
      ),
    );
    const user = userEvent.setup();

    await user.click(within(await row('req-1')).getByRole('button', { name: 'Replay req-1' }));
    expect(await screen.findByText('Could not change the request')).toBeInTheDocument();
  });

  it('opens a request with its error id, payload and Replay', async () => {
    const mock = setup();
    const { user } = mock;

    await user.click(within(await row('req-1')).getByRole('button', { name: /Details/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Async request' });
    expect(await within(dialog).findByText('ERR-7F3A')).toBeInTheDocument();
    expect(within(dialog).getByText('The vendor answered 503.')).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: 'corr-2' })).toHaveAttribute('href', '/integrations/activity?correlationId=corr-2');
    expect(within(dialog).getByText(/"name": "Sara"/)).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Replay' }));
    await waitFor(() => expect(within(dialog).getByText('Pending')).toBeInTheDocument());
  });

  it('filters by state through the URL', async () => {
    const mock = setup();
    const { user } = mock;

    await row('req-1');
    await user.selectOptions(screen.getByRole('combobox', { name: 'State' }), 'Failed');

    await waitFor(() => expect(screen.queryByRole('button', { name: /req-2$/ })).not.toBeInTheDocument());
    expect(mock.requests.filter((r) => r.path === '/async-requests').at(-1)?.query.get('state')).toBe('Failed');
  });
});
