import { salesModule } from '@modules/sales';
import type { AppModule } from '@shared/types/module';
import { inventoryModule } from '@modules/inventory';
import { identityAdminModule } from '@modules/identity-admin';
import { authzAdminModule } from '@modules/authz-admin';
import { auditModule } from '@modules/audit';
import { jobsModule } from '@modules/jobs';
import { integrationsModule } from '@modules/integrations';
// plop:module-imports

/**
 * Every business module the app mounts, in sidebar order. The router and the sidebar read this list;
 * nothing else in app/ imports a module. `npm run generate:module` adds new modules here.
 */
export const appModules: readonly AppModule[] = [
  salesModule,
  inventoryModule,
  // Administration: the overview first, then roles and access, then users and sessions, then the audit trail.
  authzAdminModule,
  identityAdminModule,
  auditModule,
  jobsModule,
  integrationsModule,
  // plop:module-list
];
