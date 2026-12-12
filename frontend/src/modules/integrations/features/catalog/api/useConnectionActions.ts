import { useMutation, useQueryClient } from '@tanstack/react-query';
import { disableConnection, enableConnection, getConnection, testConnection } from '@shared/api/generated/integration/integration';
import { useIdempotencyKeys } from '@shared/api/idempotency';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { ifMatch } from '../../../shared/lib/requests';

export interface SetEnabledVariables {
  id: string;
  enable: boolean;
  /** The version the screen loaded. The overview has none: it reads the connection first, then sends that version. */
  version?: number;
}

/** Enable or disable a connection (If-Match + Idempotency-Key). Refreshes the overview and the connection. */
export function useSetConnectionEnabledMutation() {
  const queryClient = useQueryClient();
  const keys = useIdempotencyKeys();
  return useMutation({
    mutationFn: async ({ id, enable, version }: SetEnabledVariables) => {
      const current = version ?? (await getConnection(id)).version;
      const headers = { ...ifMatch(current), ...keys.headersFor({ action: enable ? 'enable' : 'disable', id, version: current }) };
      await (enable ? enableConnection(id, { headers }) : disableConnection(id, { headers }));
    },
    onSuccess: () => {
      keys.reset();
      return queryClient.invalidateQueries({ queryKey: integrationsKeys.all });
    },
  });
}

/** "Test connection": one call to the vendor with the connection's settings and secrets; the answer says how it went. */
export function useTestConnectionMutation() {
  const queryClient = useQueryClient();
  const keys = useIdempotencyKeys();
  return useMutation({
    mutationFn: (id: string) => testConnection(id, { headers: keys.headersFor({ action: 'test', id }) }),
    onSuccess: () => {
      keys.reset();
      return Promise.all([
        queryClient.invalidateQueries({ queryKey: integrationsKeys.overview() }),
        queryClient.invalidateQueries({ queryKey: integrationsKeys.calls.all() }),
      ]);
    },
  });
}
