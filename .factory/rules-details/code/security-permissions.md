# Security, authentication and permissions

How users and services prove who they are, how permissions are declared and enforced, and how secrets are handled.
Binding rules: Article 6 below. Design and history: [docs/plans/AUTH-PLAN.md](../../../docs/plans/AUTH-PLAN.md).

---

## Article 6. Security by default

6.1 An endpoint is protected according to **who calls it**. The default, for every endpoint a person reaches through
the gateway (every business API, every platform admin API, every worker's job API), is a valid user token **and** a
permission: `.RequirePermission(...)`. The only other policies are these, each bound to its caller:

| Endpoint kind | Caller | Protection | Where |
|---|---|---|---|
| User-facing API (**the default**) | the SPA through Web.Bff, with the user's token | JWT (`BB.Security`) + `.RequirePermission(...)` | every `*.Api` / `*.Worker` HTTP endpoint |
| Internal gRPC | another of our services | service token with a scope: `.RequireServiceCaller("<svc>.internal")`; no gateway route or ingress reaches the gRPC port | `MapPlatformGrpcService<T>()` |
| Partner webhook or query | a registered partner | `X-Partner-Key` + timestamp window + HMAC signature and a per-partner rate limit, only on `Integration.Gateway`'s own host. Problem Details answers that never carry our internal reason: a failed authentication is a generic `401`; a signed query the partner may not ask is `403`; over the limit `429` with `Retry-After`; webhook input errors `400` / `413`; a query string over 2 KB `414` ([security-permissions.md «Secrets and sensitive data»](#6-secrets-and-sensitive-data) rule 5) | `PartnerWebhookEndpoints`, `PartnerQueryEndpoints` |
| Sign-in and token lifecycle | a browser without a valid token yet | `.AllowAnonymous()` + Web.Bff rate limits, each with its own partition: `/bff/auth/login` per IP, `/bff/auth/token` per sign-in cookie (IP without one), `/bff/auth/refresh` per session (IP without one), password posts per account (IP without one) under a per-IP ceiling ([security-permissions.md «The gateway (Web.Bff)»](#5-the-gateway-webbff)); `/bff/auth/logout` anonymous so an expired session can still sign out; Identity's OpenID Connect endpoints and `/account/*` (password check, lockout) | `Web.Bff/Auth/AuthEndpoints.cs`, `Web.Bff/RateLimiting/AuthRateLimiting.cs`, `Identity.Api/Endpoints/Connect`, `Account` |
| Liveness, readiness, OpenAPI document | Kubernetes, tooling | anonymous; `/health` excluded from the API document; Swagger UI only in Development | `/health`, `/health/ready`, `MapServiceApiDocs` |
| Metrics | Prometheus inside the cluster | answered only to a direct request: any forwarding header gives `404`, so never through the ingress or Web.Bff | `/metrics` (`PlatformMetrics.ScrapePath`) |
| Realtime hub | the SPA | user token (`[Authorize]`), query-string token only under `/hubs` (Article 3.3), permission check per topic subscription | `Notification.Api` |
| The gateway's own endpoints | the SPA | `.RequireAuthorization()`; `/api/jobs/overview` lists only services the user may see | `/bff/auth/me`, `/bff/client-errors`, `/api/jobs/overview` |

A business endpoint MUST use the first row. `.AllowAnonymous()`, a bare `.RequireAuthorization()` or a custom scheme on
a business endpoint is a defect, whatever the reason given; a new kind of caller is the lead's decision (`CLAUDE.md` «No enhancement without the lead's approval»).

*Enforced at startup by:* `app.VerifyEveryEndpointRequiresAPermission()`, called by Sales.Api, Inventory.Api, AuthZ.Api,
Audit.Api, Workflow.Api, Integration.Api and the Sales, Inventory and Integration workers: the host refuses to start
when an HTTP endpoint carries none of `.RequirePermission(...)`, `.AllowAnonymous()` or `.RequireServiceCaller(...)`. It
checks only that one marker is present, not that an `.AllowAnonymous()` is justified (review does). Identity.Api,
Notification.Api, Web.Bff and Integration.Gateway do not call it and rely on review and their own
tests.

6.2 Permissions are codes `<Service>.<Resource>.<Action>` (`Sales.Customers.View`, `Sales.Customers.Manage`), declared
by the service that enforces them, with English **and** Arabic names, and the same strings in the frontend.

6.3 Code MUST NOT check a role name. Code checks permissions only. Users get permissions only through roles.

6.4 The frontend's permission checks only show or hide, and only by permission (`<Can>`, a route's
`handle.permission`). A rule about a record's state or ownership is never composed on the screen: the server sends it
as a flag with the row or the page (`.claude/rules/code-rules.md` «The screen offers exactly what the server accepts»). The API always enforces.

6.5 Fail closed: no token → `401`; no permission, unknown user or cold permission cache → `403`.

6.6 Secrets (passwords, keys, client secrets, connection strings of real environments) MUST NOT be committed,
logged, cached, put in a URL or returned by an API. One exception: an endpoint that **issues** a new secret returns it
once, in its creation answer, and never again (today only `CreatePartnerKey`: `Cache-Control: no-store`, no
idempotency filter, no key sent by the frontend; Article 7.3). No API returns an existing secret, and none lets a
secret be read back after it was set. Development throwaway values live only in `appsettings.Development.json`
and `docker-compose*.yml` (Project values: Accepted risks).

6.7 The access token lives in memory in the browser, never in `localStorage`; the refresh token lives only in an
HttpOnly cookie set by `Web.Bff`.

---
## 1. Model in one paragraph

Users sign in to **our own** Identity service (OpenIddict, authorization code + PKCE through `Web.Bff`). Every API
call carries our own short-lived JWT access token (audience `company-api`); the refresh token lives only in an HttpOnly
cookie held by `Web.Bff`. Each service declares its **permissions**; admins build **roles** from them in the
Authorization service and give roles to users. Authorization publishes every user's **effective permissions** to a
compacted Kafka topic, and every service (and `Web.Bff`) keeps them in memory and checks them on each endpoint. A
change applies in about a second, without a new sign-in. Service-to-service gRPC calls use **service tokens**
(machine clients with scopes), never a user token.

## 2. Authentication in a service

```csharp
builder.Services.AddPlatformAuthentication(builder.Configuration);   // BB.Security: JWT against Identity's JWKS
...
app.UsePlatformAuthentication();
```

- Settings section `Authentication` (`Authority` = Identity issuer, audience `company-api`, `ServiceAudience` for gRPC).
- The fallback policy is "authenticated": an endpoint without a token answers `401` unless it is
  `.AllowAnonymous()`.
- Which protection an endpoint gets depends on its caller. The full table is
  [rule 6.1](#article-6-security-by-default); in short:

  | Caller | Endpoints | Protection |
  |---|---|---|
  | A person, through Web.Bff (**default**) | every business API, platform admin API, worker job API | user JWT + `.RequirePermission(...)` |
  | Another of our services | gRPC on port 8081 | service token + `.RequireServiceCaller("<scope>")` («Service-to-service security (gRPC)») |
  | A partner | `Integration.Gateway` webhooks and queries | partner key + timestamp + HMAC signature, per-partner rate limit («Secrets and sensitive data» rule 5) |
  | A browser signing in | `/bff/auth/login`, `token`, `refresh`, `logout`; Identity `/connect/*`, `/account/*` | anonymous; rate-limited in Web.Bff per sign-in, session or account, with an IP fallback («The gateway (Web.Bff)»); password + lockout at Identity |
  | Kubernetes, tooling | `/health`, `/health/ready`, the OpenAPI document (Swagger UI only in Development) | anonymous |
  | Prometheus | `/metrics` | anonymous but answered only to direct requests; a forwarded request gets `404` |
  | The SPA's realtime connection | `/hubs/notification` | user JWT, from the `access_token` query parameter only under `/hubs`; permission per topic |

  A business endpoint never uses any row but the first. `.AllowAnonymous()` on a business endpoint is a defect even if
  the data looks harmless.
- `app.VerifyEveryEndpointRequiresAPermission()` (Platform.Authorization.Client) runs after all endpoints are mapped and
  stops the start when an HTTP endpoint has none of `.RequirePermission(...)`, `.AllowAnonymous()`,
  `.RequireServiceCaller(...)`. It proves a decision was written on each endpoint, not that the decision is right.
  Hosts that call it: Sales.Api, Inventory.Api, AuthZ.Api, Audit.Api, Workflow.Api, Integration.Api and the Sales,
  Inventory, Integration workers. Identity.Api, Notification.Api, Web.Bff and Integration.Gateway do not
 .
- The current user comes from the `ICurrentUser` port (`BB.Application.Security`), never from `HttpContext` in
  Application code. Use `currentUser.UserId` (the internal `sub`), never a name or e-mail as an identifier.

## 3. Permissions

### 3.1 Naming

`<Service>.<Resource>.<Action>`, PascalCase segments, resource in the plural:

| Action | Meaning |
|---|---|
| `View` | list and open |
| `Manage` | create, change, delete (and therefore also read) |
| a specific verb | an action that must be granted separately: `Integration.Secrets.Manage`, `Integration.Payloads.View`, `Integration.Messages.Replay`, `Identity.Sessions.Manage` |

Examples: `Sales.Customers.View`, `Sales.Customers.Manage`, `Sales.Jobs.View`, `Sales.Jobs.Manage`,
`Authorization.Roles.Manage`, `Audit.Records.View`.

Start with `View` + `Manage` per resource. Add a separate permission only for something a role should be able to do
without the rest (seeing secrets or payloads, replaying, operator actions).

### 3.2 Declaring them

1. Constants in `<Svc>.Application/Permissions/<Svc>Permissions.cs`:

   ```csharp
   public static class SalesPermissions
   {
       public const string Service = "Sales";
       public const string CustomersView = "Sales.Customers.View";
       public const string CustomersManage = "Sales.Customers.Manage";
   }
   ```

2. The manifest in `<Svc>.Api/Permissions/<Svc>PermissionManifest.cs`, with **English and Arabic** names and
   descriptions:

   ```csharp
   public static void Declare(PermissionsRegistry registry) => registry
       .ForService(SalesPermissions.Service)
       .Add(SalesPermissions.CustomersView, "View customers", "عرض العملاء",
            "List and open customers.", "عرض قائمة العملاء وفتح بياناتهم.");
   ```

3. Registered once: `builder.Services.AddPlatformAuthorization(builder.Configuration, SalesPermissionManifest.Declare)`.
   The manifest is published to `authz.permission-manifests.v1` at every start; Authorization updates the catalog.
4. **Only the API host publishes the manifest.** A worker of the same service enforces the same constants but declares
   nothing (the manifest is keyed by service name; a second publisher would overwrite it).
5. Removing a permission from a manifest marks it **deprecated** in the catalog; it is not deleted. Never reuse a code
   for a different meaning.

### 3.3 Enforcing them

```csharp
group.MapGet("/", ListCustomers)
    .RequirePermission(SalesPermissions.CustomersView, SalesPermissions.CustomersManage);   // several = ANY
group.MapPost("/", CreateCustomer)
    .RequirePermission(SalesPermissions.CustomersManage);
...
app.MapPlatformReadiness();                     // ready only after the permission snapshot is loaded
app.VerifyEveryEndpointRequiresAPermission();   // the service refuses to start with an unprotected endpoint
```

- Reads accept `View` **or** `Manage`; changes require `Manage` (or the specific permission).
- `RequirePermission` is the **last** call on every endpoint builder.
- Fail closed: unknown user, missing permission or cache still loading → `403`.
- Never check a role name anywhere. Never write `if (user.IsAdmin)`.
- Row-level rules ("only my own records") are business rules in the use case, using `ICurrentUser`, on top of the
  endpoint permission.
- Jobs management endpoints of a worker use `<Svc>.Jobs.View` / `<Svc>.Jobs.Manage`.

### 3.4 Roles and administrators

- Users get permissions **only through roles** (no direct grant).
- System roles: **Platform Administrator** (admin console permissions) and **Super Administrator** (every active
  permission of the catalog, kept in step automatically; held by the seeded administrator). Both are explicit lists,
  not wildcards, and cannot be deleted.
- A new service's permissions reach the Super Administrator automatically; other roles are edited by admins.

### 3.5 In the frontend

Same strings in `modules/<m>/permissions.ts`; route `handle.permission`, `nav.ts`, `<Can>`. These only show or hide, by
permission (rule 6.4); the API decides. See [frontend.md «Permissions in the UI»](frontend.md#9-permissions-in-the-ui).

## 4. Service-to-service security (gRPC)

- Each deployable that calls another service has a **machine client** in Identity (`Identity:MachineClients`, two
  secrets during rotation) and gets tokens with `ServiceClient:ClientId` / `ClientSecret` (cached, renewed at 80 %).
- The served side declares a scope and requires it: `MapPlatformGrpcService<T>().RequireServiceCaller("sales.internal")`.
  A user token is refused.
- Scopes are `<svc>.internal` for a service's internal API and capability scopes such as `integration.invoke`.
- Who may call which Integration capability is configuration (`Integration:Callers:<client_id>:Capabilities`).

## 5. The gateway (`Web.Bff`)

- Every `/api/*` route requires a valid access token (`AuthorizationPolicy: default`); the service checks it again.
- Sign-in endpoints `/bff/auth/login|token|refresh|me|logout`; refresh is single-flight per session; the refresh cookie
  is HttpOnly + Secure + `SameSite=Strict`.
- Rate limits (`RateLimiting/AuthRateLimiting.cs`): fixed windows, counted in the Coordination Redis so a limit holds
  across pods, over the limit `429` Problem Details with `Retry-After`. A whole office behind one NAT shares one IP, so
  each sign-in bucket is keyed by what the request carries and falls back to the client IP only when it carries
  nothing. Defaults below; each comes from `RateLimiting:<Name>`:

  | Policy | Requests | Partition | Without that key | Default |
  |---|---|---|---|---|
  | `sign-in` | password posts (`/identity/account/*`, gateway route) | the account (`userName` of the body) | client IP | 10 / min (`SignIn`) |
  | `sign-in-ip` (global limiter) | password posts | client IP, whatever the account: the credential-stuffing ceiling | — | 300 / min (`SignInPerIp`) |
  | `sign-in-flow` | `GET /bff/auth/login`, `POST /bff/auth/token` | the `company.signin` cookie of that sign-in (the code exchange carries it) | client IP; `/login` starts a sign-in, so it normally has none | 30 / min (`SignInFlow`); 600 / min per IP (`SignInFlowPerIp`) |
  | `refresh` | `POST /bff/auth/refresh` | the session (the refresh token in the `company.refresh` cookie) | client IP | 30 / min (`Refresh`) |
  | `client-errors` | `/bff/client-errors` | the signed-in user | — | 30 / min (`ClientErrors`) |

  The client IP is only right behind a configured trusted proxy (the `ForwardedHeaders` section); outside Development
  Web.Bff refuses to start without one, or every user would share one bucket.
- Several pods share state in `Redis:Coordination`; Data Protection keys live in Redis. No sticky sessions.
- No business logic and no business data in the gateway.
- `/hubs/*` is proxied by Web.Bff only in local development (Vite → Web.Bff → Notification); in Kubernetes the ingress
  sends `/hubs` straight to Notification (rule 3.3).

## 6. Secrets and sensitive data

| Kind | Where it lives | Never |
|---|---|---|
| Real passwords, client secrets, signing keys, connection strings, encryption master keys | Kubernetes Secrets → environment variables | in git, in `appsettings.json`, in logs, in images |
| Development throwaway values (Project values: Accepted risks) | `appsettings.Development.json`, `docker-compose*.yml` | used outside Development |
| Third-party credentials | Integration's encrypted secrets (AES-256-GCM, rotated master keys) | in a business service |
| User passwords | Identity only, hashed (PBKDF2/Argon2) | logged, returned, compared in plain text |
| Access token | browser memory | `localStorage`, logs, URLs (the one exception: the `/hubs` WebSocket connect, rule 3.3; the request log never writes a query string) |
| Refresh token | HttpOnly cookie | readable by JavaScript |

Rules:

1. No API returns a secret value after it was set. The only secret ever returned is a new one, once, in the answer
   that issues it (a new partner key, `CreatePartnerKey`). That endpoint sets `Cache-Control: no-store`, has no
   `.WithIdempotency()` (an entry in `IdempotencyRulesTests.Exempt`), and its frontend mutation
   (`useCreatePartnerKeyMutation`) sends no `Idempotency-Key`: `no-store` only stops browsers and proxies, while the
   idempotency filter would keep the body on the server for 24 h and hand the secret out again on a replay
   (rule 6.6, 7.3). A retry makes a second key, which the operator revokes.
2. Logs carry `user.id` only; never bodies, headers, tokens, cookies, passwords, connection strings (observability.md).
3. Never put personal data or secrets in a URL or query string.
4. Sign-in errors are the same for "unknown user" and "wrong password"; lockout after repeated failures.
5. Partner requests are verified (API key, timestamp window, HMAC signature, per-partner rate limit) by
   `Integration.Gateway` before anything runs. Every answer is Problem Details, and none carries our internal reason
   (a `503` carries only an `errorId` to quote to us):

   | Answer | Webhook `POST /partners/v1/events/{eventType}` | Query `GET /partners/v1/queries/{queryName}` |
   |---|---|---|
   | `401` "Unauthorized." | every authentication refusal, with no detail | the same |
   | `403` | — | a correctly signed query this partner is not allowed to ask |
   | `429` + `Retry-After` | over the partner's rate limit | the same |
   | `413` | body over the size limit | — |
   | `414` | — | query string over 2 KB |
   | `400` | `X-Partner-Event-Id` missing, body not UTF-8 | a parameter given twice, or parameters the connector refuses |
   | success / other | `202` with a receipt id; `200` with the same receipt for a repeated event id | `200` with the connector's JSON; `422` refused by the connector (code + `errorId`); `503` + `errorId` when it cannot be answered now |

   Sources: `Integration.Infrastructure/Inbound/PartnerWebhookEndpoints.cs`, `Inbound/Queries/PartnerQueryEndpoints.cs`
   and the partner-facing [PARTNER-GUIDE.md](../../../backend/Platform/Integration/docs/PARTNER-GUIDE.md).
6. Containers run as non-root with a read-only file system (deploy-config.md).

## 7. Checklist: a new protected endpoint

1. Name the caller. A person through the gateway → steps 2 to 7. Any other caller → the matching row of
   [rule 6.1](#article-6-security-by-default) and its reference file; a caller that is in no row
   needs a decision first.
2. Permission constant exists in `<Svc>Permissions` (or add it, with its manifest entry in both languages).
3. `.RequirePermission(...)` is the last call on the endpoint; no `.AllowAnonymous()` and no bare `.RequireAuthorization()`.
4. The host still calls `VerifyEveryEndpointRequiresAPermission()` after mapping (one of the hosts listed in section 2).
5. The frontend `permissions.ts` has the same string; routes, nav and `<Can>` use it.
6. A test proves `403` without the permission (backend) and hidden actions without it (frontend).
7. If the endpoint changes data of a person or a security setting, the change is audited.
