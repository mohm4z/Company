import { act, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { env } from '@shared/config/env';
import { i18n } from '@shared/i18n/config';
import { renderWithProviders } from '@test/render';
import { server } from '@test/setup';
import type { JobsOverviewItem } from '../../shared/api/jobsOverview';
import { JobsOverviewPage } from '.';

const permissions = ['Sales.Jobs.View'];

const sales: JobsOverviewItem = {
  service: 'sales',
  name: 'Sales',
  nameAr: 'المبيعات',
  status: 'ok',
  summary: {
    service: 'sales',
    running: 1,
    queued: 2,
    scheduled: 3,
    failed: 4,
    succeededLast24Hours: 48,
    failedLast24Hours: 5,
    servers: 2,
    observedAtUtc: '2026-12-10T12:00:00Z',
  },
};

function mockOverview(items: JobsOverviewItem[]) {
  let calls = 0;
  server.use(
    http.get(`${env.apiBaseUrl}/jobs/overview`, () => {
      calls++;
      return HttpResponse.json(items);
    }),
  );
  return { calls: () => calls };
}

describe('jobs-overview', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('shows a card per service with running, queued, failed now, 24 h figures and servers', async () => {
    mockOverview([sales]);
    renderWithProviders(<JobsOverviewPage />, { permissions, route: '/jobs', path: '/jobs' });

    expect(screen.getByRole('heading', { level: 1, name: 'Background jobs' })).toBeInTheDocument();
    const card = (await screen.findByRole('heading', { level: 2, name: 'Sales' })).closest('article')!;
    expect(within(card).getByRole('link', { name: 'Sales' })).toHaveAttribute('href', '/jobs/sales');
    const value = (label: string) => within(card).getByText(label).nextElementSibling?.textContent;
    expect(value('Running')).toBe('1');
    expect(value('Queued')).toBe('2');
    expect(value('Failed now')).toBe('4');
    expect(value('Scheduled')).toBe('3');
    expect(value('Succeeded in 24 h')).toBe('48');
    expect(value('Failed in 24 h')).toBe('5');
    expect(value('Servers')).toBe('2');
    expect(within(card).queryByText('Unavailable')).not.toBeInTheDocument();
  });

  it('marks a worker that did not answer as Unavailable and one that refused as No access', async () => {
    mockOverview([
      { ...sales, status: 'unavailable', summary: null },
      { service: 'inventory', name: 'Inventory', nameAr: 'المخزون', status: 'forbidden', summary: null },
    ]);
    renderWithProviders(<JobsOverviewPage />, { permissions, route: '/jobs', path: '/jobs' });

    const salesCard = (await screen.findByRole('heading', { level: 2, name: /Sales/ })).closest('article')!;
    expect(within(salesCard).getByText('Unavailable')).toBeInTheDocument();
    expect(within(salesCard).getByText(/did not answer/)).toBeInTheDocument();
    expect(within(salesCard).getByRole('link', { name: 'Sales' })).toBeInTheDocument();

    const inventoryCard = screen.getByRole('heading', { level: 2, name: /Inventory/ }).closest('article')!;
    expect(within(inventoryCard).getByText('No access')).toBeInTheDocument();
    // No page to open without access.
    expect(within(inventoryCard).queryByRole('link')).not.toBeInTheDocument();
  });

  it('shows an empty state when the user sees no job service', async () => {
    mockOverview([]);
    renderWithProviders(<JobsOverviewPage />, { permissions, route: '/jobs', path: '/jobs' });

    expect(await screen.findByText('No job services')).toBeInTheDocument();
  });

  it('refreshes every 5 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const api = mockOverview([sales]);
      renderWithProviders(<JobsOverviewPage />, { permissions, route: '/jobs', path: '/jobs' });
      await screen.findByRole('heading', { level: 2, name: 'Sales' });
      expect(api.calls()).toBe(1);

      await act(() => vi.advanceTimersByTimeAsync(5000));
      await waitFor(() => expect(api.calls()).toBe(2));
    } finally {
      vi.useRealTimers();
    }
  });

  it('uses the Arabic names in Arabic', async () => {
    await i18n.changeLanguage('ar');
    mockOverview([sales]);
    renderWithProviders(<JobsOverviewPage />, { permissions, route: '/jobs', path: '/jobs' });

    expect(await screen.findByRole('heading', { level: 2, name: 'المبيعات' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'المهام الخلفية' })).toBeInTheDocument();
    expect(screen.getByText('فاشلة الآن')).toBeInTheDocument();
  });
});
