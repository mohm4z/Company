import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createIntegrationMock, seedState } from '@test/msw/integrations/handlers';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { InboundPage } from '.';

function setup(state = seedState(), permissions = ['Integration.Connections.View', 'Integration.Messages.Replay', 'Integration.Payloads.View']) {
  const mock = createIntegrationMock(state);
  server.use(...mock.handlers);
  renderWithProviders(<InboundPage />, { route: '/integrations/inbound', path: '/integrations/inbound', permissions });
  return { ...mock, user: userEvent.setup() };
}

const row = async (eventId: string) => (await screen.findByRole('button', { name: new RegExp(`Details .* ${eventId}$`) })).closest('tr')!;

describe('integration inbound messages', () => {
  it('lists received webhooks with Replay only on failed ones', async () => {
    setup();

    expect(screen.getByRole('heading', { level: 1, name: 'Inbound messages' })).toBeInTheDocument();
    expect(within(await row('evt-1')).getByRole('button', { name: 'Replay evt-1' })).toBeInTheDocument();
    expect(within(await row('evt-2')).getByText('Processed')).toBeInTheDocument();
    expect(within(await row('evt-2')).queryByRole('button', { name: /Replay/ })).not.toBeInTheDocument();
  });

  it('replays a failed message with an Idempotency-Key', async () => {
    const mock = setup();
    const { user } = mock;

    await user.click(within(await row('evt-1')).getByRole('button', { name: 'Replay evt-1' }));

    await waitFor(async () => expect(within(await row('evt-1')).getByText('Received')).toBeInTheDocument());
    expect(mock.requests.find((r) => r.path === '/inbound/rcpt-1/replay')!.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('opens a message with its error id, trace id and masked body', async () => {
    const { user } = setup();

    await user.click(within(await row('evt-1')).getByRole('button', { name: /Details/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Inbound message' });
    expect(await within(dialog).findByText('ERR-9C21')).toBeInTheDocument();
    expect(within(dialog).getByText('0af7651916cd43dd8448eb211c80319c')).toBeInTheDocument();
    expect(within(dialog).getByText(/3009\*{7}0003/)).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Replay' })).toBeInTheDocument();
  });

  it('hides the body without the payloads permission', async () => {
    const { user } = setup(seedState({ payloadsVisible: false }), ['Integration.Connections.View']);

    await user.click(within(await row('evt-2')).getByRole('button', { name: /Details/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Inbound message' });
    expect(await within(dialog).findByText('Bodies are shown only to users with the payloads permission.')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Replay' })).not.toBeInTheDocument();
  });
});
