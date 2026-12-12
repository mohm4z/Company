import { useQuery } from '@tanstack/react-query';
import type { JobsSummary } from '../lib/types';
import { httpRequest } from '@shared/api/httpClient';
import { pollInterval } from '../lib/polling';
import { jobsKeys } from './queryKeys';

/**
 * `GET /api/jobs/overview` (Web.Bff, docs/plans/BACKGROUND-JOBS-PLAN.md §14 "As built (phase J6)"). Web.Bff publishes no
 * OpenAPI document, so this one call is written by hand. It lives in the module's shared folder because the overview and
 * the service page both read it (the service's names and whether its worker answers).
 */
export type JobsServiceStatus = 'ok' | 'unavailable' | 'forbidden';

export interface JobsOverviewItem {
  /** The `{service}` of `/api/jobs/{service}/...`. */
  service: string;
  name: string;
  nameAr: string;
  status: JobsServiceStatus;
  /** Only when `status` is `ok`. */
  summary: JobsSummary | null;
}

export const getJobsOverview = (signal?: AbortSignal) => httpRequest<JobsOverviewItem[]>('/jobs/overview', { method: 'GET', signal });

/** The job services the user may see, in configuration order, refreshed every 5 s while the tab is visible. */
export function useJobsOverviewQuery() {
  return useQuery({
    queryKey: jobsKeys.overview(),
    queryFn: ({ signal }) => getJobsOverview(signal),
    refetchInterval: pollInterval,
    refetchIntervalInBackground: false,
  });
}
