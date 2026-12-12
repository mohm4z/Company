import { keepPreviousData, useInfiniteQuery, useQuery } from '@tanstack/react-query';
import { getCall, listCalls } from '@shared/api/generated/integration/integration';
import type { ListCallsParams } from '@shared/api/generated/integration/model';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { LIST_POLL_MS } from '../../../shared/lib/requests';

export const PAGE_SIZE = 50;

export type CallFilters = Omit<ListCallsParams, 'cursor' | 'pageSize'>;

/** The calls log, newest first, one cursor page at a time; the loaded pages refresh every 10 s while visible. */
export function useCallsQuery(filters: CallFilters) {
  const params = { ...filters, pageSize: PAGE_SIZE };
  return useInfiniteQuery({
    queryKey: integrationsKeys.calls.list(params),
    queryFn: ({ pageParam, signal }) => listCalls({ ...params, cursor: pageParam }, { signal }),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (page) => page.nextCursor ?? undefined,
    placeholderData: keepPreviousData,
    refetchInterval: LIST_POLL_MS,
  });
}

/** One call with its masked bodies (only with Integration.Payloads.View, else `payloadsVisible` is false). */
export function useCallQuery(callId: string | null) {
  return useQuery({
    queryKey: integrationsKeys.calls.detail(callId ?? ''),
    queryFn: ({ signal }) => getCall(callId!, { signal }),
    enabled: !!callId,
  });
}
