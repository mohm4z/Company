import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { cancelJobRun, getJobRun, retryJobRun } from '@shared/api/generated/jobs/jobs';
import { idempotentActionOptions, useIdempotencyKeys } from '@shared/api/idempotency';
import { isApiError, isIdempotencyInProgress } from '@shared/api/problemDetails';
import { jobsKeys } from '../../../shared/api/queryKeys';
import { pollInterval } from '../../../shared/lib/polling';
import { isFinalState } from '../../../shared/lib/runState';

/** One run with its events and attempts. Polled every 5 s while the tab is visible and the run is not final. */
export function useRunDetailsQuery(service: string, runId: string) {
  return useQuery({
    queryKey: jobsKeys.run(service, runId),
    queryFn: ({ signal }) => getJobRun(service, runId, { signal }),
    refetchInterval: (query) => pollInterval(query, (run) => isFinalState(run?.state)),
    refetchIntervalInBackground: false,
  });
}

/**
 * Retry (Failed / Cancelled) or cancel (Scheduled / Queued / Running). Every POST carries an `Idempotency-Key` made once
 * per user action: the same key after a lost answer, and while the server answers `409 SYS-PLT-0004` (`Idempotency.InProgress`) (sent
 * again after its `Retry-After`); a new one after a success or a definite refusal (another 4xx). Refreshes the run, the runs list, the definitions (last run) and the overview counts.
 */
export function useRunActionMutation(service: string, runId: string) {
  const queryClient = useQueryClient();
  const keys = useIdempotencyKeys();
  const answer = idempotentActionOptions(keys);
  return useMutation({
    retry: answer.retry,
    retryDelay: answer.retryDelay,
    mutationFn: (action: 'retry' | 'cancel') => {
      const options = { headers: keys.headersFor({ runId, action }) };
      return action === 'retry' ? retryJobRun(service, runId, options) : cancelJobRun(service, runId, options);
    },
    onSuccess: () => {
      answer.succeeded();
      return Promise.all([
        queryClient.invalidateQueries({ queryKey: jobsKeys.runs(service) }),
        queryClient.invalidateQueries({ queryKey: jobsKeys.definitions(service) }),
        queryClient.invalidateQueries({ queryKey: jobsKeys.overview() }),
      ]);
    },
    onError: (error) => {
      answer.failed(error);
      // 409: the run moved on (finished, or someone else acted): show its current state.
      if (isApiError(error) && error.status === 409 && !isIdempotencyInProgress(error)) return queryClient.invalidateQueries({ queryKey: jobsKeys.run(service, runId) });
    },
  });
}
