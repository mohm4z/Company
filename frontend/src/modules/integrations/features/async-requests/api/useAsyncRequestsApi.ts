import { keepPreviousData, useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { cancelAsyncRequest, getAsyncRequest, listAsyncRequests, replayAsyncRequest } from '@shared/api/generated/integration/integration';
import type { AsyncRequestState, ListAsyncRequestsParams } from '@shared/api/generated/integration/model';
import { useIdempotencyKeys } from '@shared/api/idempotency';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { DETAILS_POLL_MS, LIST_POLL_MS } from '../../../shared/lib/requests';

export type RequestFilters = Omit<ListAsyncRequestsParams, 'cursor' | 'pageSize'>;

/** A request in one of these states changes no more (until someone replays it). */
export const FINAL_STATES: readonly AsyncRequestState[] = ['Succeeded', 'Failed', 'Cancelled'];

export function useAsyncRequestsQuery(filters: RequestFilters) {
  const params = { ...filters, pageSize: 50 };
  return useInfiniteQuery({
    queryKey: integrationsKeys.requests.list(params),
    queryFn: ({ pageParam, signal }) => listAsyncRequests({ ...params, cursor: pageParam }, { signal }),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (page) => page.nextCursor ?? undefined,
    placeholderData: keepPreviousData,
    refetchInterval: LIST_POLL_MS,
  });
}

/** One request with its attempts; polled while it is not final. */
export function useAsyncRequestQuery(id: string | null) {
  return useQuery({
    queryKey: integrationsKeys.requests.detail(id ?? ''),
    queryFn: ({ signal }) => getAsyncRequest(id!, { signal }),
    enabled: !!id,
    refetchInterval: (query) => (query.state.data && FINAL_STATES.includes(query.state.data.request.state) ? false : DETAILS_POLL_MS),
  });
}

/** Replay (a failed or cancelled request goes back to Pending) or Cancel (a waiting one stops). Idempotency-Key per click. */
export function useRequestActionMutation() {
  const queryClient = useQueryClient();
  const keys = useIdempotencyKeys();
  return useMutation({
    mutationFn: ({ id, action }: { id: string; action: 'replay' | 'cancel' }) => {
      const options = { headers: keys.headersFor({ id, action }) };
      return action === 'replay' ? replayAsyncRequest(id, options) : cancelAsyncRequest(id, options);
    },
    onSuccess: () => {
      keys.reset();
      return Promise.all([
        queryClient.invalidateQueries({ queryKey: integrationsKeys.requests.all() }),
        queryClient.invalidateQueries({ queryKey: integrationsKeys.overview() }),
      ]);
    },
  });
}
