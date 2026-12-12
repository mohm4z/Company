import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createIntegrationMock, seedState } from '@test/msw/integrations/handlers';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { ActivityPage } from '.';

const view = ['Integration.Connections.View'];

function setup(state = seedState(), route = '/integrations/activity') {
  const mock = createIntegrationMock(state);
  server.use(...mock.handlers);
  renderWithProviders(<ActivityPage />, { route, path: '/integrations/activity', permissions: [...view, 'Integration.Payloads.View'] });
  return { ...mock, user: userEvent.setup() };
}

const listCalls = (mock: ReturnType<typeof createIntegrationMock>) => mock.requests.filter((r) => r.method === 'GET' && r.path.startsWith('/calls') && !r.path.startsWith('/calls/'));

describe('integration calls log', () => {
  it('lists calls and filters them through the URL', async () => {
    const mock = setup();
    const { user } = mock;

    expect(screen.getByRole('heading', { level: 1, name: 'Calls log' })).toBeInTheDocument();
    await screen.findByText('Unavailable', { selector: 'span' });
    expect(screen.getAllByRole('row')).toHaveLength(3);
    await user.selectOptions(screen.getByRole('combobox', { name: 'Outcome' }), 'Unavailable');

    await waitFor(() => expect(screen.getAllByRole('row')).toHaveLength(2));
    expect(screen.getByRole('table')).toHaveTextContent('Unavailable');
    expect(screen.getByRole('combobox', { name: 'Outcome' })).toHaveValue('Unavailable');
    expect(listCalls(mock).at(-1)?.query.get('outcome')).toBe('Unavailable');
  });

  it('opens a call with copyable error and trace ids and its masked bodies', async () => {
    const { user } = setup();

    const failed = (await screen.findByText('Unavailable', { selector: 'span' })).closest('tr')!;
    await user.click(within(failed).getByRole('button', { name: /Details/ }));

    const dialog = await screen.findByRole('dialog', { name: 'Call details' });
    expect(await within(dialog).findByText('ERR-5D10')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Copy error id' })).toBeInTheDocument();
    expect(within(dialog).getByText('4bf92f3577b34da6a3ce929d0e0e4736')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Copy trace id' })).toBeInTheDocument();
    expect(within(dialog).getByText(/3001\*{7}0003/)).toBeInTheDocument();
  });

  it('copies the error id', async () => {
    const { user } = setup();
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });

    const failed = (await screen.findByText('Unavailable', { selector: 'span' })).closest('tr')!;
    await user.click(within(failed).getByRole('button', { name: /Details/ }));
    await user.click(await screen.findByRole('button', { name: 'Copy error id' }));

    expect(writeText).toHaveBeenCalledWith('ERR-5D10');
    expect(await screen.findByText('Copied')).toBeInTheDocument();
  });

  it('says bodies are hidden without the payloads permission', async () => {
    const { user } = setup(seedState({ payloadsVisible: false }));

    await user.click((await screen.findAllByRole('button', { name: /Details/ }))[0]!);

    const dialog = await screen.findByRole('dialog', { name: 'Call details' });
    expect(await within(dialog).findAllByText('Bodies are shown only to users with the payloads permission.')).toHaveLength(2);
  });

  it('starts filtered by the connection in the URL', async () => {
    const mock = setup(seedState(), '/integrations/activity?connectionId=other');

    expect(await screen.findByText('No calls match.')).toBeInTheDocument();
    expect(listCalls(mock).at(-1)?.query.get('connectionId')).toBe('other');
  });
});
