import { useMutation, useQueryClient } from '@tanstack/react-query';
import { setConnectionPolicy, setConnectionSecret, updateConnectionSettings } from '@shared/api/generated/integration/integration';
import type { CallLogLevel, ConnectionPolicyRequest } from '@shared/api/generated/integration/model';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { ifMatch } from '../../../shared/lib/requests';

/**
 * Changes of one connection. Each sends the version the screen loaded in `If-Match` (412 when someone changed the
 * connection since) and refreshes the connection, the list and the overview. PUTs are idempotent by themselves.
 */
function useRefresh(id: string) {
  const queryClient = useQueryClient();
  return () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: integrationsKeys.connections.all() }),
      queryClient.invalidateQueries({ queryKey: integrationsKeys.overview() }),
    ]).then(() => queryClient.invalidateQueries({ queryKey: integrationsKeys.connections.detail(id) }));
}

export interface SettingsVariables {
  version: number;
  name: string;
  logLevel: CallLogLevel;
  settings: Record<string, unknown>;
}

export function useUpdateSettingsMutation(id: string) {
  const refresh = useRefresh(id);
  return useMutation({
    mutationFn: ({ version, name, logLevel, settings }: SettingsVariables) =>
      updateConnectionSettings(id, { name, logLevel, settings }, { headers: ifMatch(version) }),
    onSuccess: refresh,
  });
}

export function useSetSecretMutation(id: string) {
  const refresh = useRefresh(id);
  return useMutation({
    mutationFn: ({ version, name, value }: { version: number; name: string; value: string }) =>
      setConnectionSecret(id, name, { value }, { headers: ifMatch(version) }),
    onSuccess: refresh,
  });
}

export function useSetPolicyMutation(id: string) {
  const refresh = useRefresh(id);
  return useMutation({
    mutationFn: ({ version, operationId, policy }: { version: number; operationId: string; policy: ConnectionPolicyRequest }) =>
      setConnectionPolicy(id, operationId, policy, { headers: ifMatch(version) }),
    onSuccess: refresh,
  });
}
