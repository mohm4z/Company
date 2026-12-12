import { useMutation, useQueryClient } from '@tanstack/react-query';
import { pauseJobDefinition, resumeJobDefinition, startJobRun } from '@shared/api/generated/jobs/jobs';
import type { StartJobRunRequest } from '@shared/api/generated/jobs/model';
import { idempotentActionOptions, useIdempotencyKeys } from '@shared/api/idempotency';
import { jobsKeys } from '../../../shared/api/queryKeys';

/*
 * Every POST of the worker requires `Idempotency-Key` (J5). One key per user action: pressing the button again after a
 * lost answer (network error, 5xx) sends the same key and gets the first answer. `409 SYS-PLT-0004` (`Idempotency.InProgress`) (the
 * first request with the key still runs) keeps the key and is sent again after its `Retry-After`. A success or a
 * definite refusal (another 4xx) ends the action, so the next press is a new one (PR 9 review finding 5).
 */

/** Run now (`runAtUtc` null) or at a time. Refreshes the runs, the definitions (last run) and the overview counts. */
export function useStartRunMutation(service: string) {
  const queryClient = useQueryClient();
  const keys = useIdempotencyKeys();
  const answer = idempotentActionOptions(keys);
  return useMutation({
    retry: answer.retry,
    retryDelay: answer.retryDelay,
    mutationFn: ({ definitionId, request }: { definitionId: string; request: StartJobRunRequest }) =>
      startJobRun(service, definitionId, request, { headers: keys.headersFor({ definitionId, request }) }),
    onSuccess: () => {
      answer.succeeded();
      return Promise.all([
        queryClient.invalidateQueries({ queryKey: jobsKeys.runs(service) }),
        queryClient.invalidateQueries({ queryKey: jobsKeys.definitions(service) }),
        queryClient.invalidateQueries({ queryKey: jobsKeys.overview() }),
      ]);
    },
    onError: answer.failed,
  });
}

/** Pause or resume a recurring definition's schedule. Refreshes the definitions (paused flag, next run). */
export function usePauseResumeMutation(service: string) {
  const queryClient = useQueryClient();
  const keys = useIdempotencyKeys();
  const answer = idempotentActionOptions(keys);
  return useMutation({
    retry: answer.retry,
    retryDelay: answer.retryDelay,
    mutationFn: ({ definitionId, action }: { definitionId: string; action: 'pause' | 'resume' }) => {
      const options = { headers: keys.headersFor({ definitionId, action }) };
      return action === 'pause' ? pauseJobDefinition(service, definitionId, options) : resumeJobDefinition(service, definitionId, options);
    },
    onSuccess: () => {
      answer.succeeded();
      return queryClient.invalidateQueries({ queryKey: jobsKeys.definitions(service) });
    },
    onError: answer.failed,
  });
}
