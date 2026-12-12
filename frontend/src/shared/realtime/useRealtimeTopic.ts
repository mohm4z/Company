import { useQueryClient, type QueryKey } from '@tanstack/react-query';
import { use, useCallback, useEffect, useEffectEvent } from 'react';
import { DEFAULT_STALE_TIME, REALTIME_STALE_TIME } from '@shared/api/queryClient';
import { RealtimeContext } from './RealtimeContext';

export interface RealtimeTopicOptions {
  /** `staleTime` while the topic is not confirmed (signed out, disconnected, forbidden). Default 30 s. */
  fallbackStaleTime?: number;
}

/**
 * Keeps queries current from a realtime topic (docs/plans/CACHING-REALTIME-PLAN.md §7): while mounted, the topic is
 * subscribed (shared with every other user of the same topic) and each `changed` message invalidates `queryKeys`.
 *
 * Returns `staleTime` for the covered query: 5 min for data loaded while the subscription was confirmed (a change
 * would have invalidated it), `fallbackStaleTime` otherwise. Without a RealtimeProvider (feature tests) it subscribes
 * nothing and always falls back.
 *
 * ```ts
 * const { staleTime } = useRealtimeTopic(inventoryRealtimeTopics.warehouses, [inventoryKeys.warehouses.all()]);
 * return useQuery({ queryKey, queryFn, staleTime });
 * ```
 */
export function useRealtimeTopic(topic: string, queryKeys: readonly QueryKey[], { fallbackStaleTime = DEFAULT_STALE_TIME }: RealtimeTopicOptions = {}) {
  const client = use(RealtimeContext);
  const queryClient = useQueryClient();

  // Reads the latest keys without re-subscribing when the caller passes a new array each render.
  const invalidate = useEffectEvent(() => {
    for (const queryKey of queryKeys) void queryClient.invalidateQueries({ queryKey });
  });

  useEffect(() => client?.subscribe(topic, () => invalidate()), [client, topic]);

  const staleTime = useCallback(
    (query: { state: { dataUpdatedAt: number } }) =>
      client?.isCovered(topic, query.state.dataUpdatedAt) ? REALTIME_STALE_TIME : fallbackStaleTime,
    [client, topic, fallbackStaleTime],
  );

  return { staleTime };
}
