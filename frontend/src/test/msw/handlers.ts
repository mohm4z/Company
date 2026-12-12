import { http, HttpResponse } from 'msw';
import { env } from '@shared/config/env';
import { createIntegrationMock } from './integrations/handlers';

/**
 * API mocks shared by tests (msw/node) and dev mode (msw/browser, VITE_API_MOCKING=true; off by default since
 * Web.Bff serves /bff/auth).
 * Per-module handlers go in msw/<module>/handlers.ts and are spread in here.
 *
 * Auth endpoints mirror the contract documented in app/auth/authApi.ts.
 */
const auth = env.authBaseUrl;

export const devUser = {
  id: '00000000-0000-0000-0000-000000000001',
  name: 'Dev User',
  email: 'dev.user@example.test',
  permissions: [
    'Sales.Customers.View',
    'Sales.Customers.Manage',
    'Inventory.Warehouses.View',
    'Inventory.Warehouses.Manage',
    'Integration.Connections.View',
    'Integration.Connections.Manage',
    'Integration.Secrets.Manage',
    'Integration.Payloads.View',
    'Integration.Messages.Replay',
  ],
};

export const authHandlers = [
  http.post(`${auth}/token`, () => HttpResponse.json({ accessToken: 'dev-access-token', expiresIn: 3600 })),
  http.post(`${auth}/refresh`, () => HttpResponse.json({ accessToken: 'dev-access-token', expiresIn: 3600 })),
  http.get(`${auth}/me`, ({ request }) =>
    request.headers.get('Authorization')
      ? HttpResponse.json(devUser)
      : HttpResponse.json({ title: 'Unauthorized', status: 401 }, { status: 401 }),
  ),
  http.post(`${auth}/logout`, () => new HttpResponse(null, { status: 204 })),
  // Browser error reports (docs/plans/LOGGING-PLAN.md §10): accepted, kept nowhere.
  http.post(env.clientErrorsUrl, () => new HttpResponse(null, { status: 202 })),
];

export const handlers = [
  ...authHandlers,
  // ...salesHandlers,
  // Integration admin screens (docs/plans/INTEGRATION-PLAN.md §13): one in-memory state for dev mode; tests use their own.
  ...createIntegrationMock().handlers,
];
