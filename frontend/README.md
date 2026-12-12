# Company — Frontend

Rules: [`docs/knowledge-base/06-FRONTEND.md`](../docs/knowledge-base/06-FRONTEND.md). Modules: `sales` (customers), `inventory` (warehouses), and the admin console
`authz-admin` (overview, roles, user roles, user permissions, permission catalog), `identity-admin` (users,
sessions), `audit` (audit log, security events) and `jobs` (background jobs: overview, definitions, runs, run details;
docs/plans/BACKGROUND-JOBS-PLAN.md §10). These admin modules set `navSection: 'common:nav.administration'`, so the sidebar
shows them as one **Administration** section.

## Run

```
npm install
npm run dev        # http://localhost:5173
```

The dev server proxies `/api`, `/bff`, `/hubs` (WebSockets) and `/identity/` (anchored, so `/identity-admin/...` pages stay with the SPA) to Web.Bff (`BFF_URL`, default `http://localhost:5016`), and you sign in for real on `/login` (Identity + Web.Bff must run, see the root README). `VITE_API_MOCKING=true` in `.env.development` serves the `/bff/auth` endpoints from MSW instead, to work on the UI without the backend.

| Script | What it does |
|---|---|
| `npm run dev` | Vite dev server |
| `npm run build` | Typecheck + production build to `dist/` |
| `npm test` | Vitest (jsdom + MSW) |
| `npm run lint` | ESLint (incl. folder boundaries) + stylelint |
| `npm run generate:api -- --project <name>` | Orval for one client (`sales`, `inventory`, `identity`, `authz`, `audit`, `jobs`, `integration`): needs Web.Bff and that service (`jobs`: `Sales.Worker`) → `src/shared/api/generated/<name>/`. Use this after an API change |
| `npm run generate:api` | Orval for every client: needs Web.Bff, Sales.Api, Inventory.Api, Identity.Api, AuthZ.Api, Audit.Api, Integration.Api and Sales.Worker running |
| `npm run generate:module -- <name>` | New business module |
| `npm run generate:feature -- <module> <feature> [page\|action]` | New feature slice + route |

## Browser errors (docs/plans/LOGGING-PLAN.md §10)

JavaScript errors of a **signed-in** user (error page, uncaught errors, unhandled rejections, failed chunk loads) are sent to Web.Bff (`POST /bff/client-errors`) by `src/shared/errors/clientErrors.ts` and stored in Elasticsearch as `web-frontend` logs. The error page shows the browser-made reference (`ErrorReference`), found in Kibana with **Error by id** or **Browser errors**. API and network errors, errors before sign-in and errors of browser extensions are not sent.

- Development only: open **`/__dev/crash`** to see the error page with a reference (signed in) or without one (signed out). The route is not in production builds.
- Production builds write **hidden source maps** (`dist/assets/*.js.map`, not referenced by the bundles). Do not deploy them: keep them with the build artifacts of each version, to read a minified stack of the version in `labels.app_version` (package version + git short hash, set in `vite.config.ts`).

## Realtime (docs/plans/CACHING-REALTIME-PLAN.md §7)

Screens refresh themselves when another user (or tab) changes their data. The services send thin "X changed" messages
through the **Notification** hub (`/hubs/notification`, SignalR); the browser only invalidates React Query queries and
refetches through the normal, permission-checked APIs. No data travels over the hub.

- `src/shared/realtime/`: `RealtimeClient` (one connection, ref-counted topic subscriptions), `createHubConnection`
  (WebSockets only, `skipNegotiation`, token from `accessToken()` in `shared/api/httpClient.ts`, the same refresh path
  as every API call), `jitteredBackoff` (1 s → 30 s cap + jitter, forever) and `useRealtimeTopic`.
- `src/app/providers/RealtimeProvider.tsx` (inside `AuthProvider`): connects while signed in, disconnects on sign-out.
  After a reconnect it subscribes every active topic again, then refetches all active queries; `resync` from the server
  does the same.
- Topic names per module: `modules/<m>/shared/api/realtimeTopics.ts` (same strings as `<Service>RealtimeTopics` in the
  backend). Use them in the feature's query hook:

  ```ts
  const { staleTime } = useRealtimeTopic(inventoryRealtimeTopics.warehouses, [inventoryKeys.warehouses.all()]);
  return useQuery({ queryKey: inventoryKeys.warehouses.list(params), queryFn, staleTime });
  ```

  Each `changed` message of the topic invalidates the given keys. `staleTime` is 5 min for data loaded while the
  subscription was confirmed, otherwise the fallback (30 s by default): signed out, disconnected, `forbidden` or
  `unknown` topics simply behave like before. Every other query keeps the 30 s default.
- Wired now: Inventory → Warehouses list (`inventory.warehouses`) and the customer form's warehouse drop-down
  (`sales.warehouses`, subscribed while the customers page is open).
- `forbidden` / `unknown` answers are not errors (a `console.debug` line in development only).
- Dev: Vite proxies `/hubs` (`ws: true`) to Web.Bff, which proxies it to Notification (:5065). Production routes `/hubs`
  at the ingress straight to Notification. `VITE_REALTIME_HUB_URL` overrides the path.
- Tests: `RealtimeClient` and `RealtimeProvider` tests drive a fake connection (`src/test/realtime/fakeConnection.ts`);
  MSW does not proxy WebSockets. Feature tests render without the provider, so their queries just never get realtime.

## Differences from the original structure (decisions, part of docs/knowledge-base/06-FRONTEND.md)

1. `usePermissions` and `<Can>` are in `src/shared/auth/permissions.tsx`, not `app/auth/`. Features need `<Can>`, and §7 forbids modules from importing `app/`. `AuthProvider` fills the permissions context.
2. Route guards: modules can't import `RequirePermission` from `app/`, so a route declares `handle: { permission }` and `app/router/router.tsx` wraps it.
3. Added `src/app/modules.ts` (the list of mounted modules, read by the router and the sidebar) and `src/shared/types/module.ts` (the `AppModule` contract each `modules/<m>/index.ts` exports).
4. Added `app/layout/HomePage.tsx` (`/` redirects to the first menu item the user can open) and `app/errors/StatusPage.tsx` (shared layout for 404/403/error pages).
5. Generated types (`import type`) may be used anywhere in a feature, for example in component props. Runtime imports from `shared/api/generated` are still allowed only in a feature's `/api` folder.
6. Language and theme choices are not persisted. The rule "only tokenStorage touches localStorage" leaves no place to store them. Decide: a cookie, or a second allowed storage file.
7. `src/test/msw/browser.ts` (dev mocks) starts the MSW worker from `main.tsx` only when `VITE_API_MOCKING=true`, and is excluded from production builds.
8. Added `src/shared/errors/` (the browser error reporter): used by `app/` and by `shared/ui` (`errorReference()`), so it cannot live in `app/`.
9. Added `src/shared/realtime/` (the realtime client and `useRealtimeTopic`, business-agnostic) and
   `modules/<m>/shared/api/realtimeTopics.ts`. Features call `useRealtimeTopic` from their `/api` query hooks; the
   context is filled by `app/providers/RealtimeProvider.tsx` (same pattern as the permissions context).
10. Permission rules in `handle.permission` and `nav.ts` may use `*` for one whole segment (`*.Jobs.View` = the View
   permission of any job service), so the Jobs menu entry needs no list of services. `has()`, `hasAll()` and `<Can>`
   still take exact codes only.

## Open items for the backend team

- Web.Bff auth contract: see the comment at the top of `src/app/auth/authApi.ts` (`/bff/auth/login|token|refresh|me|logout`, Identity's `/account/login|change-password`). Silent refresh lives in `shared/api/httpClient.ts` (`setSessionRefresher`, `refreshSession`). Only a refresh answered `401` ends the session; a `503` (Identity or Web.Bff's coordination store unavailable) or a network error fails the call with that error (React Query retries it) and keeps the session; on start-up the "try again" page is shown instead of the sign-in.
- OpenAPI URL per service, routed through YARP (`orval.config.ts`).
- A `403` from any API call refetches `/bff/auth/me` (`onForbidden` in `shared/api/httpClient.ts`, used by
  `AuthProvider`), so the menu and route guards follow a removed role on the user's next action.
