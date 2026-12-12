import { useQuery } from '@tanstack/react-query';
import { getConnection, listBindings, listCallers, listConnections, listConnectors } from '@shared/api/generated/integration/integration';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { LIST_POLL_MS } from '../../../shared/lib/requests';

/** The connectors compiled into Integration (settings schema, secret names, operations): changes only with a release. */
export function useConnectorsQuery() {
  return useQuery({
    queryKey: integrationsKeys.connectors(),
    queryFn: ({ signal }) => listConnectors({ signal }),
    staleTime: 5 * 60_000,
  });
}

export function useConnectionsQuery() {
  return useQuery({
    queryKey: integrationsKeys.connections.list(),
    queryFn: ({ signal }) => listConnections({ signal }),
  });
}

/** One connection with its settings, policies, secret dates, bindings, `actions` and `version` (for If-Match). */
export function useConnectionQuery(id: string) {
  return useQuery({
    queryKey: integrationsKeys.connections.detail(id),
    queryFn: ({ signal }) => getConnection(id, { signal }),
    refetchInterval: LIST_POLL_MS,
  });
}

export function useBindingsQuery() {
  return useQuery({
    queryKey: integrationsKeys.bindings(),
    queryFn: ({ signal }) => listBindings({ signal }),
    refetchInterval: LIST_POLL_MS,
  });
}

/** Machine clients and the capabilities each may call (`Integration:Callers`): read-only. */
export function useCallersQuery() {
  return useQuery({
    queryKey: integrationsKeys.callers(),
    queryFn: ({ signal }) => listCallers({ signal }),
    staleTime: 60_000,
  });
}
