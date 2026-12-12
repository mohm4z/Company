import { useQuery } from '@tanstack/react-query';
import { getOverview } from '@shared/api/generated/integration/integration';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { LIST_POLL_MS } from '../../../shared/lib/requests';

/** A card per connection plus the queue totals; refreshed every 10 s while the tab is visible. */
export function useOverviewQuery() {
  return useQuery({
    queryKey: integrationsKeys.overview(),
    queryFn: ({ signal }) => getOverview({ signal }),
    refetchInterval: LIST_POLL_MS,
  });
}
