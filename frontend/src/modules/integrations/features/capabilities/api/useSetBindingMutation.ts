import { useMutation, useQueryClient } from '@tanstack/react-query';
import { setBinding } from '@shared/api/generated/integration/integration';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { ifMatch } from '../../../shared/lib/requests';

export interface SetBindingVariables {
  capabilityId: string;
  connectionId: string;
  enabled: boolean;
  /** The binding's version as loaded; null for a capability that was never bound. */
  version: number | null;
}

/** Points a capability at a connection (or turns it off). PUT, with If-Match when the binding exists. */
export function useSetBindingMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ capabilityId, connectionId, enabled, version }: SetBindingVariables) =>
      setBinding(capabilityId, { connectionId, enabled }, { headers: ifMatch(version) }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: integrationsKeys.all }),
  });
}
