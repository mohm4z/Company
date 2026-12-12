import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { listCustomers } from '@shared/api/generated/sales/sales';
import type { ListCustomersParams } from '@shared/api/generated/sales/model';
import { useRealtimeTopic } from '@shared/realtime';
import { salesKeys } from '../../../shared/api/queryKeys';
import { salesRealtimeTopics } from '../../../shared/api/realtimeTopics';

/**
 * One page of customers (cursor paging, round-3 item 4). Keeps the previous page on screen while the next one loads.
 * Ask for `includeTotal` only on the first page of a search: counting is the expensive part of a list request.
 * The `sales.customers` topic refetches it when a customer changes outside this screen (a tax number revoked by the
 * registry partner turns its chip to "Revoked" without a reload).
 */
export function useCustomersQuery(params: ListCustomersParams) {
  useRealtimeTopic(salesRealtimeTopics.customers, [salesKeys.customers.all()]);
  return useQuery({
    queryKey: salesKeys.customers.list(params),
    queryFn: ({ signal }) => listCustomers(params, { signal }),
    placeholderData: keepPreviousData,
  });
}
