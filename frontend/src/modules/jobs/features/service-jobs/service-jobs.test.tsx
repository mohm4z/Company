import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import type { JobDefinitionDto, JobRunDto } from '@shared/api/generated/jobs/model';
import { ErrorCodes } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';
import { i18n } from '@shared/i18n/config';
import { historyPurgeDefinition, purgeDefinition, run } from '@test/fixtures/jobs';
import { problemResponse } from '@test/fixtures/problems';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import { RunsTable } from './components/RunsTable';
import { ServiceJobsPage } from '.';

const base = `${env.apiBaseUrl}/jobs/sales`;
const permissions = ['Sales.Jobs.View', 'Sales.Jobs.Manage'];

interface Post {
  path: string;
  key: string | null;
  body: unknown;
}

function mockJobsApi({
  definitions = [purgeDefinition(), historyPurgeDefinition()],
  runs = [run('81')],
  totalCount,
  overviewStatus = 'ok',
}: { definitions?: JobDefinitionDto[]; runs?: JobRunDto[]; totalCount?: number; overviewStatus?: 'ok' | 'unavailable' | 'forbidden' | 'missing' } = {}) {
  const posts: Post[] = [];
  const runQueries: URLSearchParams[] = [];
  const record = async (request: Request, path: string) => {
    const text = await request.text();
    posts.push({ path, key: request.headers.get('Idempotency-Key'), body: text ? JSON.parse(text) : null });
  };
  server.use(
    http.get(`${env.apiBaseUrl}/jobs/overview`, () =>
      HttpResponse.json(overviewStatus === 'missing' ? [] : [{ service: 'sales', name: 'Sales', nameAr: 'المبيعات', status: overviewStatus, summary: null }]),
    ),
    http.get(`${base}/definitions`, () => HttpResponse.json(definitions)),
    http.get(`${base}/runs`, ({ request }) => {
      const params = new URL(request.url).searchParams;
      runQueries.push(params);
      return HttpResponse.json({ items: runs, totalCount: totalCount ?? runs.length, page: Number(params.get('page') ?? 1), pageSize: 20 });
    }),
    http.post(`${base}/definitions/:id/runs`, async ({ request, params }) => {
      await record(request, `definitions/${String(params.id)}/runs`);
      return HttpResponse.json({ runId: '90', statusUrl: '/api/jobs/sales/runs/90' }, { status: 202 });
    }),
    http.post(`${base}/definitions/:id/:action`, async ({ request, params }) => {
      await record(request, `definitions/${String(params.id)}/${String(params.action)}`);
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return { posts, runQueries, lastRunQuery: () => runQueries.at(-1)! };
}

const renderPage = (route = '/jobs/sales', perms = permissions) =>
  renderWithProviders(<ServiceJobsPage />, { permissions: perms, route, path: '/jobs/:service' });

const rowOf = async (name: string) => (await screen.findByText(name)).closest('tr')!;

describe('service-jobs', () => {
  describe('definitions', () => {
    it('lists name, kind, schedule in words with the cron and time zone, next run, last run and status', async () => {
      mockJobsApi();
      renderPage();

      expect(await screen.findByRole('heading', { level: 1, name: 'Sales jobs' })).toBeInTheDocument();
      expect(screen.getByRole('tab', { name: 'Definitions' })).toHaveAttribute('aria-selected', 'true');
      const row = await rowOf('Purge processed messages');
      expect(within(row).getByText('sales.messaging.purge')).toBeInTheDocument();
      expect(within(row).getByText('Recurring')).toBeInTheDocument();
      expect(within(row).getByText('Every day at 02:00')).toBeInTheDocument();
      expect(within(row).getByText('0 2 * * *')).toBeInTheDocument();
      expect(within(row).getByText('UTC')).toBeInTheDocument();
      expect(within(row).getByText('Succeeded')).toBeInTheDocument();
      expect(within(row).getByRole('link', { name: 'Open run 81' })).toHaveAttribute('href', '/jobs/sales/runs/81');
      expect(within(row).getByText('Active')).toBeInTheDocument();
      expect(within(await rowOf('Purge job history')).getByText('Never run')).toBeInTheDocument();
    });

    it('shows only the actions the definition allows', async () => {
      mockJobsApi({
        definitions: [
          purgeDefinition({ paused: true, nextRunAtUtc: null, actions: { run: true, runAt: false, pause: false, resume: true } }),
          historyPurgeDefinition({ actions: { run: false, runAt: false, pause: false, resume: false } }),
        ],
      });
      renderPage();

      const purge = await rowOf('Purge processed messages');
      expect(within(purge).getByText('Paused')).toBeInTheDocument();
      expect(within(purge).getByRole('button', { name: 'Run Purge processed messages now' })).toBeInTheDocument();
      expect(within(purge).getByRole('button', { name: 'Resume Purge processed messages' })).toBeInTheDocument();
      expect(within(purge).queryByRole('button', { name: /at a time/ })).not.toBeInTheDocument();
      expect(within(purge).queryByRole('button', { name: /^Pause/ })).not.toBeInTheDocument();
      expect(within(await rowOf('Purge job history')).queryAllByRole('button')).toHaveLength(0);
    });

    it('runs now with a form built from the input fields, checking the ranges first', async () => {
      const api = mockJobsApi();
      const user = userEvent.setup();
      renderPage();

      await user.click(await screen.findByRole('button', { name: 'Run Purge processed messages now' }));
      const dialog = screen.getByRole('dialog');
      expect(within(dialog).getByRole('heading', { name: 'Run Purge processed messages now' })).toBeInTheDocument();
      const days = within(dialog).getByRole('spinbutton', { name: 'Older than (days)' });
      const batch = within(dialog).getByRole('spinbutton', { name: 'Batch size' });
      expect(days).toHaveValue(7);
      expect(batch).toHaveValue(1000);
      expect(within(dialog).getByText('From 1 to 3,650 · Default: 7')).toBeInTheDocument();

      await user.clear(days);
      await user.type(days, '0');
      await user.clear(batch);
      await user.type(batch, '20000');
      await user.click(within(dialog).getByRole('button', { name: 'Run now' }));
      expect(await within(dialog).findByText('Must be at least 1.')).toBeInTheDocument();
      expect(within(dialog).getByText('Must be at most 10000.')).toBeInTheDocument();
      expect(api.posts).toHaveLength(0);

      await user.clear(days);
      await user.type(days, '30');
      await user.clear(batch);
      await user.type(batch, '500');
      await user.click(within(dialog).getByRole('button', { name: 'Run now' }));

      expect(await screen.findByText('Purge processed messages was started.')).toBeInTheDocument();
      expect(screen.getByRole('link', { name: 'Open run #90' })).toHaveAttribute('href', '/jobs/sales/runs/90');
      expect(api.posts).toEqual([
        { path: 'definitions/sales.messaging.purge/runs', key: expect.stringMatching(/^[0-9a-f-]{36}$/), body: { input: { olderThanDays: 30, batchSize: 500 }, runAtUtc: null } },
      ]);
    });

    it('runs at a time and shows the worker field errors on the inputs', async () => {
      const api = mockJobsApi();
      let attempts = 0;
      server.use(
        http.post(`${base}/definitions/:id/runs`, async ({ request }) => {
          attempts++;
          const body = (await request.json()) as { runAtUtc: string };
          api.posts.push({ path: 'runs', key: request.headers.get('Idempotency-Key'), body });
          if (attempts === 1) {
            // BB.Jobs refuses an input with VAL-JOB-0001 on `input.<field>` (its English detail names the schema's rule).
            return problemResponse(400, [{ code: ErrorCodes.Jobs.Run.Input.Invalid, field: 'input.batchSize' }], {
              detail: 'Batch size is too large for this server.',
            });
          }
          return HttpResponse.json({ runId: '91', statusUrl: '/api/jobs/sales/runs/91' }, { status: 202 });
        }),
      );
      const user = userEvent.setup();
      renderPage();

      await user.click(await screen.findByRole('button', { name: 'Run Purge processed messages at a time' }));
      const dialog = screen.getByRole('dialog');
      await user.click(within(dialog).getByRole('button', { name: 'Schedule run' }));
      expect(await within(dialog).findByText('Required.')).toBeInTheDocument();

      const runAt = within(dialog).getByLabelText(/Run at/);
      await user.type(runAt, '2099-01-01T10:00');
      await user.click(within(dialog).getByRole('button', { name: 'Schedule run' }));
      // The year 2099 is more than a year ahead.
      expect(await within(dialog).findByText('Choose a time within 366 days.')).toBeInTheDocument();

      const inAWeek = new Date(Date.now() + 7 * 24 * 3600 * 1000);
      const local = `${inAWeek.getFullYear()}-${String(inAWeek.getMonth() + 1).padStart(2, '0')}-${String(inAWeek.getDate()).padStart(2, '0')}T10:00`;
      await user.clear(runAt);
      await user.type(runAt, local);
      await user.click(within(dialog).getByRole('button', { name: 'Schedule run' }));
      // The catalog's message on the input it belongs to, and in Arabic once the language changes.
      expect(await within(dialog).findByText('This value is not valid for this job.')).toBeInTheDocument();
      expect(within(dialog).getByLabelText(/Batch size/)).toHaveAccessibleDescription(/This value is not valid for this job\./);
      await act(() => i18n.changeLanguage('ar'));
      expect(await within(dialog).findByText('هذه القيمة غير صالحة لهذه المهمة.')).toBeInTheDocument();
      await act(() => i18n.changeLanguage('en'));
      expect(await within(dialog).findByText('This value is not valid for this job.')).toBeInTheDocument();

      // A definite refusal ends the action: the next press is a new one with a new key.
      await user.click(within(dialog).getByRole('button', { name: 'Schedule run' }));
      expect(await screen.findByText('Purge processed messages was scheduled.')).toBeInTheDocument();
      expect(api.posts).toHaveLength(2);
      expect((api.posts[0]!.body as { runAtUtc: string }).runAtUtc).toBe(new Date(local).toISOString());
      expect(api.posts[0]!.key).not.toBe(api.posts[1]!.key);
    });

    it('asks before pausing, resumes at once, and sends an Idempotency-Key with both', async () => {
      const api = mockJobsApi({
        definitions: [purgeDefinition(), historyPurgeDefinition({ paused: true, actions: { run: true, runAt: true, pause: false, resume: true } })],
      });
      const user = userEvent.setup();
      renderPage();

      await user.click(await screen.findByRole('button', { name: 'Pause Purge processed messages' }));
      const dialog = screen.getByRole('dialog');
      expect(within(dialog).getByRole('heading', { name: 'Pause Purge processed messages?' })).toBeInTheDocument();
      expect(api.posts).toHaveLength(0);
      await user.click(within(dialog).getByRole('button', { name: 'Pause' }));
      await waitFor(() => expect(api.posts).toHaveLength(1));
      expect(api.posts[0]).toMatchObject({ path: 'definitions/sales.messaging.purge/pause', key: expect.any(String) });

      await user.click(screen.getByRole('button', { name: 'Resume Purge job history' }));
      await waitFor(() => expect(api.posts).toHaveLength(2));
      expect(api.posts[1]).toMatchObject({ path: 'definitions/sales.jobs.history-purge/resume', key: expect.any(String) });
      expect(api.posts[1]!.key).not.toBe(api.posts[0]!.key);
    });

    it('shows no buttons to a user with View only', async () => {
      mockJobsApi({ definitions: [purgeDefinition({ actions: { run: false, runAt: false, pause: false, resume: false } })] });
      renderPage('/jobs/sales', ['Sales.Jobs.View']);

      const row = await rowOf('Purge processed messages');
      expect(within(row).queryAllByRole('button')).toHaveLength(0);
    });
  });

  describe('runs', () => {
    it('lists runs with state chips and progress, and pages', async () => {
      const api = mockJobsApi({
        runs: [run('82', { state: 'Running', finishedAtUtc: null, progress: { step: 'outbox', done: 4000, total: 12000, atUtc: '2026-12-10T10:00:01Z' } }), run('81')],
        totalCount: 45,
      });
      const user = userEvent.setup();
      renderPage('/jobs/sales?tab=runs');

      expect(screen.getByRole('tab', { name: 'Runs' })).toHaveAttribute('aria-selected', 'true');
      const running = (await screen.findByRole('link', { name: 'Open run 82' })).closest('tr')!;
      expect(within(running).getByText('Running')).toBeInTheDocument();
      expect(within(running).getByRole('progressbar', { name: 'Progress' })).toHaveAttribute('aria-valuenow', '33');
      expect(within(running).getByText('4,000 of 12,000 (33%)')).toBeInTheDocument();
      expect(within(screen.getByRole('link', { name: 'Open run 81' }).closest('tr')!).getByText('Succeeded')).toBeInTheDocument();
      expect(api.lastRunQuery().get('pageSize')).toBe('20');

      await user.click(screen.getByRole('button', { name: 'Next' }));
      await waitFor(() => expect(api.lastRunQuery().get('page')).toBe('2'));
    });

    it('filters by job, several states, trigger and days, and clears', async () => {
      const api = mockJobsApi();
      const user = userEvent.setup();
      renderPage('/jobs/sales?tab=runs');
      await screen.findByRole('link', { name: 'Open run 81' });

      await user.selectOptions(await screen.findByRole('combobox', { name: 'Job' }), 'sales.messaging.purge');
      await waitFor(() => expect(api.lastRunQuery().get('definitionId')).toBe('sales.messaging.purge'));
      await user.click(screen.getByRole('checkbox', { name: 'Failed' }));
      await user.click(screen.getByRole('checkbox', { name: 'Cancelled' }));
      await waitFor(() => expect(api.lastRunQuery().getAll('state')).toEqual(['Failed', 'Cancelled']));
      await user.selectOptions(screen.getByRole('combobox', { name: 'Trigger' }), 'Manual');
      await waitFor(() => expect(api.lastRunQuery().get('trigger')).toBe('Manual'));
      await user.type(screen.getByLabelText('From'), '2026-12-01');
      await user.type(screen.getByLabelText('To'), '2026-12-08');
      await waitFor(() => expect(api.lastRunQuery().get('toUtc')).toBe(new Date('2026-12-09T00:00:00').toISOString()));
      expect(api.lastRunQuery().get('fromUtc')).toBe(new Date('2026-12-01T00:00:00').toISOString());

      await user.click(screen.getByRole('button', { name: 'Clear filters' }));
      await waitFor(() => expect(api.lastRunQuery().has('state')).toBe(false));
      expect(api.lastRunQuery().has('definitionId')).toBe(false);
    });

    it('shows a Scheduled run whose time has passed as Due', () => {
      const now = new Date('2026-12-10T12:00:00Z').getTime();
      renderWithProviders(
        <RunsTable
          service="sales"
          now={now}
          isLoading={false}
          empty={null}
          runs={[
            run('83', { state: 'Scheduled', trigger: 'Scheduled', scheduledForUtc: '2026-12-10T11:59:00Z', startedAtUtc: null, finishedAtUtc: null, progress: null }),
            run('84', { state: 'Scheduled', trigger: 'Scheduled', scheduledForUtc: '2026-12-10T13:00:00Z', startedAtUtc: null, finishedAtUtc: null, progress: null }),
          ]}
        />,
      );

      const due = screen.getByRole('link', { name: 'Open run 83' }).closest('tr')!;
      expect(within(due).getByText('Due')).toBeInTheDocument();
      expect(within(due).getByText(/^Due since .*, waiting for a worker$/)).toBeInTheDocument();
      const later = screen.getByRole('link', { name: 'Open run 84' }).closest('tr')!;
      expect(within(later).getByText('Scheduled')).toBeInTheDocument();
      expect(within(later).getByText(/^For /)).toBeInTheDocument();
    });
  });

  it('says so when the service is not visible to the user, without tabs', async () => {
    mockJobsApi({ overviewStatus: 'missing' });
    renderPage('/jobs/inventory');

    expect(await screen.findByText("This service's jobs are not available to you")).toBeInTheDocument();
    expect(screen.queryByRole('tab')).not.toBeInTheDocument();
  });

  it('warns when the worker is not answering', async () => {
    mockJobsApi({ overviewStatus: 'unavailable' });
    renderPage();

    expect(await screen.findByText('The job worker is not answering')).toBeInTheDocument();
    expect(screen.getByText('Unavailable')).toBeInTheDocument();
  });

  it('keeps the load error on screen while the worker is down (no polling over it)', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      mockJobsApi({ overviewStatus: 'unavailable' });
      let calls = 0;
      server.use(
        http.get(`${base}/definitions`, () => {
          calls += 1;
          return new HttpResponse(null, { status: 502 });
        }),
      );
      renderPage();

      expect(await screen.findByText('The jobs could not be loaded.')).toBeInTheDocument();
      const failedCalls = calls;
      await act(() => vi.advanceTimersByTimeAsync(12_000));
      expect(screen.getByText('The jobs could not be loaded.')).toBeInTheDocument();
      expect(calls).toBe(failedCalls);
    } finally {
      vi.useRealTimers();
    }
  });
});
