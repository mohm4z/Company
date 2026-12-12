/** Query key factory for the integrations module; mutations invalidate through these keys. */
export const integrationsKeys = {
  all: ['integrations'] as const,
  overview: () => [...integrationsKeys.all, 'overview'] as const,
  connectors: () => [...integrationsKeys.all, 'connectors'] as const,
  connections: {
    all: () => [...integrationsKeys.all, 'connections'] as const,
    list: () => [...integrationsKeys.connections.all(), 'list'] as const,
    detail: (id: string) => [...integrationsKeys.connections.all(), 'detail', id] as const,
  },
  bindings: () => [...integrationsKeys.all, 'bindings'] as const,
  callers: () => [...integrationsKeys.all, 'callers'] as const,
  calls: {
    all: () => [...integrationsKeys.all, 'calls'] as const,
    list: (filters: object) => [...integrationsKeys.calls.all(), 'list', filters] as const,
    detail: (id: string) => [...integrationsKeys.calls.all(), 'detail', id] as const,
  },
  requests: {
    all: () => [...integrationsKeys.all, 'requests'] as const,
    list: (filters: object) => [...integrationsKeys.requests.all(), 'list', filters] as const,
    detail: (id: string) => [...integrationsKeys.requests.all(), 'detail', id] as const,
  },
  inbound: {
    all: () => [...integrationsKeys.all, 'inbound'] as const,
    list: (filters: object) => [...integrationsKeys.inbound.all(), 'list', filters] as const,
    detail: (id: string) => [...integrationsKeys.inbound.all(), 'detail', id] as const,
  },
  partners: {
    all: () => [...integrationsKeys.all, 'partners'] as const,
    list: () => [...integrationsKeys.partners.all(), 'list'] as const,
    detail: (id: string) => [...integrationsKeys.partners.all(), 'detail', id] as const,
  },
};
