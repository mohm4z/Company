import type { ModuleRoute } from '@shared/types/module';
import { anyJobsAccess } from './permissions';

/**
 * Mounted under /jobs by app/router. Each page is lazy-loaded into its own chunk. The routes only need some job
 * permission; a service the user cannot see answers 403/404 from its worker and the page says so.
 */
export const jobsRoutes: ModuleRoute[] = [
  {
    index: true,
    handle: { permission: anyJobsAccess },
    lazy: () => import('./features/jobs-overview').then((m) => ({ Component: m.JobsOverviewPage })),
  },
  {
    path: ':service',
    handle: { permission: anyJobsAccess },
    lazy: () => import('./features/service-jobs').then((m) => ({ Component: m.ServiceJobsPage })),
  },
  {
    path: ':service/runs/:runId',
    handle: { permission: anyJobsAccess },
    lazy: () => import('./features/run-details').then((m) => ({ Component: m.RunDetailsPage })),
  },
  // plop:routes
];
