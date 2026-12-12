import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { listJobDefinitions, listJobRuns } from '@shared/api/generated/jobs/jobs';
import type { ListJobRunsParams } from '@shared/api/generated/jobs/model';
import { jobsKeys } from '../../../shared/api/queryKeys';
import { pollInterval } from '../../../shared/lib/polling';

/** Every definition of the service with its schedule, last run and the caller's actions; polled while visible. */
export function useDefinitionsQuery(service: string) {
  return useQuery({
    queryKey: jobsKeys.definitions(service),
    queryFn: ({ signal }) => listJobDefinitions(service, { signal }),
    refetchInterval: pollInterval,
    refetchIntervalInBackground: false,
  });
}

/** One page of runs, newest first, with the filters; the previous page stays on screen while the next loads. */
export function useRunsQuery(service: string, params: ListJobRunsParams) {
  return useQuery({
    queryKey: jobsKeys.runList(service, params),
    queryFn: ({ signal }) => listJobRuns(service, params, { signal }),
    placeholderData: keepPreviousData,
    refetchInterval: pollInterval,
    refetchIntervalInBackground: false,
  });
}
