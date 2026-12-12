import type { ModuleRoute } from '@shared/types/module';
import { readIntegrations } from './permissions';

/**
 * Mounted under /integrations by app/router (docs/plans/INTEGRATION-PLAN.md §13). Each page is lazy-loaded into its own
 * chunk. Every screen needs View or Manage; what a user may change comes from the DTOs' `actions`.
 */
const handle = { permission: readIntegrations };

export const integrationsRoutes: ModuleRoute[] = [
  {
    index: true,
    handle,
    lazy: () => import('./features/overview').then((m) => ({ Component: m.OverviewPage })),
  },
  {
    path: 'connections/:connectionId',
    handle,
    lazy: () => import('./features/connection').then((m) => ({ Component: m.ConnectionPage })),
  },
  {
    path: 'capabilities',
    handle,
    lazy: () => import('./features/capabilities').then((m) => ({ Component: m.CapabilitiesPage })),
  },
  {
    path: 'activity',
    handle,
    lazy: () => import('./features/activity').then((m) => ({ Component: m.ActivityPage })),
  },
  {
    path: 'requests',
    handle,
    lazy: () => import('./features/async-requests').then((m) => ({ Component: m.AsyncRequestsPage })),
  },
  {
    path: 'inbound',
    handle,
    lazy: () => import('./features/inbound').then((m) => ({ Component: m.InboundPage })),
  },
  {
    path: 'partners',
    handle,
    lazy: () => import('./features/partners').then((m) => ({ Component: m.PartnersPage })),
  },
  {
    path: 'partners/:partnerId',
    handle,
    lazy: () => import('./features/partners').then((m) => ({ Component: m.PartnerPage })),
  },
  // plop:routes
];
