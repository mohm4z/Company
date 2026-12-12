import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  createPartnerKey,
  disablePartner,
  enablePartner,
  getPartner,
  listPartners,
  putPartner,
  revokePartnerKey,
} from '@shared/api/generated/integration/integration';
import type { PutPartnerRequest } from '@shared/api/generated/integration/model';
import { useIdempotencyKeys } from '@shared/api/idempotency';
import { integrationsKeys } from '../../../shared/api/queryKeys';
import { ifMatch, LIST_POLL_MS } from '../../../shared/lib/requests';

export function usePartnersQuery() {
  return useQuery({
    queryKey: integrationsKeys.partners.list(),
    queryFn: ({ signal }) => listPartners({ signal }),
    refetchInterval: LIST_POLL_MS,
  });
}

export function usePartnerQuery(id: string) {
  return useQuery({
    queryKey: integrationsKeys.partners.detail(id),
    queryFn: ({ signal }) => getPartner(id, { signal }),
  });
}

function useRefresh() {
  const queryClient = useQueryClient();
  return () => queryClient.invalidateQueries({ queryKey: integrationsKeys.partners.all() });
}

/** Create (no version) or edit (If-Match with the loaded version) a partner. PUT is idempotent by itself. */
export function usePutPartnerMutation() {
  const refresh = useRefresh();
  return useMutation({
    mutationFn: ({ id, request, version }: { id: string; request: PutPartnerRequest; version?: number }) =>
      putPartner(id, request, { headers: ifMatch(version) }),
    onSuccess: refresh,
  });
}

export function useSetPartnerEnabledMutation() {
  const refresh = useRefresh();
  const keys = useIdempotencyKeys();
  return useMutation({
    mutationFn: ({ id, enable, version }: { id: string; enable: boolean; version: number }) => {
      const headers = { ...ifMatch(version), ...keys.headersFor({ id, action: enable ? 'enable' : 'disable', version }) };
      return enable ? enablePartner(id, { headers }) : disablePartner(id, { headers });
    },
    onSuccess: () => {
      keys.reset();
      return refresh();
    },
  });
}

/**
 * A new key. The answer carries the secret, shown once and never again; no Idempotency-Key on purpose (a replayed
 * answer would hand the secret out twice, docs/plans/INTEGRATION-PLAN.md §11).
 */
export function useCreatePartnerKeyMutation() {
  const refresh = useRefresh();
  return useMutation({
    mutationFn: ({ id, expiresAtUtc }: { id: string; expiresAtUtc: string | null }) => createPartnerKey(id, { expiresAtUtc }),
    onSuccess: refresh,
  });
}

export function useRevokePartnerKeyMutation() {
  const refresh = useRefresh();
  const keys = useIdempotencyKeys();
  return useMutation({
    mutationFn: ({ id, keyId }: { id: string; keyId: string }) => revokePartnerKey(id, keyId, { headers: keys.headersFor({ id, keyId, action: 'revoke' }) }),
    onSuccess: () => {
      keys.reset();
      return refresh();
    },
  });
}
