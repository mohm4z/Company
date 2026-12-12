import type { NavItem } from '@shared/types/module';
import { readIntegrations } from './permissions';

/** Sidebar entries, under "Administration" (see index.ts). labelKey lives in shared/i18n/locales/<lang>/integrations.json. */
export const integrationsNav: NavItem[] = [
  { labelKey: 'integrations:nav.overview', path: '/integrations', icon: 'integrations', permission: readIntegrations },
  { labelKey: 'integrations:nav.capabilities', path: '/integrations/capabilities', permission: readIntegrations },
  { labelKey: 'integrations:nav.activity', path: '/integrations/activity', permission: readIntegrations },
  { labelKey: 'integrations:nav.requests', path: '/integrations/requests', permission: readIntegrations },
  { labelKey: 'integrations:nav.inbound', path: '/integrations/inbound', permission: readIntegrations },
  { labelKey: 'integrations:nav.partners', path: '/integrations/partners', permission: readIntegrations },
];
