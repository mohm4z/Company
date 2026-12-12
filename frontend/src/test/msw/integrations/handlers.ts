import { http, HttpResponse, type HttpHandler } from 'msw';
import type {
  AsyncRequestDto,
  BindingDto,
  CallDto,
  CallerDto,
  ConnectionDto,
  ConnectionOverviewDto,
  ConnectorDto,
  InboundMessageDto,
  OverviewDto,
  PartnerDto,
} from '@shared/api/generated/integration/model';
import { ErrorCodes } from '@shared/api/problemDetails';
import { env } from '@shared/config/env';

/**
 * A stateful mock of the Integration management API (docs/plans/INTEGRATION-PLAN.md §11): the same rules as the backend
 * for the screens' sake. Changes need `If-Match` with the current version (412 when stale, 428 when missing where the
 * API requires it); enable / disable / test / replay / cancel / revoke need an `Idempotency-Key` (400 without). Every
 * request is recorded in `requests` so tests can check headers and bodies.
 */
export const integrationBase = `${env.apiBaseUrl}/integration`;

const NOW = '2026-12-12T09:00:00Z';

export interface RecordedRequest {
  method: string;
  path: string;
  query: URLSearchParams;
  headers: Headers;
  body: unknown;
}

const operations = [
  { id: 'party-verification.verify', capabilityId: 'party-verification', mode: 'Sync' as const, idempotent: true },
  { id: 'crm.create-customer', capabilityId: 'crm', mode: 'Async' as const, idempotent: true },
];

/** The real MockPartnerSettings has only `baseUrl`; the other properties exercise every kind the settings form renders. */
export const mockConnector: ConnectorDto = {
  id: 'mockpartner',
  nameEn: 'Mock partner',
  nameAr: 'الشريك التجريبي',
  vendor: 'Company',
  version: '1.0',
  capabilities: ['party-verification', 'crm'],
  operations,
  settingsSchema: {
    $schema: 'https://json-schema.org/draft/2020-12/schema',
    type: 'object',
    description: 'Mock partner connection settings.',
    properties: {
      baseUrl: { type: 'string', format: 'uri', minLength: 1, maxLength: 300, description: 'Base address of the mock partner.' },
      scenario: { type: ['string', 'null'], enum: ['ok', 'all503', 'slow', null], description: 'Forced answer of the mock.' },
      pageSize: { type: 'integer', minimum: 1, maximum: 500 },
      verbose: { type: 'boolean' },
    },
    required: ['baseUrl'],
    additionalProperties: false,
  },
  secretNames: ['ApiKey'],
  inboundEvents: ['party.verification-revoked'],
  inboundQueries: ['customer.by-tax-number'],
};

const policy = (operationId: string, mode: 'Sync' | 'Async', isDefault = true) => ({
  operationId,
  mode,
  isDefault,
  timeoutMs: 5000,
  maxAttempts: mode === 'Async' ? 8 : 1,
  retryInitialDelayMs: 2000,
  retryMaxDelayMs: 600_000,
  breakerFailureRatioPercent: 50,
  breakerMinimumThroughput: 10,
  breakerBreakSeconds: 30,
  concurrencyLimit: 20,
  rateLimitPerSecond: 0,
  ordered: false,
});

const connectionActions = (enabled: boolean) => [enabled ? 'disable' : 'enable', 'editSettings', 'editPolicies', 'test', 'setSecrets'];

export function seedConnection(overrides: Partial<ConnectionDto> = {}): ConnectionDto {
  const enabled = overrides.enabled ?? true;
  return {
    id: 'mock-main',
    connectorId: 'mockpartner',
    connectorName: 'Mock partner',
    name: 'Mock partner (main)',
    enabled,
    logLevel: 'Masked',
    settings: { baseUrl: 'http://mockpartner:8080', scenario: 'ok' },
    policies: [policy('party-verification.verify', 'Sync'), policy('crm.create-customer', 'Async')],
    secrets: [{ name: 'ApiKey', isSet: true, updatedAtUtc: '2026-12-10T08:00:00Z' }],
    boundCapabilities: ['party-verification', 'crm'],
    actions: connectionActions(enabled),
    version: 3,
    changedAtUtc: '2026-12-10T08:00:00Z',
    changedBy: 'admin',
    ...overrides,
  };
}

export function seedCall(overrides: Partial<CallDto> = {}): CallDto {
  return {
    callId: 'call-1',
    direction: 'Sync',
    operation: 'party-verification.verify',
    connectionId: 'mock-main',
    caller: 'sales',
    outcome: 'Success',
    vendorStatus: 200,
    durationMs: 120,
    attempt: 1,
    requestId: null,
    correlationId: 'corr-1',
    errorId: null,
    traceId: '4bf92f3577b34da6a3ce929d0e0e4736',
    detail: null,
    atUtc: NOW,
    ...overrides,
  };
}

export function seedRequest(overrides: Partial<AsyncRequestDto> = {}): AsyncRequestDto {
  return {
    requestId: 'req-1',
    operationId: 'crm.create-customer',
    caller: 'sales',
    correlationId: 'corr-2',
    orderingKey: null,
    state: 'Failed',
    attempts: 8,
    nextAttemptAtUtc: null,
    connectionId: 'mock-main',
    lastOutcome: 'Unavailable',
    lastErrorId: 'ERR-7F3A',
    lastDetail: 'The vendor answered 503.',
    rejectionCode: null,
    createdAtUtc: '2026-12-12T08:00:00Z',
    updatedAtUtc: NOW,
    completedAtUtc: NOW,
    actions: ['replay'],
    ...overrides,
  };
}

export function seedInbound(overrides: Partial<InboundMessageDto> = {}): InboundMessageDto {
  return {
    receiptId: 'rcpt-1',
    partnerId: 'acme',
    eventType: 'party.verification-revoked',
    eventId: 'evt-1',
    state: 'Failed',
    attempts: 5,
    capabilityId: 'party-verification',
    lastErrorId: 'ERR-9C21',
    lastDetail: 'Sales did not accept the event.',
    traceId: '0af7651916cd43dd8448eb211c80319c',
    receivedAtUtc: '2026-12-12T08:30:00Z',
    updatedAtUtc: NOW,
    processedAtUtc: null,
    actions: ['replay'],
    ...overrides,
  };
}

export function seedPartner(overrides: Partial<PartnerDto> = {}): PartnerDto {
  const enabled = overrides.enabled ?? true;
  return {
    id: 'acme',
    name: 'Acme Registry',
    connectorId: 'mockpartner',
    enabled,
    allowedEvents: ['party.verification-revoked'],
    allowedQueries: [],
    ipAllowList: [],
    rateLimitPerMinute: 600,
    version: 2,
    createdAtUtc: '2026-12-01T08:00:00Z',
    changedAtUtc: '2026-12-01T08:00:00Z',
    changedBy: 'admin',
    keys: [{ keyId: 'key-old', createdAtUtc: '2026-12-01T08:00:00Z', expiresAtUtc: null, revokedAtUtc: null, active: true, actions: ['revoke'] }],
    actions: ['edit', enabled ? 'disable' : 'enable', 'createKey'],
    ...overrides,
  };
}

export interface IntegrationMockState {
  connections: ConnectionDto[];
  bindings: BindingDto[];
  callers: CallerDto[];
  calls: CallDto[];
  requests: AsyncRequestDto[];
  inbound: InboundMessageDto[];
  partners: PartnerDto[];
  /** Connection ids whose circuit breaker is open (the "all503" scenario). */
  circuitOpen: string[];
  /** Whether the user may see bodies (Integration.Payloads.View). */
  payloadsVisible: boolean;
}

export function seedState(overrides: Partial<IntegrationMockState> = {}): IntegrationMockState {
  return {
    connections: [seedConnection()],
    bindings: [
      { capabilityId: 'party-verification', operations: [operations[0]!], connectionId: 'mock-main', enabled: true, version: 1, changedAtUtc: NOW, changedBy: 'admin', actions: ['edit'] },
      { capabilityId: 'crm', operations: [operations[1]!], connectionId: null, enabled: false, version: null, changedAtUtc: null, changedBy: null, actions: ['edit'] },
    ],
    callers: [
      { clientId: 'sales', capabilities: ['party-verification', 'crm'], unknownCapabilities: [], resultsTopic: 'integration.results.sales', actions: [] },
      { clientId: 'legacy', capabilities: [], unknownCapabilities: ['payments'], resultsTopic: '', actions: [] },
    ],
    calls: [
      seedCall(),
      seedCall({ callId: 'call-2', outcome: 'Unavailable', vendorStatus: 503, errorId: 'ERR-5D10', detail: 'The vendor answered 503.', atUtc: '2026-12-12T08:59:00Z' }),
    ],
    requests: [seedRequest(), seedRequest({ requestId: 'req-2', state: 'WaitingRetry', attempts: 2, completedAtUtc: null, nextAttemptAtUtc: '2026-12-12T09:05:00Z', actions: ['cancel'] })],
    inbound: [seedInbound(), seedInbound({ receiptId: 'rcpt-2', eventId: 'evt-2', state: 'Processed', processedAtUtc: NOW, lastErrorId: null, lastDetail: null, actions: [] })],
    partners: [seedPartner()],
    circuitOpen: [],
    payloadsVisible: true,
    ...overrides,
  };
}

const problem = (status: number, title: string, code?: string) =>
  HttpResponse.json(
    { type: 'about:blank', title, status, errorId: `ERR-${status}`, traceId: 'trace-mock', ...(code ? { codes: [code], details: [{ code }] } : {}) },
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  );

function overviewOf(state: IntegrationMockState): OverviewDto {
  const connections: ConnectionOverviewDto[] = state.connections.map((c) => {
    const circuitOpen = state.circuitOpen.includes(c.id);
    const bound = state.bindings.some((b) => b.connectionId === c.id && b.enabled);
    const calls = state.calls.filter((call) => call.connectionId === c.id);
    const failures = calls.filter((call) => call.outcome !== 'Success').length;
    const badges = [...(c.enabled ? [] : ['disabled']), ...(circuitOpen ? ['circuitOpen'] : []), ...(bound ? [] : ['notBound'])];
    return {
      id: c.id,
      name: c.name,
      connectorId: c.connectorId,
      connectorName: c.connectorName,
      enabled: c.enabled,
      boundCapabilities: state.bindings.filter((b) => b.connectionId === c.id).map((b) => b.capabilityId),
      health: !c.enabled ? 'Disabled' : circuitOpen ? 'Failing' : failures > 0 ? 'Degraded' : calls.length ? 'Healthy' : 'Unknown',
      lastTest: null,
      lastCallAtUtc: calls[0]?.atUtc ?? null,
      lastCallOutcome: calls[0]?.outcome ?? null,
      circuitOpen,
      lastCircuitOpenAtUtc: circuitOpen ? NOW : null,
      calls24h: calls.length,
      failures24h: failures,
      asyncWaitingRetry: state.requests.filter((r) => r.connectionId === c.id && r.state === 'WaitingRetry').length,
      asyncPaused: state.requests.filter((r) => r.connectionId === c.id && r.state === 'Paused').length,
      asyncFailed: state.requests.filter((r) => r.connectionId === c.id && r.state === 'Failed').length,
      inboundFailed: state.inbound.filter((m) => m.state === 'Failed').length,
      badges,
      actions: [c.enabled ? 'disable' : 'enable', 'test'],
    };
  });
  const count = (s: string) => state.requests.filter((r) => r.state === s).length;
  return {
    generatedAtUtc: NOW,
    connections,
    totals: {
      asyncPending: count('Pending'),
      asyncWaitingRetry: count('WaitingRetry'),
      asyncPaused: count('Paused'),
      asyncFailed: count('Failed'),
      inboundReceived: state.inbound.filter((m) => m.state === 'Received').length,
      inboundFailed: state.inbound.filter((m) => m.state === 'Failed').length,
    },
  };
}

/** The mock's handlers over `state` (mutated in place) plus the log of every request. */
export function createIntegrationMock(state: IntegrationMockState = seedState()) {
  const requests: RecordedRequest[] = [];
  const base = integrationBase;

  const record = async (request: Request) => {
    const text = request.method === 'GET' ? '' : await request.clone().text();
    let body: unknown;
    try {
      body = text ? JSON.parse(text) : null;
    } catch {
      body = text;
    }
    const url = new URL(request.url);
    requests.push({ method: request.method, path: url.pathname.replace(/^.*\/integration/, ''), query: url.searchParams, headers: request.headers, body });
  };

  /** null when the request may go on, else the refusal. */
  const precondition = (request: Request, version: number | null, required: boolean) => {
    const ifMatch = request.headers.get('If-Match');
    if (!ifMatch) return required ? problem(428, 'Precondition Required', ErrorCodes.Platform.Precondition.Required) : null;
    return ifMatch === `"${version}"` ? null : problem(412, 'Precondition Failed', ErrorCodes.Platform.Precondition.Failed);
  };
  const idempotent = (request: Request) => (request.headers.get('Idempotency-Key') ? null : problem(400, 'Bad Request', ErrorCodes.Platform.Idempotency.KeyRequired));
  const page = <T,>(items: T[]) => HttpResponse.json({ items, nextCursor: null, totalCount: items.length });
  const connection = (id: string) => state.connections.find((c) => c.id === id);
  const partner = (id: string) => state.partners.find((p) => p.id === id);

  const handlers: HttpHandler[] = [
    http.all(`${base}/*`, async ({ request }) => {
      await record(request);
      return undefined;
    }),
    http.get(`${base}/overview`, () => HttpResponse.json(overviewOf(state))),
    http.get(`${base}/connectors`, () => HttpResponse.json([mockConnector])),
    http.get(`${base}/callers`, () => HttpResponse.json(state.callers)),
    http.get(`${base}/connections`, () => HttpResponse.json(state.connections)),
    http.get(`${base}/connections/:id`, ({ params }) => {
      const c = connection(String(params.id));
      return c ? HttpResponse.json(c, { headers: { ETag: `"${c.version}"` } }) : problem(404, 'Not found');
    }),
    http.put(`${base}/connections/:id/settings`, async ({ request, params }) => {
      const c = connection(String(params.id));
      if (!c) return problem(404, 'Not found');
      const refused = precondition(request, c.version, true);
      if (refused) return refused;
      const body = (await request.json()) as { name: string; logLevel: ConnectionDto['logLevel']; settings: Record<string, unknown> };
      Object.assign(c, { name: body.name, logLevel: body.logLevel, settings: body.settings, version: c.version + 1 });
      return HttpResponse.json(c);
    }),
    http.put(`${base}/connections/:id/policies/:operationId`, async ({ request, params }) => {
      const c = connection(String(params.id));
      if (!c) return problem(404, 'Not found');
      const refused = precondition(request, c.version, true);
      if (refused) return refused;
      const body = (await request.json()) as Record<string, unknown>;
      c.policies = c.policies.map((p) => (p.operationId === params.operationId ? { ...p, ...body, isDefault: false } : p));
      c.version += 1;
      return HttpResponse.json(c);
    }),
    http.put(`${base}/connections/:id/secrets/:name`, ({ request, params }) => {
      const c = connection(String(params.id));
      if (!c) return problem(404, 'Not found');
      const refused = precondition(request, c.version, true);
      if (refused) return refused;
      c.secrets = [...c.secrets.filter((s) => s.name !== params.name), { name: String(params.name), isSet: true, updatedAtUtc: NOW }];
      c.version += 1;
      return new HttpResponse(null, { status: 204 });
    }),
    ...(['enable', 'disable'] as const).map((action) =>
      http.post(`${base}/connections/:id/${action}`, ({ request, params }) => {
        const c = connection(String(params.id));
        if (!c) return problem(404, 'Not found');
        const refused = idempotent(request) ?? precondition(request, c.version, true);
        if (refused) return refused;
        c.enabled = action === 'enable';
        c.actions = connectionActions(c.enabled);
        c.version += 1;
        return new HttpResponse(null, { status: 204 });
      }),
    ),
    http.post(`${base}/connections/:id/test`, ({ request, params }) => {
      const refused = idempotent(request);
      if (refused) return refused;
      const open = state.circuitOpen.includes(String(params.id));
      return HttpResponse.json({
        outcome: open ? 'Unavailable' : 'Success',
        detail: open ? 'The vendor answered 503.' : null,
        durationMs: 85,
        callId: 'call-test',
        errorId: open ? 'ERR-TEST' : null,
      });
    }),
    http.get(`${base}/bindings`, () => HttpResponse.json(state.bindings)),
    http.put(`${base}/bindings/:capabilityId`, async ({ request, params }) => {
      const b = state.bindings.find((x) => x.capabilityId === params.capabilityId);
      if (!b) return problem(404, 'Not found');
      const refused = precondition(request, b.version, false);
      if (refused) return refused;
      const body = (await request.json()) as { connectionId: string; enabled: boolean };
      Object.assign(b, { connectionId: body.connectionId, enabled: body.enabled, version: (b.version ?? 0) + 1 });
      return HttpResponse.json(b);
    }),
    http.get(`${base}/calls`, ({ request }) => {
      const q = new URL(request.url).searchParams;
      const keep = (c: CallDto) =>
        (!q.get('connectionId') || c.connectionId === q.get('connectionId')) &&
        (!q.get('outcome') || c.outcome === q.get('outcome')) &&
        (!q.get('direction') || c.direction === q.get('direction')) &&
        (!q.get('correlationId') || c.correlationId === q.get('correlationId'));
      return page(state.calls.filter(keep));
    }),
    http.get(`${base}/calls/:callId`, ({ params }) => {
      const call = state.calls.find((c) => c.callId === params.callId);
      if (!call) return problem(404, 'Not found');
      return HttpResponse.json({
        call,
        payloadsVisible: state.payloadsVisible,
        requestPayload: state.payloadsVisible ? '{"taxNumber":"3001*******0003"}' : null,
        responsePayload: state.payloadsVisible ? '{"status":"verified"}' : null,
      });
    }),
    http.get(`${base}/async-requests`, ({ request }) => {
      const s = new URL(request.url).searchParams.get('state');
      return page(state.requests.filter((r) => !s || r.state === s));
    }),
    http.get(`${base}/async-requests/:id`, ({ params }) => {
      const r = state.requests.find((x) => x.requestId === params.id);
      if (!r) return problem(404, 'Not found');
      return HttpResponse.json({
        request: r,
        payloadsVisible: state.payloadsVisible,
        payload: state.payloadsVisible ? '{"name":"Sara"}' : null,
        result: null,
        attemptCalls: state.calls.filter((c) => c.requestId === r.requestId),
      });
    }),
    ...(['replay', 'cancel'] as const).map((action) =>
      http.post(`${base}/async-requests/:id/${action}`, ({ request, params }) => {
        const refused = idempotent(request);
        if (refused) return refused;
        const r = state.requests.find((x) => x.requestId === params.id);
        if (!r) return problem(404, 'Not found');
        if (!r.actions.includes(action)) return problem(409, `Cannot ${action} this request.`, ErrorCodes.Integration.AsyncRequest.State.Wrong);
        Object.assign(r, action === 'replay' ? { state: 'Pending', actions: [], completedAtUtc: null } : { state: 'Cancelled', actions: ['replay'], completedAtUtc: NOW });
        return HttpResponse.json({ id: r.requestId, state: r.state });
      }),
    ),
    http.get(`${base}/inbound`, ({ request }) => {
      const s = new URL(request.url).searchParams.get('state');
      return page(state.inbound.filter((m) => !s || m.state === s));
    }),
    http.get(`${base}/inbound/:id`, ({ params }) => {
      const m = state.inbound.find((x) => x.receiptId === params.id);
      if (!m) return problem(404, 'Not found');
      return HttpResponse.json({ message: m, payloadsVisible: state.payloadsVisible, body: state.payloadsVisible ? '{"taxNumber":"3009*******0003"}' : null });
    }),
    http.post(`${base}/inbound/:id/replay`, ({ request, params }) => {
      const refused = idempotent(request);
      if (refused) return refused;
      const m = state.inbound.find((x) => x.receiptId === params.id);
      if (!m) return problem(404, 'Not found');
      Object.assign(m, { state: 'Received', actions: [] });
      return HttpResponse.json({ id: m.receiptId, state: m.state });
    }),
    http.get(`${base}/partners`, () => HttpResponse.json(state.partners)),
    http.get(`${base}/partners/:id`, ({ params }) => {
      const p = partner(String(params.id));
      return p ? HttpResponse.json(p) : problem(404, 'Not found');
    }),
    http.put(`${base}/partners/:id`, async ({ request, params }) => {
      const body = (await request.json()) as Omit<PartnerDto, 'id'>;
      const existing = partner(String(params.id));
      if (existing) {
        const refused = precondition(request, existing.version, false);
        if (refused) return refused;
        Object.assign(existing, { ...body, connectorId: existing.connectorId, version: existing.version + 1 });
        return HttpResponse.json(existing);
      }
      const created = seedPartner({ ...body, id: String(params.id), keys: [], version: 1 });
      state.partners.push(created);
      return HttpResponse.json(created, { status: 201 });
    }),
    ...(['enable', 'disable'] as const).map((action) =>
      http.post(`${base}/partners/:id/${action}`, ({ request, params }) => {
        const p = partner(String(params.id));
        if (!p) return problem(404, 'Not found');
        const refused = idempotent(request) ?? precondition(request, p.version, true);
        if (refused) return refused;
        p.enabled = action === 'enable';
        p.actions = ['edit', p.enabled ? 'disable' : 'enable', 'createKey'];
        p.version += 1;
        return new HttpResponse(null, { status: 204 });
      }),
    ),
    http.post(`${base}/partners/:id/keys`, async ({ request, params }) => {
      const p = partner(String(params.id));
      if (!p) return problem(404, 'Not found');
      const body = (await request.json().catch(() => null)) as { expiresAtUtc: string | null } | null;
      const keyId = `key-${p.keys.length + 1}`;
      p.keys.push({ keyId, createdAtUtc: NOW, expiresAtUtc: body?.expiresAtUtc ?? null, revokedAtUtc: null, active: true, actions: ['revoke'] });
      return HttpResponse.json({ keyId, partnerId: p.id, secret: 'whsec_mock_ONLY_SHOWN_ONCE', createdAtUtc: NOW, expiresAtUtc: body?.expiresAtUtc ?? null }, { status: 201 });
    }),
    http.post(`${base}/partners/:id/keys/:keyId/revoke`, ({ request, params }) => {
      const refused = idempotent(request);
      if (refused) return refused;
      const key = partner(String(params.id))?.keys.find((k) => k.keyId === params.keyId);
      if (!key) return problem(404, 'Not found');
      Object.assign(key, { revokedAtUtc: NOW, active: false, actions: [] });
      return new HttpResponse(null, { status: 204 });
    }),
  ];

  return { state, handlers, requests };
}
