import type { AppModule } from '@shared/types/module';
import { integrationsNav } from './nav';
import { integrationsPermissions } from './permissions';
import { integrationsRoutes } from './routes';

/**
 * Public API of the module: the only thing app/ imports. The Integration service's admin screens
 * (docs/plans/INTEGRATION-PLAN.md §13): connections, capabilities, the calls log, async requests, inbound messages, partners.
 */
export const integrationsModule = {
  name: 'integrations',
  routes: integrationsRoutes,
  nav: integrationsNav,
  navSection: 'common:nav.administration',
  permissions: integrationsPermissions,
} satisfies AppModule;
