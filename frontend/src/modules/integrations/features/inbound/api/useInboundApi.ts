import { keepPreviousData, useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { getInboundMessage, listInboundMessages, replayInboundMessage } from '@shared/api/generated/integration/integration';
import type { ListInboundMessagesParams } from '@shared/api/generated/integration/model';
import { useIdempotencyKeys } from '@shared/api/idempotency';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { DETAILS_POLL_MS, LIST_POLL_MS } from '../../../shared/lib/requests';

export type InboundFilters = Omit<ListInboundMessagesParams, 'cursor' | 'pageSize'>;

export function useInboundMessagesQuery(filters: InboundFilters) {
  const params = { ...filters, pageSize: 50 };
  return useInfiniteQuery({
    queryKey: integrationsKeys.inbound.list(params),
    queryFn: ({ pageParam, signal }) => listInboundMessages({ ...params, cursor: pageParam }, { signal }),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (page) => page.nextCursor ?? undefined,
    placeholderData: keepPreviousData,
    refetchInterval: LIST_POLL_MS,
  });
}

/** One message with its masked body; polled while it is still Received. */
export function useInboundMessageQuery(id: string | null) {
  return useQuery({
    queryKey: integrationsKeys.inbound.detail(id ?? ''),
    queryFn: ({ signal }) => getInboundMessage(id!, { signal }),
    enabled: !!id,
    refetchInterval: (query) => (query.state.data && query.state.data.message.state !== 'Received' ? false : DETAILS_POLL_MS),
  });
}

/** A failed message goes back to Received and is delivered again. Idempotency-Key per click. */
export function useReplayInboundMutation() {
  const queryClient = useQueryClient();
  const keys = useIdempotencyKeys();
  return useMutation({
    mutationFn: (id: string) => replayInboundMessage(id, { headers: keys.headersFor({ id, action: 'replay' }) }),
    onSuccess: () => {
      keys.reset();
      return Promise.all([
        queryClient.invalidateQueries({ queryKey: integrationsKeys.inbound.all() }),
        queryClient.invalidateQueries({ queryKey: integrationsKeys.overview() }),
      ]);
    },
  });
}
