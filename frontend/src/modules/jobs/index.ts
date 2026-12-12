import type { AppModule } from '@shared/types/module';
import { jobsNav } from './nav';
import { jobsPermissions } from './permissions';
import { jobsRoutes } from './routes';

/** Public API of the module: the only thing app/ imports. Background jobs of every worker (docs/plans/BACKGROUND-JOBS-PLAN.md §10). */
export const jobsModule = {
  name: 'jobs',
  routes: jobsRoutes,
  nav: jobsNav,
  navSection: 'common:nav.administration',
  permissions: jobsPermissions,
} satisfies AppModule;
