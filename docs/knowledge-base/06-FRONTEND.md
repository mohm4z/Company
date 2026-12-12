# 06. Frontend (React)

How the React application is written. The references are **Sales → Customers**
(`frontend/src/modules/sales/features/customers`) and **Inventory → Warehouses**. Binding articles: Constitution
Articles 6.4, 6.7, 7.3, 8. Most rules here are enforced by ESLint (`eslint.config.js`), stylelint
(`stylelint.config.js`) and TypeScript strict mode: run `npm run lint` and `npm run typecheck`.

This file replaces the `FRONTEND-STRUCTURE.md`, `FRONTEND.md` and `DECISIONS.md` that older comments mention (those
files do not exist). The "Differences" list in [`frontend/README.md`](../../frontend/README.md) records the decisions
taken so far; they are part of these rules.

---

## 1. Stack (fixed)

React 19, TypeScript (strict, `noUncheckedIndexedAccess`, `verbatimModuleSyntax`), Vite, React Router (data router,
lazy routes), TanStack Query, orval (generated clients), react-hook-form + Zod, i18next (Arabic default, RTL, plus
English), SCSS Modules, SignalR (realtime only), Vitest + Testing Library + MSW, plop generators.

**Not allowed:** Redux or any global store (server state lives in React Query, UI state in components), axios or a
second HTTP client, CSS-in-JS, Tailwind, a component library, `moment`, direct `fetch` in features.

## 2. Folder structure

```
frontend/src/
├── app/                 wiring only: providers, router, layout, auth pages, error pages. No business logic.
│   ├── auth/            LoginPage, AuthCallbackPage, LoggedOutPage, NoAccessPage, authApi.ts (the /bff/auth contract)
│   ├── errors/          AppErrorBoundary, ForbiddenPage, NotFoundPage, StatusPage, DevCrashPage
│   ├── layout/          AppShell, Sidebar, Topbar, UserControls, HomePage
│   ├── providers/       AppProviders (I18n > Theme > Query > Auth > Realtime), AuthProvider, RealtimeProvider, ...
│   ├── router/          router.tsx, guards/RequireAuth, guards/RequirePermission
│   └── modules.ts       the list of mounted modules (sidebar order)
├── modules/<module>/    one business area (kebab-case name = URL prefix = i18n namespace)
│   ├── index.ts         export const <camel>Module = { name, routes, nav, navSection?, permissions } satisfies AppModule
│   ├── routes.tsx       lazy routes with handle: { permission }
│   ├── nav.ts           sidebar items with permission
│   ├── permissions.ts   permission codes (same strings as the backend)
│   ├── shared/api/      queryKeys.ts, realtimeTopics.ts (module-wide)
│   ├── shared/components/, shared/lib/   shared by features of THIS module only
│   └── features/<feature>/              one vertical slice (see §3)
├── shared/              business-agnostic code used by every module
│   ├── api/             httpClient.ts (the only HTTP client), problemDetails.ts, idempotency.ts, queryClient.ts,
│   │                    generated/<service>/ (orval output, never edited)
│   ├── auth/            permissions.tsx (<Can>, usePermissions), tokenStorage.ts (the only token/storage access)
│   ├── config/env.ts    the only reader of import.meta.env (validated with Zod)
│   ├── errors/          clientErrors.ts (browser error reporter)
│   ├── hooks/           useDebounce, useDisclosure, useMediaQuery
│   ├── i18n/            config.ts, locales/{ar,en}/<namespace>.json
│   ├── lib/             cx, format (Intl), safeRedirect, searchParams
│   ├── realtime/        RealtimeClient, useRealtimeTopic
│   ├── styles/          _tokens, _breakpoints, _mixins, _typography, global.scss, index.scss
│   ├── types/module.ts  AppModule, NavItem, ModuleRoute contracts
│   └── ui/              the UI kit: primitives/, data/, form/, feedback/ (import from '@shared/ui')
└── test/                setup.ts, render.tsx, msw/, fixtures/, realtime/
```

Path aliases: `@app/*`, `@modules/*`, `@shared/*`, `@test/*`.

## 3. A feature slice

```
modules/sales/features/customers/
├── index.ts                     export { CustomersPage } from './CustomersPage';   (the ONLY public entry)
├── CustomersPage.tsx            page: state, queries, mutations, dialogs; maps server errors to fields
├── CustomersPage.module.scss
├── schema.ts                    customerFormSchema (Zod), CustomerFormValues, emptyCustomerForm
├── api/                         React Query hooks: the ONLY place that calls generated clients at runtime
│   ├── useCustomersQuery.ts
│   └── useCustomerMutations.ts  useCreateCustomerMutation, useUpdateCustomerMutation, useDeleteCustomerMutation
├── components/                  presentational: props in, events out, NO API calls
│   ├── CustomerFormDialog.tsx (+ .module.scss)
│   └── CustomersTable.tsx (+ .module.scss)
└── customers.test.tsx           Vitest + MSW test of the whole screen
```

Create slices with the generators, never by hand:

```bash
npm run generate:module -- <module>                         # registers it in src/app/modules.ts, adds i18n files
npm run generate:feature -- <module> <feature> page         # page + test + lazy route
npm run generate:feature -- <module> <feature> action       # a button feature (add its test yourself)
```

The module generator does not create `shared/api/realtimeTopics.ts`; add it when the module has realtime topics.

## 4. Import boundaries (ESLint `boundaries`, default: disallow)

| From | May import |
|---|---|
| `app/` | `app/`, `shared/`, a module **only through its `index.ts`** |
| `shared/` | `shared/`, `shared/api/generated/` |
| module root files | the same module (root, its own `shared/`), its own features **through their `index.ts`**, `shared/` |
| `modules/<m>/shared/` | the same module's `shared/`, `shared/` (not generated: re-declare the types) |
| `features/<f>/` | its own files and `api/`, other features of the same module **through `index.ts`**, the module root and `shared/`, `shared/`, generated **types only** (`import type`) |
| `features/<f>/api/` | its feature, the module root and `shared/`, `shared/`, generated clients (runtime) |
| `test/`, `*.test.*` | anything |

Never:

- a module imports another module or `app/`;
- `shared/` imports a module;
- a component imports another component's `.module.scss` (only `./<Own>.module.scss`);
- code outside `shared/auth/tokenStorage.ts` touches `localStorage` or the token;
- code outside `shared/config/env.ts` (and the few allowed bootstrap files) reads `import.meta`;
- anything edits `src/shared/api/generated/` (regenerate it instead).

## 5. Calling the backend

1. After an API change, regenerate **only that service's client**, with Web.Bff and the service running:

   ```bash
   npm run generate:api -- --project sales      # orval --config orval.config.ts --project sales (Orval 8)
   ```

   The project names are the keys of `orval.config.ts`: `sales`, `inventory`, `identity`, `authz`, `audit`, `jobs`,
   `integration`. `npm run generate:api` without `--project` regenerates every client and needs every source running:
   Web.Bff plus Sales.Api, Inventory.Api, Identity.Api, AuthZ.Api, Audit.Api, Integration.Api and Sales.Worker (the
   `jobs` document is read from `/api/jobs/sales/openapi/v1.json`). A new service is first added to `orval.config.ts`
   (`service('<name>', ...)`, mutator `httpRequest`). The generated files are committed.
   The one call written by hand is `modules/jobs/shared/api/jobsOverview.ts` (`GET /api/jobs/overview`): Web.Bff
   publishes no OpenAPI document ([BACKGROUND-JOBS-PLAN.md](../plans/BACKGROUND-JOBS-PLAN.md) §14, phase J6). It is an
   approved exception; do not copy it for a service endpoint.
2. Features wrap the **plain generated functions** (`listCustomers`, `createCustomer`) in their own hooks in `api/`. The
   React Query hooks orval also emits are not used.
3. Query keys come from the module's key factory, never written inline:

   ```ts
   export const salesKeys = {
     all: ['sales'] as const,
     customers: {
       all: () => [...salesKeys.all, 'customers'] as const,
       lists: () => [...salesKeys.customers.all(), 'list'] as const,
       list: (filters: object) => [...salesKeys.customers.lists(), filters] as const,
       details: () => [...salesKeys.customers.all(), 'detail'] as const,
       detail: (id: string) => [...salesKeys.customers.details(), id] as const,
     },
   };
   ```

4. Query hook:

   ```ts
   export function useWarehousesQuery(params: ListWarehousesParams) {
     const { staleTime } = useRealtimeTopic(inventoryRealtimeTopics.warehouses, [inventoryKeys.warehouses.all()]);
     return useQuery({
       queryKey: inventoryKeys.warehouses.list(params),
       queryFn: ({ signal }) => listWarehouses(params, { signal }),   // always pass the abort signal
       placeholderData: keepPreviousData,                              // lists keep the old page while loading
       staleTime,
     });
   }
   ```

5. Mutation hook (a create sends an idempotency key; the one exception is a create that returns a one-time secret,
   `useCreatePartnerKeyMutation`, which sends none on purpose:
   [Constitution 7.3](00-CONSTITUTION.md#article-7-data-changes-are-safe-and-traceable)):

   ```ts
   export function useCreateCustomerMutation() {
     const queryClient = useQueryClient();
     const keys = useIdempotencyKeys();
     return useMutation({
       mutationFn: (request: CustomerRequest) => createCustomer(request, { headers: keys.headersFor(request) }),
       onSuccess: () => {
         keys.reset();
         return queryClient.invalidateQueries({ queryKey: salesKeys.customers.lists() });
       },
     });
   }
   ```

   - Update invalidates `lists()` and `detail(id)`; on `isConcurrencyConflict(error)` it invalidates `all()`.
   - Delete invalidates `lists()`.
   - Operator actions that require a key use `idempotentActionOptions(keys)` (retries a `409 SYS-PLT-0004`
     honouring `Retry-After`), see `modules/jobs/features/service-jobs/api/useDefinitionActions.ts`.
6. Hook names: `use<Things>Query`, `use<Thing>Query`, `use<Verb><Thing>Mutation`. Files: `use<Things>Query.ts`,
   `use<Thing>Mutations.ts`.
7. Defaults (`shared/api/queryClient.ts`): `staleTime` 30 s, no refetch on focus, queries never retry a 4xx, mutations
   never retry. Do not override them per feature without a reason in a comment.
8. `httpClient.ts` already adds the `/api` prefix, the W3C `traceparent`, the bearer token (with single-flight silent
   refresh), JSON headers, and turns errors into `ApiError` / `NetworkError`. Never re-implement any of it.

## 6. Realtime

Screens refresh themselves when data changes elsewhere. No data travels over the hub; it only says "refetch".

- Topic names live in `modules/<m>/shared/api/realtimeTopics.ts`, with the **same strings** as the backend
  `<Svc>RealtimeTopics` (`'sales.customers'`, `'inventory.warehouses'`).
- Use `useRealtimeTopic(topic, [keysToInvalidate])` inside the query hook and pass its `staleTime` to `useQuery`.
- `forbidden` / `unknown` answers are not errors.
- The hub address comes from the environment variable `VITE_REALTIME_HUB_URL` (default `/hubs/notification`), which
  `shared/config/env.ts` exposes as `env.realtimeHubUrl`; `shared/realtime/connection.ts` builds the connection with
  `.withUrl(env.realtimeHubUrl, ...)`. It is a path on the SPA's own origin. Locally Vite
  proxies `/hubs` to Web.Bff, which forwards it to Notification; in Kubernetes the ingress sends `/hubs` straight to
  Notification ([Constitution 3.3](00-CONSTITUTION.md#article-3-how-services-talk)). The SignalR client passes the
  access token as the `access_token` query parameter, the only place a token goes into a URL; never do that anywhere
  else.

## 7. Forms

1. Schema in `schema.ts`: `<entity>FormSchema` (Zod), `<Entity>FormValues`, `empty<Entity>Form`. **The same rules as the
   backend aggregate** (lengths, required fields, patterns), and the messages are i18n keys of the module
   (`'customers.validation.nameRequired'`).
2. The dialog (`<Entity>FormDialog`) is presentational:
   - props: `open`, `title`, `initialValues?`, `isPending`, `fieldErrors?`, `formError?`, `onSubmit`, `onClose`;
   - `useForm({ resolver: zodResolver(schema), defaultValues })`, `reset` when it opens;
   - server `fieldErrors` are pushed into the form with `setError(field, { type: 'server', message })`;
   - fields use `<FormField>` / `<FormSelect>` from `@shared/ui`, inside `<FormProvider>` and `<form id noValidate>`;
     the submit button lives in the `<Dialog>` footer with `form={formId}`.
3. The page maps the server answer: `fieldErrorsFor(error, knownFieldErrors)` turns Problem Details `errors` (PascalCase)
   into camelCase form fields and replaces known codes (from `codes` and `details`) with i18n keys
   (`{ [ErrorCodes.Sales.Customer.TaxNumber.Invalid]: ['taxNumber', '…'] }`; plan phase E6 replaces these maps with the
   generated `errors` messages). Every code comes from the generated `ErrorCodes`, re-exported by
   `@shared/api/problemDetails` (a feature may not import generated runtime code), never a typed string. If no field
   error applies, the dialog shows `<ErrorAlert>` as `formError`.
4. Update forms send back the `version` they loaded. A `409 SYS-PLT-0002` (`isConcurrencyConflict`) is shown with the common conflict
   message and the data is reloaded. The Integrations module follows its API's other contract
   ([02 §8](02-BACKEND.md#8-concurrency-idempotency-consistency)): it sends the loaded version as `If-Match`
   (`ifMatch(version)` in `modules/integrations/shared/lib/requests.ts`), and `isStale` treats a `412` and a
   `409 SYS-PLT-0002` alike; `ActionError` shows "changed by someone else" with a **Reload** button
   (`connection.test.tsx`: "says the connection was changed by someone else on 412 and reloads it"). With either
   contract: show the conflict, reload the current record, and let the person repeat the change on its current
   version. Never resend automatically with the new version: that is the silent overwrite the check exists to stop.
5. Create forms keep their idempotency key while the form is unchanged (`useIdempotencyKeys`), and keep it after a
   lost answer (network error, `5xx`), so pressing Save again after a timeout normally gets the first request's answer
   back instead of creating a second record. It is not an absolute guarantee: on the default server path a crash
   between the business commit and the stored answer lets the retry run again
   ([02 §8](02-BACKEND.md#8-concurrency-idempotency-consistency)); where a duplicate must be impossible, the backend
   uses the atomic variant or a uniqueness rule. A changed form or a success starts a new key.

## 8. UI and errors

- Use the kit from `@shared/ui`: `Button`, `Dialog`, `Input`, `Textarea`, `Select`, `Badge`, `Spinner`, `DataTable`,
  `Pagination`, `EmptyState`, `Skeleton`, `Field`, `FormField`, `FormSelect`, `Alert`, `ConfirmDialog`, `ErrorAlert`,
  `ErrorReference`, `LoadError`. A new generic component goes into `shared/ui/<group>/<Name>/{Name.tsx,
  Name.module.scss, index.ts}` and is exported from `shared/ui/index.ts`.
- Tables: `DataTable<TRow>` with `columns: Column<TRow>[]` (`key`, `header`, `cell`, `align: 'start' | 'end'`); row
  actions wrapped in `<Can>`; buttons have an `aria-label` that names the row.
- Read failures: `<LoadError error title onRetry>`. Action failures: `<ErrorAlert error title>`. Deletes:
  `<ConfirmDialog tone="danger">`.
- A `5xx` always shows its **reference number** (`<ErrorReference>`: the server's `errorId`, else the trace id) with a copy
  button. 4xx answers show their message, no reference.
- Every screen has loading (skeleton), empty, error and forbidden states.
- Accessibility: query-able by role and label (tests use them), visible focus (`focus-ring` mixin), labels on every
  input, `aria-label` on icon buttons.

## 9. Permissions in the UI

- Codes live in `modules/<m>/permissions.ts`, same strings as the backend:

  ```ts
  export const salesPermissions = {
    customers: { view: 'Sales.Customers.View', manage: 'Sales.Customers.Manage' },
  } as const;
  ```

- Routes: `handle: { permission: [view, manage] }` in `routes.tsx`. **A list means ANY of them.** A rule may use `*` for
  one whole segment (`'*.Jobs.View'`).
- Sidebar: the same `permission` on each `nav.ts` item; a module with no visible item disappears.
- In components: `<Can permission={...}>` (requires **all** listed codes, exact codes only) or
  `usePermissions().has(...)` / `allows(...)`.
- These checks only show or hide. The API enforces. A `403` from any call makes the app re-read `/bff/auth/me`.
- Never check a role name.

## 10. i18n and RTL

- Every visible string goes through `t(...)`. No literal text in JSX, in Zod messages or in `aria-label`.
- Files: `shared/i18n/locales/{ar,en}/<namespace>.json`; namespace = module name (kebab-case); `common` for shared text.
  Both languages are added in the same change.
- Keys are nested camelCase by feature: `customers.title`, `customers.fields.name`, `customers.validation.nameRequired`,
  `nav.section`. Interpolation with `{{name}}`.
- Components call `useTranslation('<module>')` and reach shared text with `common:` (`t('common:actions.save')`).
- Arabic is the default (`VITE_DEFAULT_LOCALE=ar`) and RTL. Numbers and dates go through `shared/lib/format.ts` (Intl).
- Values that are always left-to-right (phones, codes, emails, ids) are wrapped in `<bdi dir="ltr">` or get
  `dir="ltr"` on the input.

## 11. Styles

- One `<Component>.module.scss` next to each component; classes in kebab-case (used as camelCase in TSX).
- `@use '@shared/styles' as *;` when you need mixins or breakpoints; colors, spacing, radius, shadows and sizes always
  through CSS variables (`var(--color-text)`, `var(--space-4)`, `var(--radius-md)`).
- **Logical properties only**: `margin-inline-start`, `padding-block`, `inset-inline-end`, `inline-size`,
  `block-size`. stylelint forbids `left`/`right`/`width`/`height` properties, `text-align: left|right`, `float`.
- No hex colors, named colors or `rgb()/hsl()` outside `_tokens.scss`; no `!important`.
- Dark theme comes from the tokens (`:root[data-theme='dark']`); never hard-code a theme color.

## 12. Configuration and security

- Settings only through `env` from `@shared/config/env` (`VITE_*` variables, validated). `.env*` files hold public
  build-time settings only, never secrets.
- The access token lives in memory (`tokenStorage.ts`); a reload gets a new one through the refresh cookie. Never put
  a token, a secret or personal data in `localStorage`, `sessionStorage`, a URL or a log (the SignalR connect of §6 is
  the one exception, handled by the realtime client).
- Redirects after sign-in go through `safeRedirect`.
- Browser errors of signed-in users are reported automatically (`shared/errors/clientErrors.ts`); do not add another
  reporter.

## 13. Tests

- Every page feature ships `<feature-name>.test.tsx` in its root; unit tests are `<file>.test.ts`; component tests
  `<Component>.test.tsx`.
- Render with `renderWithProviders(<Page />, { permissions, route, path })` from `@test/render`; mock HTTP with MSW
  (`server.use(http.get(url, ...))` from `@test/setup`, URLs built from `env.apiBaseUrl`). Unhandled requests fail the
  test.
- Query elements by role and label, as a user would. Tests run in English; add one assertion in Arabic for new screens
  (`i18n.changeLanguage('ar')`).
- Cover at least: list, empty state, client validation, create, edit, delete, server field errors (400/409/422), a 5xx
  with its reference number, actions hidden without the Manage permission, and the idempotency key reused on retry.
- Shared module mocks go in `src/test/msw/<module>/handlers.ts`; factories in `src/test/fixtures/<module>.ts`.

## 14. Checklist for a new screen

1. Backend endpoint exists, documented, protected, client regenerated (`npm run generate:api -- --project <service>`).
2. `npm run generate:feature -- <module> <feature> page`.
3. Permission codes in `permissions.ts`, route `handle.permission`, `nav.ts` item.
4. Query keys in `shared/api/queryKeys.ts`; hooks in `api/`; realtime topic if the data changes elsewhere.
5. `schema.ts` mirrors the backend rules; dialog + table in `components/`.
6. Texts in `ar` and `en`.
7. Test file covering §13.
8. `npm run typecheck && npm run lint && npm test && npm run build`.
