import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import type { JobRunDetailsDto } from '@shared/api/generated/jobs/model';
import { ErrorCodes } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';
import { i18n } from '@shared/i18n/config';
import { runDetails } from '@test/fixtures/jobs';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { RunDetailsPage } from '.';

const base = `${env.apiBaseUrl}/jobs/sales`;
const permissions = ['Sales.Jobs.View', 'Sales.Jobs.Manage'];

const failed = (overrides: Partial<JobRunDetailsDto> = {}) =>
  runDetails('77', {
    state: 'Failed',
    attempt: 4,
    errorId: '7K3Q-9XMA',
    errorMessage: 'The database did not answer in time.',
    errorCode: ErrorCodes.Platform.Unexpected,
    progress: { step: 'outbox', done: 2000, total: null, atUtc: '2026-12-10T10:00:05Z' },
    events: [
      { atUtc: '2026-12-10T10:00:00Z', state: 'Queued', attempt: 0, reason: 'Triggered by admin', errorId: null },
      { atUtc: '2026-12-10T10:00:01Z', state: 'Running', attempt: 1, reason: null, errorId: null },
      { atUtc: '2026-12-10T10:00:03Z', state: 'Scheduled', attempt: 1, reason: 'Retry attempt 1 of 3: The database did not answer in time.', errorId: '1AB2-3CD4' },
      { atUtc: '2026-12-10T10:00:09Z', state: 'Failed', attempt: 4, reason: null, errorId: '7K3Q-9XMA' },
    ],
    attempts: [
      { attempt: 1, startedAtUtc: '2026-12-10T10:00:01Z', endedAtUtc: '2026-12-10T10:00:03Z', outcome: 'Failed', errorId: '1AB2-3CD4', message: 'The database did not answer in time.' },
      { attempt: 4, startedAtUtc: '2026-12-10T10:00:08Z', endedAtUtc: '2026-12-10T10:00:09Z', outcome: 'Failed', errorId: '7K3Q-9XMA', message: 'The database did not answer in time.' },
    ],
    actions: { retry: true, cancel: false },
    ...overrides,
  });

function mockRun(details: JobRunDetailsDto | (() => JobRunDetailsDto)) {
  const posts: { path: string; key: string | null }[] = [];
  let gets = 0;
  server.use(
    http.get(`${base}/runs/:runId`, () => {
      gets++;
      return HttpResponse.json(typeof details === 'function' ? details() : details);
    }),
    http.post(`${base}/runs/:runId/:action`, ({ request, params }) => {
      posts.push({ path: `runs/${String(params.runId)}/${String(params.action)}`, key: request.headers.get('Idempotency-Key') });
      return HttpResponse.json({ runId: String(params.runId), statusUrl: `/api/jobs/sales/runs/${String(params.runId)}` }, { status: 202 });
    }),
  );
  return { posts, gets: () => gets };
}

const renderPage = (runId = '77', perms = permissions) =>
  renderWithProviders(<RunDetailsPage />, { permissions: perms, route: `/jobs/sales/runs/${runId}`, path: '/jobs/:service/runs/:runId' });

describe('run-details', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('shows a failed run: message, copyable error code, error id and trace id, timeline with attempts, input and who asked', async () => {
    mockRun(failed());
    const user = userEvent.setup();
    const writeText = vi.spyOn(navigator.clipboard, 'writeText').mockResolvedValue();
    renderPage();

    expect(await screen.findByRole('heading', { level: 1, name: 'Purge processed messages #77' })).toBeInTheDocument();
    const alert = screen.getByRole('alert');
    expect(within(alert).getByText('The run failed')).toBeInTheDocument();
    expect(within(alert).getByText('The database did not answer in time.')).toBeInTheDocument();
    expect(within(alert).getByText('Error code:')).toBeInTheDocument();
    expect(within(alert).getByText(ErrorCodes.Platform.Unexpected)).toBeInTheDocument();
    expect(within(alert).getByRole('button', { name: 'Copy the error code' })).toBeInTheDocument();
    expect(within(alert).getByText('7K3Q-9XMA')).toBeInTheDocument();
    expect(within(alert).getByText('4bf92f3577b34da6a3ce929d0e0e4736')).toBeInTheDocument();
    await user.click(within(alert).getByRole('button', { name: 'Copy the error id' }));
    expect(writeText).toHaveBeenCalledWith('7K3Q-9XMA');
    expect(await within(alert).findByText('Copied')).toBeInTheDocument();

    expect(screen.getByText('2,000 done')).toBeInTheDocument();
    expect(screen.getByText('4 of 4')).toBeInTheDocument();
    expect(screen.getByText('b6f0c7a2-0000-4000-8000-000000000001')).toBeInTheDocument();
    expect(screen.getByText('Older than (days)').nextElementSibling).toHaveTextContent('7');
    expect(screen.getByText('Batch size').nextElementSibling).toHaveTextContent('500');
    expect(screen.getByText('Retry attempt 1 of 3: The database did not answer in time.')).toBeInTheDocument();
    const attempts = screen.getByRole('table', { name: 'Attempts' });
    expect(within(attempts).getAllByRole('row')).toHaveLength(3);
    expect(within(attempts).getByText('1AB2-3CD4')).toBeInTheDocument();
  });

  it('retries when allowed, with an Idempotency-Key, and refreshes the run', async () => {
    let state: JobRunDetailsDto = failed();
    const api = mockRun(() => state);
    const user = userEvent.setup();
    renderPage();

    await screen.findByRole('heading', { level: 1, name: /#77/ });
    expect(screen.queryByRole('button', { name: 'Cancel run' })).not.toBeInTheDocument();
    state = failed({ state: 'Queued', errorId: null, errorMessage: null, actions: { retry: false, cancel: true } });
    await user.click(screen.getByRole('button', { name: 'Retry' }));

    await waitFor(() => expect(api.posts).toEqual([{ path: 'runs/77/retry', key: expect.stringMatching(/^[0-9a-f-]{36}$/) }]));
    expect(await screen.findByRole('button', { name: 'Cancel run' })).toBeInTheDocument();
    expect(screen.getByText('Updates every few seconds')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });

  it('asks before cancelling', async () => {
    const api = mockRun(runDetails('78', { state: 'Running', finishedAtUtc: null, actions: { retry: false, cancel: true } }));
    const user = userEvent.setup();
    renderPage('78');

    await user.click(await screen.findByRole('button', { name: 'Cancel run' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByRole('heading', { name: 'Cancel run #78?' })).toBeInTheDocument();
    expect(within(dialog).getByText(/asked to stop at its next check/)).toBeInTheDocument();
    expect(api.posts).toHaveLength(0);

    await user.click(within(dialog).getByRole('button', { name: 'Cancel run' }));
    await waitFor(() => expect(api.posts).toEqual([{ path: 'runs/78/cancel', key: expect.any(String) }]));
  });

  it('shows no buttons when the run allows no action (View only)', async () => {
    mockRun(failed({ actions: { retry: false, cancel: false } }));
    renderPage('77', ['Sales.Jobs.View']);

    await screen.findByRole('heading', { level: 1, name: /#77/ });
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel run' })).not.toBeInTheDocument();
  });

  it('polls while the run is not final and stops when it is', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let current = runDetails('79', { state: 'Running', finishedAtUtc: null, progress: { step: 'outbox', done: 1, total: 4, atUtc: '2026-12-10T10:00:01Z' } });
      const api = mockRun(() => current);
      renderPage('79');
      expect(await screen.findByText('1 of 4 (25%)')).toBeInTheDocument();
      expect(screen.getByText('Updates every few seconds')).toBeInTheDocument();

      current = runDetails('79');
      await act(() => vi.advanceTimersByTimeAsync(5000));
      expect(await screen.findByText('4,000 of 4,000 (100%)')).toBeInTheDocument();
      const calls = api.gets();
      expect(screen.queryByText('Updates every few seconds')).not.toBeInTheDocument();

      await act(() => vi.advanceTimersByTimeAsync(15000));
      expect(api.gets()).toBe(calls);
    } finally {
      vi.useRealTimers();
    }
  });

  it('says when the run does not exist', async () => {
    server.use(http.get(`${base}/runs/:runId`, () => HttpResponse.json({ status: 404, title: 'Not found' }, { status: 404 })));
    renderPage('404');

    expect(await screen.findByText('Run not found')).toBeInTheDocument();
  });

  it('is in Arabic, with ids kept left to right', async () => {
    await i18n.changeLanguage('ar');
    mockRun(failed());
    renderPage();

    expect(await screen.findByRole('heading', { level: 1, name: 'حذف الرسائل المعالجة #77' })).toBeInTheDocument();
    expect(screen.getByText('فشل التشغيل')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'إعادة المحاولة' })).toBeInTheDocument();
    expect(within(screen.getByRole('alert')).getByText('7K3Q-9XMA')).toHaveAttribute('dir', 'ltr');
    expect(within(screen.getByRole('alert')).getByText('رمز الخطأ:')).toBeInTheDocument();
    expect(within(screen.getByRole('alert')).getByText(ErrorCodes.Platform.Unexpected)).toHaveAttribute('dir', 'ltr');
  });
});
