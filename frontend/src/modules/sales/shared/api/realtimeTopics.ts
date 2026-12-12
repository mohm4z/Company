/**
 * Realtime topics of the Sales service (same strings as `SalesRealtimeTopics` in Sales.Api). Use with
 * `useRealtimeTopic` next to the query the topic keeps current.
 */
export const salesRealtimeTopics = {
  /** Sales' copy of Inventory's warehouses changed (sent after the copy was updated). Needs Customers.View. */
  warehouses: 'sales.warehouses',
  /** A customer changed outside this screen (e.g. a tax number revoked by the registry partner). Needs Customers.View. */
  customers: 'sales.customers',
} as const;
