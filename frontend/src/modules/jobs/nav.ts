import type { NavItem } from '@shared/types/module';
import { anyJobsAccess } from './permissions';

/** Sidebar entry, under "Administration" after Audit (see index.ts and app/modules.ts). Hidden without any job service. */
export const jobsNav: NavItem[] = [{ labelKey: 'jobs:nav.jobs', path: '/jobs', icon: 'jobs', permission: anyJobsAccess }];
