# Authentication & Authorization Plan

| | |
|---|---|
| Status | **Phases 0 to 5 done** (2026-12-08). Phases 0 to 4 are merged into `main`; phase 5 (audit) was built as [AUDIT-PLAN.md](AUDIT-PLAN.md) on `feature/audit`. Phase 6 (corporate SSO) is next. See [Where we stopped](#where-we-stopped-handover) |
| Date | 2026-12-08 |
| Scope | New `Platform/Identity` service, the existing `Platform/Authorization` scaffold, `Web.Bff`, `BB.Security`, frontend login and admin screens |

The plan in one paragraph: users sign in with a username and password first, and with the corporate SSO later.
Either way, our own **Identity** service maps the person to an internal user and issues **our own token**. Every
service trusts only that token. The **Authorization** service decides what a user may do: services declare their
permissions, admins group permissions into roles and assign roles to users, and every endpoint checks a permission.
Swapping password login for SSO changes only the Identity service.

---

## Contents

1. [Decisions](#1-decisions)
2. [Where we start from](#2-where-we-start-from)
3. [Core idea: one internal token](#3-core-idea-one-internal-token)
4. [Architecture](#4-architecture)
5. [The token](#5-the-token)
6. [Flows](#6-flows)
7. [Permission model](#7-permission-model)
8. [Data model](#8-data-model)
9. [Messaging (Kafka)](#9-messaging-kafka)
10. [Gateway routes and ports](#10-gateway-routes-and-ports)
11. [Frontend](#11-frontend)
12. [Security requirements](#12-security-requirements)
13. [Library choice: OpenIddict + PKCE](#13-library-choice-openiddict--pkce)
14. [Phases and deliverables](#14-phases-and-deliverables) ([Where we stopped](#where-we-stopped-handover))
15. [Still open](#15-still-open)
16. [Out of scope](#16-out-of-scope)

---

## 1. Decisions

| # | Topic | Decision |
|---|---|---|
| D1 | Services | **Two separate services**: `Platform/Identity` (new: who you are) and `Platform/Authorization` (existing scaffold: what you may do). |
| D2 | First sign-in method | Local username + password, through a login page. **Not** HTTP `Authorization: Basic` on every request. |
| D3 | SSO | Corporate custom SSO that may speak **OIDC and SAML**. Identity supports both as external providers. Comes in a later phase. |
| D4 | SSO user provisioning | **Just-in-time**: the first SSO sign-in creates the user with **no roles and no permissions**. An admin grants access afterwards. |
| D5 | "Clients" | The **business services** (Sales, Inventory, ...). Each service declares its own permissions, because it knows them best. |
| D6 | Protocol / library | OIDC authorization code flow with **PKCE**, implemented with **OpenIddict** (see §13). |
| D7 | Authorization model | **Role-based on top of permissions**: permissions are the unit of enforcement, roles are named sets of permissions, users get roles. Code always checks a permission, never a role name. |
| D8 | Access only through roles | A user gets permissions **only through roles**. No direct permissions on a user. A user with no role has no access. |
| D9 | Token lifetimes | Access token **15 minutes**. Refresh: **8 hours** idle, **7 days** absolute. |
| D10 | Dev ports | `Identity.Api` **5061**, `AuthZ.Api` **5063**. |

---

## 2. Where we start from

- **Frontend: already SSO-shaped.** `frontend/src/app/auth/authApi.ts` documents the contract
  `GET /bff/auth/login?returnUrl&state` → `/auth/callback?code&state` → `POST /bff/auth/token {code}` → `GET /bff/auth/me` → `POST /bff/auth/logout`.
  - Today MSW mocks these endpoints in development (`VITE_API_MOCKING=true`).
  - `RequireAuth`, `RequirePermission`, `<Can>` and `usePermissions` already exist.
  - The access token was first kept encrypted in `localStorage`; since round 3 (C-02) it is kept in memory only (`shared/auth/tokenStorage.ts`).
- **Authorization: empty scaffold with the right shape.** `backend/Platform/Authorization` has `Roles`, `UserAccess`,
  `PermissionCatalog`, `EffectivePermissionsCalculator`, the events `PermissionsManifest` and `EffectivePermissionsSnapshot`,
  and `Platform.Authorization.Client` (`PermissionsRegistry`, `ManifestPublisher`, `SnapshotConsumer`, `PermissionCache`,
  `HasPermissionAttribute`, `PermissionAuthorizationHandler`, `MePermissionsEndpoint`). Every class is a TODO.
- **Permissions declared, not enforced.** `SalesPermissions` and `InventoryPermissions` hold `Module.Resource.Action`
  codes, and `CustomerEndpoints` has a TODO to require them.
- **Empty pieces:** `BB.Security` has no code, `Sales.Application/Abstractions/ICurrentUser` is a stub,
  `Web.Bff/Auth/` is an empty folder.
- **No identity at all:** no users, no login, no token issuer.

---

## 3. Core idea: one internal token

```
                ┌── phase 1: username + password (local)
  person ──►    │
                └── later:   corporate SSO (OIDC or SAML)
                                     │
                                     ▼
                       Identity service (ours)
          maps the person to an internal user (stable GUID)
                                     │
                                     ▼
          issues OUR token (signed JWT) ── the only token services trust
```

- **Only the sign-in method changes.** Local login and SSO end in the same token with the same claims.
- **The internal user id is the identity everywhere.** Services, roles, audit records and Kafka events use the internal
  `UserId` (GUID). The SSO subject is stored once, in `EXTERNAL_LOGINS`, and nowhere else.
- **Services never talk to the SSO.** Adding or changing an SSO provider touches the Identity service only.

---

## 4. Architecture

![Authentication and authorization architecture: browser and Web.Bff on the left; Identity.Api issues the token; AuthZ, Sales and Inventory check it and a permission; Kafka below carries users, permission manifests and effective permissions; Audit.Api stores the security events; corporate SSO dashed as planned](../architecture/auth-architecture.svg)

The diagram above is the architecture **as built in phases 1–4** ([`auth-architecture.svg`](../architecture/auth-architecture.svg), plain SVG). The flowchart below is the original design view.

```mermaid
flowchart LR
    SPA[React SPA] -->|/bff/auth/*, /api/*| BFF[Web.Bff]
    BFF -->|OIDC code + PKCE, refresh, revoke| ID[Identity.Api]
    BFF -->|/api/sales/*| SAL[Sales.Api]
    BFF -->|/api/inventory/*| INV[Inventory.Api]
    BFF -->|/api/identity/*, /api/authz/*| ADM[Identity.Api / AuthZ.Api admin APIs]
    ID -.->|later: OIDC / SAML| SSO[(Corporate SSO)]
    ID -->|identity.users.v1| K[(Kafka)]
    SAL -->|authz.permission-manifests.v1| K
    INV -->|authz.permission-manifests.v1| K
    K --> AZ[AuthZ.Api]
    AZ -->|authz.effective-permissions.v1| K
    K -->|snapshots| SAL
    K -->|snapshots| INV
    K -->|snapshots| BFF
```

| Component | Responsibility |
|---|---|
| **`Platform/Identity`** (new, schema `IDENTITY`) | Users, local credentials, lockout, sessions, refresh tokens, issuing the JWT, OIDC discovery and JWKS, the OpenIddict client entry for `Web.Bff`, and later external providers (OIDC, SAML) and JIT provisioning. Publishes `identity.users.v1`. |
| **`Platform/Authorization`** (existing scaffold, schema `AUTHZ`) | Permission catalog (filled from service manifests), roles, user ↔ role assignments, effective permissions. Publishes one snapshot per user. |
| **`Web.Bff`** | Implements `/bff/auth/*` (the contract the frontend already uses). It is the **confidential OIDC client** of Identity: holds the client secret, does the code exchange with PKCE, keeps the refresh token in an HttpOnly cookie. Rejects `/api/*` without a valid token. Rate-limits login. |
| **`BB.Security`** (empty today) | `AddPlatformAuthentication()`: JWT bearer validation against Identity's JWKS (offline, no call per request), issuer and audience checks. The shared `ICurrentUser` implementation (reads `sub`, `name`, `email`, `sid`). |
| **`BB.Application`** | Gets the `ICurrentUser` port (moved out of `Sales.Application`), so every service shares it. |
| **`Platform.Authorization.Client`** | Used by every service and by `Web.Bff`: declare permissions, publish the manifest at startup, keep a local permission cache from the snapshot topic, enforce permissions on endpoints (fail closed). |

Services keep validating the token themselves even behind the gateway (defense in depth): the gateway check is a
fast reject, not the only check.

---

## 5. The token

**Access token:** a JWT signed with an asymmetric key (RS256 or ES256), published through `/.well-known/jwks.json`.

| Claim | Value |
|---|---|
| `iss` | Identity service URL |
| `aud` | `company-api` |
| `sub` | internal `UserId` (GUID) |
| `name`, `email`, `preferred_username` | profile |
| `sid` | session id (lets us revoke a session) |
| `amr` | `pwd` (local) or `ext` (SSO) |
| `idp` | `local` or the SSO provider name |
| `iat`, `exp`, `jti` | standard |

- **Lifetime:** 15 minutes (decision D9).
- **No permissions inside the token, on purpose.** Permissions reach services through Kafka (§7), so a role change
  applies within about a second without a new sign-in, and the token stays small.
- **Refresh token:** valid 8 hours idle and 7 days at most (D9). Issued by Identity to `Web.Bff`, stored by the BFF in an HttpOnly, Secure, `SameSite=Strict` cookie
  scoped to `/bff/auth`. Rotated on every use (a reused refresh token revokes the whole session). It is a short
  opaque **reference** token (43 characters); its payload is stored in `OIDC_TOKENS` (§13, finding 4).
- **Signing keys:** from configuration or a certificate store, never generated per start in non-dev environments.
  Rollover keeps the old public key in JWKS until every token it signed has expired.

---

## 6. Flows

### 6.1 Local sign-in (phase 1)

```mermaid
sequenceDiagram
    autonumber
    actor U as User
    participant SPA as React SPA
    participant BFF as Web.Bff
    participant ID as Identity.Api

    SPA->>BFF: GET /bff/auth/login?returnUrl&state
    BFF->>BFF: create PKCE verifier + challenge, keep verifier in a short-lived cookie
    BFF-->>SPA: 302 to Identity /connect/authorize (client=web-bff, code_challenge, redirect_uri=/auth/callback)
    SPA->>ID: authorize: no Identity session yet
    ID-->>SPA: 302 to the SPA login page
    U->>SPA: username + password
    SPA->>ID: POST /account/login (through Web.Bff)
    ID->>ID: verify password, lockout, must-change-password
    ID-->>SPA: Identity session cookie, back to /connect/authorize
    ID-->>SPA: 302 /auth/callback?code&state
    SPA->>BFF: POST /bff/auth/token { code }
    BFF->>ID: POST /connect/token (code, code_verifier, client secret)
    ID-->>BFF: access token + refresh token
    BFF-->>SPA: { accessToken, expiresIn } + refresh cookie
    SPA->>BFF: GET /bff/auth/me
    BFF-->>SPA: user from token claims + permissions from the local cache
```

Steps 6 to 9 are the **only part that changes** when SSO arrives. The frontend contract (`/login`, `/auth/callback`,
`/token`, `/me`, `/logout`) stays as it is today.

### 6.2 SSO sign-in (later phase)

1. Same start: `/bff/auth/login` → Identity `/connect/authorize`.
2. Identity sends the browser to the corporate SSO, through an **OIDC** handler or a **SAML** handler depending on how
   the provider is configured (both supported; see §13).
3. The SSO returns to Identity. Identity looks up `EXTERNAL_LOGINS` by (provider, subject):
   - **found:** that internal user;
   - **not found:** create a new internal user (JIT, decision D4) with **no roles**, link the external login,
     publish `UserRegistered`.
4. Identity issues **the same authorization code** as in local sign-in. Everything after that is identical.
5. A JIT user with no roles signs in successfully but sees a "no access yet, contact your administrator" page.
6. Local password login stays only for a **break-glass administrator** account. Normal users sign in through SSO.

### 6.3 Every API request

1. The SPA sends `Authorization: Bearer <access token>` (already done by `shared/api/httpClient.ts`).
2. `Web.Bff` validates the token; no or invalid token → `401`.
3. The service validates the token again (`BB.Security`) and builds `ICurrentUser`.
4. The endpoint's `RequirePermission(...)` checks the local permission cache → `403` if missing (fail closed).

### 6.4 Refresh and sign-out

- **Refresh:** new endpoint `POST /bff/auth/refresh` (to add to the frontend contract). The BFF uses the refresh cookie
  and returns a new access token. The frontend calls it before expiry or on the first `401`, then retries once.
- **Sign-out:** `POST /bff/auth/logout` → the BFF revokes the refresh token at Identity, ends the session (`sid`) and
  clears the cookie. With SSO: also OIDC end-session or SAML single logout, in the SSO phase.
- **Deactivating a user:** Identity revokes all their sessions and publishes `UserDeactivated`. Authorization publishes
  an **empty** permission snapshot for them, so every service returns `403` within about a second, even before the
  access token expires.

---

## 7. Permission model

**Decision D7: role-based, with permissions as the unit of enforcement.**

- **Permission:** a code `Module.Resource.Action`, for example `Sales.Customers.View`, `Sales.Customers.Manage`.
  Declared by the service that enforces it. The same strings are used in the frontend (show/hide only).
- **Role:** a named set of permissions created by an admin, for example "Sales Clerk" = `Sales.Customers.View` +
  `Inventory.Warehouses.View`.
- **User access:** a user has zero or more roles. Effective permissions = union of the permissions of all their roles.
- **Code never checks a role name.** Endpoints, the frontend and the BFF check permissions only.
- **No direct permissions on a user** (decision D8). Access is granted only through roles, which keeps it easy to review.
  The `authz-admin/features/user-permissions` folder is used for a **read-only** view of a user's effective permissions
  and the role each one comes from. The `UserAccess` aggregate in the scaffold holds roles only.

### How services ("clients") declare their permissions

1. Each service lists its permissions in `PermissionsRegistry` (from its existing constants such as `SalesPermissions`),
   with a display name and description (Arabic and English).
2. On startup `ManifestPublisher` publishes a `PermissionsManifest` (service name, version, list) to
   `authz.permission-manifests.v1`.
3. Authorization upserts the catalog for that service. A permission that disappears from a manifest is marked
   **deprecated**, not deleted, so roles that use it can be reviewed first.
4. The admin sees every service and its permissions in the catalog screen and builds roles from them.

### How decisions reach services

1. On any change (role edited, role assigned, user deactivated), Authorization recomputes the effective permissions of
   each affected user (`EffectivePermissionsCalculator`) and publishes an `EffectivePermissionsSnapshot`
   (userId, permissions, version) to the **compacted** topic `authz.effective-permissions.v1`, key = userId.
2. `SnapshotConsumer` in every service (and in `Web.Bff`) reads the topic from the beginning at startup and keeps
   `PermissionCache` up to date. The service reports **ready** only after it has caught up.
3. Enforcement: `.RequirePermission(SalesPermissions.CustomersView)` on minimal-API endpoints (an authorization
   requirement checked against the cache; several codes mean "any of them"). Unknown user, missing permission or cold
   cache → `403`. Reads accept `View` **or** `Manage` (who may change a resource may also read it), so a role with only
   `Inventory.Warehouses.Manage` works on its own. A service refuses to start when an endpoint has neither a permission
   nor `AllowAnonymous()` (`VerifyEveryEndpointRequiresAPermission`).

### Bootstrapping

- A seeded **administrator** user (local credentials, password from configuration or a secret store, must change on
  first sign-in).
- A seeded **system role** "Platform Administrator" with the admin permissions below. System roles cannot be deleted.
  Business permissions are granted explicitly, not by wildcard.
- A second system role, **"Super Administrator"** (decided 2026-12-12: the seeded administrator is the root user and
  must see everything): the permissions of Platform Administrator plus every active permission of the catalog, kept in
  step at start and on every applied manifest (holders get a new snapshot), so new services and screens reach it with
  no role edit. It is still an explicit list in `ROLE_PERMISSIONS`, not a wildcard. The seeded administrator gets it at
  registration and again at every start of AuthZ if it was removed.

| Permission | Owner |
|---|---|
| `Identity.Users.View`, `Identity.Users.Manage` | Identity |
| `Identity.Sessions.Manage` | Identity |
| `Authorization.Catalog.View` | Authorization |
| `Authorization.Roles.View`, `Authorization.Roles.Manage` | Authorization |
| `Authorization.UserRoles.Manage` | Authorization |

---

## 8. Data model

**IDENTITY schema**

| Table | Main columns | Note |
|---|---|---|
| `USERS` | Id, UserName, Email, DisplayName, Status (Active / Disabled), Source (Local / External), CreatedAtUtc, LastSignInAtUtc | aggregate root |
| `LOCAL_CREDENTIALS` | UserId, PasswordHash, MustChangePassword, FailedAttempts, LockoutEndUtc, PasswordChangedAtUtc | only for local users |
| `EXTERNAL_LOGINS` | UserId, Provider, Subject, LinkedAtUtc | **empty in phase 1; it is what makes SSO a plug-in** |
| `EXTERNAL_PROVIDERS` | Name, Protocol (Oidc / Saml), settings, Enabled | SSO phase |
| OpenIddict tables | applications, authorizations, scopes, tokens | sessions and refresh tokens (stored hashed) |
| `OUTBOX_MESSAGES` | | from `BB.Messaging` |

**AUTHZ schema**

| Table | Main columns |
|---|---|
| `PERMISSION_SERVICES` | Service, ManifestVersion, ManifestPublishedAtUtc, LastManifestReceivedAtUtc (one row per service: the catalog aggregate) |
| `PERMISSIONS` | Service, Code, DisplayNameEn, DisplayNameAr, DescriptionEn, DescriptionAr, IsDeprecated, DeprecatedAtUtc, LastSeenVersion |
| `ROLES` | Id, Name, NormalizedName (unique), Description, IsSystem, CreatedAtUtc, UpdatedAtUtc |
| `ROLE_PERMISSIONS` | RoleId, PermissionCode |
| `USER_ROLES` | UserId, RoleId, AssignedBy, AssignedAtUtc |
| `USERS` | copy fed by `identity.users.v1` (id, user name, email, display name, external, active) for user pickers, plus PermissionsVersion (snapshot version, concurrency token) |
| `INBOX_MESSAGES`, `OUTBOX_MESSAGES` | from `BB.Messaging` |

---

## 9. Messaging (Kafka)

| Topic | Producer | Events | Key | Consumers |
|---|---|---|---|---|
| `identity.users.v1` | Identity | `UserRegistered`, `UserUpdated`, `UserDeactivated`, `UserReactivated` | userId | Authorization, Audit |
| `authz.permission-manifests.v1` | every service | `PermissionsManifest` | service name | Authorization |
| `authz.effective-permissions.v1` (**compacted**) | Authorization | `EffectivePermissionsSnapshot` | userId | every service, `Web.Bff` |
| `identity.security-events.v1` | Identity | `SignInSucceeded`, `SignInFailed`, `UserLockedOut`, `PasswordChanged`, `SessionRevoked` | userId | Audit |

- Topics are created in `backend/docker-compose.kafka.yml` (auto-creation is off). Both `authz.*` topics are
  compacted (`cleanup.policy=compact`): the latest manifest of every service and the latest snapshot of every user stay.
- Same reliability rules as the warehouse example: outbox on the producer side, inbox on the consumer side.
- The acting user travels as a new `user-id` header in `MessageHeaders`, so the Audit service can record the actor of
  changes made through events.

---

## 10. Gateway routes and ports

| Route | Handled by |
|---|---|
| `/bff/auth/login`, `/token`, `/refresh`, `/me`, `/logout` | `Web.Bff` itself |
| `/identity/connect/authorize`, `/identity/account/*` | proxied to Identity (authorize, login form post); only the browser's endpoints, the back channel goes to Identity directly. End-session joins in phase 6 |
| `/api/identity/*` | Identity admin API (users, sessions) |
| `/api/authz/*` | Authorization admin API (catalog, roles, user roles) |
| `/api/sales/*`, `/api/inventory/*` | unchanged, now require a valid token |

**Issuer (settled in phase 2):** `Identity:Issuer` is the back-channel address of Identity (`http://localhost:5061/` in
development, the service's internal address elsewhere). Web.Bff and the services use it as their JWT Authority (discovery,
JWKS, token, revoke). Browsers never call it: they reach only the two interactive paths above through the gateway, on the
SPA's origin (in development Vite proxies `/api`, `/bff` and `/identity` to Web.Bff, keeping the `Host` for `/identity`).
The `iss` of the authorization response is therefore the back-channel issuer, and Web.Bff checks exactly that.

Dev ports (decision D10): `Identity.Api` **5061**, `AuthZ.Api` **5063** (existing: Web.Bff 5016, Sales 5087, Inventory 5071).
Both new services get Swagger through the gateway, like Sales and Inventory.

---

## 11. Frontend

**Changes to existing code**

- Real login page in `app/auth` (username, password, lockout message, forced password change). In the SSO phase it gets
  a "Sign in with company account" button, and local login is kept only for the break-glass admin.
- "No access yet" page for a signed-in user with no permissions (JIT SSO users).
- `POST /bff/auth/refresh` in `authApi.ts`, called before expiry or on the first `401`.
- Turn off the auth mock (`VITE_API_MOCKING=false`) once `Web.Bff` serves `/bff/auth`.
- Done (round 3, C-02): the access token is kept in memory only, not in `localStorage`; the refresh cookie restores it
  after a page reload.

**New admin console** (generated with `npm run generate:module` / `generate:feature`). It appears in the sidebar as
"Administration" only for users who have the admin permissions.

| Module / feature | Screen | Permission |
|---|---|---|
| `authz-admin/overview` | admin home: number of users, roles, registered services; users with no role (waiting for access); services whose manifest has not arrived (`AuthZ:Catalog:ExpectedServices`) | `Authorization.Catalog.View` |
| `identity-admin/users` | list, search, create local user, edit, disable/enable, reset password, unlock; badge Local / SSO | `Identity.Users.*` |
| `identity-admin/sessions` | a user's sessions, revoke one or all | `Identity.Sessions.Manage` |
| `authz-admin/permissions-catalog` | every service (Sales, Inventory, ...) and its permissions, deprecated marked, last manifest time per service | `Authorization.Catalog.View` |
| `authz-admin/roles` | create/edit/delete role; pick permissions **grouped by service** (a Sales section, an Inventory section, ...); see which users have the role | `Authorization.Roles.*` |
| `authz-admin/user-roles` | assign/remove roles for a user; filter "users with no role" (new SSO users) | `Authorization.UserRoles.Manage` |
| `authz-admin/user-permissions` | **read-only**: a user's effective permissions per service, and the role each one comes from | `Authorization.Roles.View` or `Authorization.UserRoles.Manage` |

Business screens use the same permissions to show or hide actions: for example a user with only
`Sales.Customers.View` sees the customers list without the New / Edit / Delete buttons (`<Can>`), and the API returns
`403` if the call is made anyway.

---

## 12. Security requirements

- Passwords hashed with a slow algorithm (ASP.NET Core `PasswordHasher`, PBKDF2, or Argon2). Never logged.
- Password policy and lockout after N failed attempts (values in configuration). Same error for "unknown user" and
  "wrong password".
- Login and token endpoints rate-limited in `Web.Bff` (`RateLimiting/` folder exists).
- PKCE on every authorization code flow, `state` checked, redirect URIs on an exact allow-list.
- Refresh tokens: rotation with reuse detection (reuse leeway zero), reference tokens, HttpOnly + Secure +
  `SameSite=Strict` cookie. Refresh is single-flight per session in `Web.Bff` and in the frontend.
- Fail closed everywhere: no token → `401`, no permission or cold cache → `403`.
- Every security event goes to Audit (§9).
- Signing keys and client secrets from configuration or a secret store, never committed.

---

## 13. Library choice: OpenIddict + PKCE

**PKCE: yes, always.** It costs almost nothing and stops a stolen authorization code from being used. It is required
by OAuth 2.1 and recommended even for confidential clients like our BFF.

**OpenIddict: recommended** for the protocol part of the Identity service.

What it gives us:
- A standard OIDC server: authorization code + PKCE, refresh token rotation, revocation, discovery, JWKS, key rollover.
- Client registry (`web-bff` now; machine clients with `client_credentials` later, for example for the Scheduler).
- `OpenIddict.Client`, which can sign in against an external OIDC provider: the corporate SSO's OIDC side.
- .NET native, open source (Apache 2.0), actively maintained, EF Core stores (works with the Oracle provider; to be
  confirmed with a spike in phase 1).

What it does **not** give us, and how we cover it:
- **Users and passwords:** our own `Users` aggregate in DDD style, like the rest of the code, using ASP.NET Core's
  `PasswordHasher` only (not the full ASP.NET Core Identity UI).
- **Login UI:** ours (the SPA login page).
- **SAML:** a separate ASP.NET Core authentication handler (for example `Sustainsys.Saml2`). The SAML assertion becomes
  an external sign-in to Identity, mapped to an internal user exactly like OIDC; OpenIddict then issues our token.

Alternatives considered:

| Option | Why not |
|---|---|
| Write the token issuer by hand | Security-sensitive protocol code (codes, PKCE, rotation, key rollover) we would have to get right and maintain alone. |
| Duende IdentityServer | Mature, but needs a paid commercial license. |
| Keycloak | Full product (Java). It would replace our Identity service instead of being part of our platform, with its own UI and data. |

Risk to watch: OpenIddict has a learning curve and wants to own its endpoints. Keep it inside
`Identity.Infrastructure` / `Identity.Api`, behind our own application layer.

### Spike report (phase 0, 2026-12-08)

A throwaway ASP.NET Core app ran an OpenIddict server against a throwaway Oracle schema (`IDSPIKE`, dropped
afterwards) and was driven end to end with `curl`.

**Versions:** OpenIddict.AspNetCore / OpenIddict.EntityFrameworkCore **7.10.1**, Oracle.EntityFrameworkCore 10.23.26400,
EF Core 10.0.15, Oracle Free 23, .NET SDK 10.0.404.

**Verdict: OpenIddict works on Oracle and covers what the plan needs, with the settings below.**

| Check | Result |
|---|---|
| EF migrations for the OpenIddict tables on Oracle | works |
| Discovery, JWKS | works; RS256 signing key published |
| Authorization code + PKCE | works; request without `code_challenge` → `400` |
| Wrong `code_verifier` | `invalid_grant` |
| Reusing an authorization code | `invalid_grant`, and OpenIddict **revokes every token issued from that code** |
| Wrong client secret | `invalid_client` |
| Access token | signed JWT (`typ: at+jwt`, RS256), ~1.5 KB, `aud=company-api`, claims `sub`, `name`, `email`, `preferred_username`, `sid`, `amr`, `idp` as in §5 (plus OpenIddict's own `client_id`, `oi_*`) |
| Validation by a service with plain `AddJwtBearer` (Authority + Audience, offline via JWKS) | valid token → `200`; no token or tampered token → `401` |
| Refresh rotation | every refresh returns a new refresh token |
| Replay of an old refresh token | rejected **and the whole chain is revoked** (only after setting the reuse leeway to zero, see below) |
| Revocation endpoint | works; a revoked refresh token → `invalid_grant` |

**Findings that change the implementation:**

1. **Oracle maps unbounded strings to `NVARCHAR2(2000)`.** The authorization-code payload is ~3.5 KB, so the first run
   failed with `ORA-12899: value too large for column "OIDC_TOKENS"."Payload"`. Fix: map every OpenIddict string
   property without a max length to **`NCLOB`** (token payload, properties, permissions, redirect URIs, ...).
2. **Naming.** Default names are mixed-case (`OpenIddictTokens`, `ClientId`). We map them to the repo convention:
   tables `OIDC_APPLICATIONS`, `OIDC_AUTHORIZATIONS`, `OIDC_SCOPES`, `OIDC_TOKENS`, and upper snake case for columns,
   keys, foreign keys and indexes. Longest generated name is 56 characters, within Oracle 23's 128 limit.
3. **Refresh token reuse leeway.** OpenIddict accepts an already used refresh token for **30 seconds** by default
   (to tolerate parallel requests). In the spike a stolen old refresh token worked. Fix:
   `SetRefreshTokenReuseLeeway(TimeSpan.Zero)`. Consequence: `Web.Bff` must refresh **once at a time per session**
   (single-flight), and the frontend must not fire parallel refresh calls; otherwise a legitimate parallel refresh
   would be treated as theft and end the session.
4. **Refresh token size.** A self-contained refresh token is an encrypted JWT of ~3.5 KB, too close to the 4 KB cookie
   limit. Fix: **reference refresh tokens** (`UseReferenceRefreshTokens()`): the cookie holds a 43-character opaque
   value and the payload stays in `OIDC_TOKENS` (one more reason for finding 1). Rotation and replay detection were
   re-checked with this setting.
5. **PKCE method.** Discovery advertises `plain` and `S256` by default. We allow **`S256` only**.
6. A failed attempt with a wrong `code_verifier` does not burn the code. This follows the spec and is not a risk: the
   code is useless without the verifier.
7. The redirect also carries `iss` (RFC 9207). `Web.Bff` should check it equals our issuer.
8. `System.Security.Cryptography.Pkcs` 8.0.1 comes in transitively with a known vulnerability; the repo already pins
   10.0.15 centrally in `Directory.Packages.props`, which covers it.

**Server settings for phase 1** (summary of the spike configuration):

```csharp
services.AddOpenIddict()
    .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<IdentityDbContext>())
    .AddServer(o =>
    {
        o.SetAuthorizationEndpointUris("connect/authorize")
         .SetTokenEndpointUris("connect/token")
         .SetRevocationEndpointUris("connect/revoke");
        o.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();
        o.Configure(x => x.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain)); // S256 only
        o.AllowRefreshTokenFlow();
        o.SetAccessTokenLifetime(TimeSpan.FromMinutes(15));                          // D9
        o.SetRefreshTokenLifetime(TimeSpan.FromHours(8));                            // D9, idle (rolling)
        o.SetRefreshTokenReuseLeeway(TimeSpan.Zero);                                 // finding 3
        o.UseReferenceRefreshTokens();                                               // finding 4
        o.DisableAccessTokenEncryption();                                            // services read a plain JWT
        o.RegisterScopes(Scopes.Profile, Scopes.Email, Scopes.OfflineAccess, "company-api");
        // Signing / encryption keys: certificates from configuration or a secret store (not ephemeral).
        o.UseAspNetCore().EnableAuthorizationEndpointPassthrough();
    });
// + IdentityDbContext: tables OIDC_*, upper snake case names, NCLOB for unbounded strings (findings 1, 2).
```

Built in phase 1 on top of these settings (not covered by OpenIddict itself):
- the **7-day absolute** refresh limit (D9): OpenIddict's refresh lifetime is rolling, so the token endpoint handler
  must reject a refresh when the authorization is older than 7 days;
- real signing and encryption certificates and their rollover.

---

## 14. Phases and deliverables

Seven phases. Phases **0 to 5** are done now with local username/password. Phase **6** (SSO) starts when the corporate
SSO details are available (§15).

Every phase is delivered the same way:
- on the base branch **`feature/auth`** (created from `main` for this whole feature), one or more commits per phase;
  `feature/auth` is merged into `main` when the feature is accepted;
- `dotnet build` (warnings are errors), `dotnet test`, `npm run lint`, `npm run typecheck` and `npm test` all green;
- `README.md`, `backend/README.md` and this document updated (run steps, ports, topics, status);
- a **demo scenario** run end to end against the real services, with screenshots or a request log as proof.

### Phase 0: Contracts and spike (done 2026-12-08)

- **Delivered:**
  - This document, confirmed.
  - Spike report in §13: OpenIddict EF Core stores on Oracle 23, with four findings that change phase 1 (`NCLOB`
    columns, naming, refresh reuse leeway, reference refresh tokens).
- **Demo (done):** a throwaway project issued tokens through code + PKCE against a throwaway schema, refreshed with
  rotation, detected replay, and a plain `JwtBearer` endpoint accepted the token and rejected a tampered one.

### Phase 1: Identity service (done 2026-12-08)

- **Delivered:**
  - `backend/Platform/Identity/` with the same layout as the other services: `Identity.Domain`, `.Application`,
    `.Infrastructure`, `.Api`, `.Contracts`, tests, `docs/`, `deploy/Dockerfile`, and `Identity.slnf`.
  - Oracle user/schema `IDENTITY` (setup step in README) and EF migrations.
  - `Users` aggregate, local credentials, password policy, lockout, must-change-password.
  - OpenIddict endpoints: authorize (code + PKCE), token, refresh (rotation), revoke, discovery, JWKS. The `web-bff` client registered.
  - Users admin API (list, create, edit, disable/enable, reset password, unlock, sessions) for phase 4 to use.
  - Seeded administrator account.
  - `identity.users.v1` and `identity.security-events.v1` through the outbox; topics added to `docker-compose.kafka.yml`.
  - Swagger through the gateway; `Identity.Api` on **5061**.
- **Demo:** sign in as the seeded admin through the code + PKCE flow and decode the token (claims of §5).

- **Report (implementation notes):**
  - **Session = one OpenIddict authorization** (ad-hoc, created explicitly by the authorization endpoint). Its id is
    the `sid` claim; the users API lists and revokes these. Revoking one revokes its tokens, so the refresh token stops
    at once.
  - **Sign-in cookie is one-shot.** `/account/login` (and `/account/change-password`) set a 10-minute cookie that only
    the authorization endpoint reads, and removes when it issues the code. There is no long-lived Identity session yet;
    "remember me" / silent SSO is not in scope.
  - **The token endpoint re-reads the user** on every code exchange and refresh: a disabled or deleted user gets
    `invalid_grant`, profile changes reach the next token, and a session older than 7 days is revoked (D9 absolute limit).
  - **Users admin API** accepts any valid access token from this server (OpenIddict validation, with authorization-entry
    checks so a revoked session is refused at once). Permission checks (`identity.users.*`) come in phase 3.
  - **Gateway:** only `/api/identity/*` (admin API + Swagger) is routed in phase 1. `/identity/connect/*` and
    `/identity/account/*` are routed in phase 2, together with the BFF flow and the final issuer URL.
  - **Keys:** OpenIddict development certificates in Development; PKCS#12 files from `Identity:Keys:*` elsewhere (start
    fails without them). Rollover procedure still open (§15).
  - **Demo run (2026-12-08):** discovery advertises S256 only; authorize without sign-in redirects to the login page;
    seeded `admin` must change the password; code + PKCE gives a 1.5 KB JWT with the §5 claims and a 43-character
    refresh token; refresh rotates; replaying an old refresh token revokes the whole session (and its access token is
    refused by the admin API); disabling a user revokes their session and their refresh fails. Events reached
    `identity.users.v1` and `identity.security-events.v1`.
  - **Tests:** domain (19), application with in-memory ports (18), architecture / layer rules (10).

### Phase 2: Real sign-in (BFF, BB.Security, login page) (done 2026-12-08)

- **Delivered:**
  - `Web.Bff`: `/bff/auth/login`, `/token`, `/refresh`, `/me`, `/logout`; refresh cookie; `/api/*` requires a token; login rate limiting.
  - `BB.Security`: `AddPlatformAuthentication()`; `ICurrentUser` moved to `BB.Application` with its implementation.
  - Sales and Inventory validate the token on every endpoint.
  - Frontend: login page, forced password change, "no access yet" page, silent refresh, auth mock (MSW) turned off.
- **Demo:** open the React app → login page → sign in as admin → Customers and Warehouses work → wait for the
  access token to expire, the session continues (refresh) → sign out → an API call without a token gets `401`.

- **Report (implementation notes):**
  - **Browser path (§10):** `/bff/auth/login` → `/identity/connect/authorize` (gateway) → SPA `/login` → `POST
    /identity/account/login` (gateway) → authorize again → `/auth/callback?code&state&iss` → `POST /bff/auth/token`.
    All on the SPA's origin, so no CORS and first-party cookies only. Identity sees the public host and path through the
    forwarded headers (`X-Forwarded-Host`, `X-Forwarded-Prefix: /identity`), so its redirect back after login and the
    sign-in cookie path (`/identity`) are right. Issuer: see §10.
  - **Web.Bff (`BFF/Web.Bff/Auth`):** PKCE verifier (256 bits, S256) and `state` in a 10-minute `company.signin` cookie;
    the callback must bring the same `state` and `iss` = our issuer (RFC 9207), and the cookie is used once. The SPA's
    `state` (the page to come back to) is passed through unchanged; PKCE bound to the browser's cookie is the CSRF
    protection of the callback (RFC 9700 §4.7.1). The refresh token sits in `company.refresh`. Both cookies: HttpOnly,
    `SameSite=Strict`, path `/bff/auth`, encrypted with ASP.NET Core Data Protection, `Secure` outside development
    (`BffAuth:SecureCookies`). Token responses carry `Cache-Control: no-store`.
  - **Single-flight refresh (`RefreshCoordinator`):** requests presenting the same refresh token share one call to
    Identity, and the result is reused for 15 s (`BffAuth:RefreshSharingWindow`), which covers two tabs refreshing at
    once. Verified: 5 parallel `/bff/auth/refresh` with one cookie → five `200` with the same access token, and the
    session stays alive. Sign-out drops the whole cached refresh chain of the session, so an older cookie cannot pick up
    tokens after sign-out. Per instance: several Web.Bff instances need sticky sessions or a shared store, and a shared
    Data Protection key ring.
  - **Sign-out** revokes the refresh token; Identity then revokes the **whole session** (`EndSessionOnRevocation`, an
    OpenIddict revocation handler) and logs it. Access tokens already issued stay valid offline until they expire
    (≤ 15 minutes), as planned.
  - **`/api/*`** routes require a token at the gateway (`AuthorizationPolicy: default`); their `openapi/` and `swagger/`
    sub-routes stay public for the Swagger page and orval. `BB.Security` sets a **fallback policy** (authenticated user),
    so every service endpoint needs a token unless it says `AllowAnonymous()` (only `/health` and the OpenAPI
    document). JwtBearer: Authority = issuer, audience `company-api`, `typ` `at+jwt` only, claim names kept (`sub`,
    `sid`, ...), clock skew 30 s.
  - **Rate limits** (per IP, fixed window, `429` problem + `Retry-After`, section `RateLimiting`): password posts
    (`/identity/account/*`) 10/min, `/bff/auth/login` + `/token` 30/min, `/bff/auth/refresh` 30/min.
  - **`/bff/auth/me` permissions:** until phase 3, every signed-in user got `BffAuth:InterimPermissions` (the four
    Sales/Inventory permissions), matching what the services allowed then (a valid token). An empty list shows the
    "no access yet" page. Phase 3 replaced this with the real permissions (the setting is gone).
  - **Frontend:** `/login` (user name, password, lockout and rate-limit messages, forced password change with the
    server's policy errors), "no access yet" page (signed in, no permissions), silent refresh in `httpClient`
    (single-flight; before a request leaves with a token that expires within 30 s, and once on the first `401`, then one
    retry), the session restored from the refresh cookie after a reload, and the `/bff/auth` MSW mock off by default
    (`VITE_API_MOCKING=false`). The access token is kept in memory only (round 3, C-02): a reload gets a new one from
    the refresh cookie, and the old `localStorage` entry and its IndexedDB key are removed on start.
  - **Demo run (2026-12-08, browser pane, Identity started with `Identity__Tokens__AccessTokenLifetime=00:02:00`):**
    `/sales/customers` signed out → login page → `admin` signs in → back on Customers (3 rows from Oracle), Warehouses
    (3 rows); after ~100 s the next screen did `POST /bff/auth/refresh → 200` then `GET /api/sales/customers → 200`;
    sign-out → logged-out page, Identity logged "Session … ended by sign-out", then `/api/sales/customers`,
    `/api/inventory/warehouses`, `/bff/auth/refresh` and `/bff/auth/me` → `401`. A new user with a temporary password
    got the change-password form, saw the server's policy error for a weak password, and signed in after a valid one.
    With curl: a replayed authorization code → `400`; `/api/identity/users` without a token → `401`.
  - **Tests:** frontend `httpClient.test.ts` (refresh on first 401 + one retry, refresh before expiry, single refresh
    for parallel requests, sign-out when refresh fails) and `app/auth/auth.test.tsx` (login, wrong password, lockout,
    forced password change, foreign `returnUrl` ignored, "no access yet"). Backend: no new test project (none exists for
    Web.Bff or BB.Security in the scaffold); the BFF behaviour was checked against the running services.

### Phase 3: Authorization service and enforcement (done 2026-12-08)

- **Delivered:**
  - `AuthZ.Api` implemented on **5063**, schema `AUTHZ`, migrations: permission catalog, roles, user roles, effective
    permissions, snapshots on the compacted topic; admin API for catalog, roles and user roles.
  - `Platform.Authorization.Client` implemented: `PermissionsRegistry`, `ManifestPublisher`, `SnapshotConsumer`,
    `PermissionCache`, `RequirePermission(...)`, fail closed, readiness after catch-up.
  - Sales and Inventory declare their permissions and **every endpoint requires one**.
  - `/bff/auth/me` returns the real permissions; Sales and Inventory screens hide actions the user lacks.
  - Seeded role "Platform Administrator" assigned to the seeded admin.
- **Demo (through Swagger, screens come in phase 4):** the catalog lists Sales and Inventory permissions; a user with
  only `Sales.Customers.View` can list customers, gets `403` on create, and gets `403` on warehouses; after adding a role
  with `Inventory.Warehouses.Manage` the warehouses calls work within about a second, with no new sign-in.

- **Report (implementation notes):**
  - **AuthZ.Api (5063, schema `AUTHZ`, migration `InitialAuthZ`).** Aggregates: `PermissionCatalog` (one per service;
    a manifest adds, renames and deprecates; a manifest older than the one applied is ignored, an invalid one changes
    nothing and is logged), `Role` (name unique ignoring case; codes `Module.Resource.Action`; a code added to a role
    must be active in the catalog, a deprecated code it already holds may stay), `UserAccess` (copy of the Identity user
    plus role assignments). `EffectivePermissionsCalculator`: union of the user's roles, empty for a deactivated user.
    Every change (role edited or deleted, role assigned or removed, user deactivated or reactivated) publishes a
    snapshot per affected user through the outbox; `USERS.PERMISSIONS_VERSION` numbers them (the cache ignores an older
    version arriving late) and is the concurrency token. Consumers: `identity.users.v1` and
    `authz.permission-manifests.v1`, both through the inbox.
  - **Admin API (shaped for phase 4):** `GET /catalog?includeDeprecated=` (`Authorization.Catalog.View` or
    `Authorization.Roles.Manage`, the role editor needs it); `GET /roles`, `/roles/{id}`, `/roles/{id}/users`
    (`Authorization.Roles.View`); `POST /roles`, `PUT /roles/{id}`, `DELETE /roles/{id}` (`Authorization.Roles.Manage`);
    `GET /users?search=&withoutRoles=&page=&pageSize=`, `GET /users/{id}` (roles plus effective permissions with the
    roles granting them; `Authorization.Roles.View` or `Authorization.UserRoles.Manage`); `POST /users/{id}/roles
    {roleId}`, `DELETE /users/{id}/roles/{roleId}` (`Authorization.UserRoles.Manage`). Errors are problem details: `400`
    with `errors.permissions`, `409` for a duplicate name, a system role, or the last administrator.
  - **Bootstrapping:** at start AuthZ creates or syncs the system role "Platform Administrator" (fixed id, the seven
    admin permissions of §7, read-only: no edit, no delete) and the roles of `AuthZ:Seed:Roles`. When Identity
    registers a **local** user whose name is `AuthZ:Seed:AdministratorUserName` (`admin`), that user gets the system
    role and the seed roles. The last active holder of the system role cannot lose it (`409`).
    **Business access for the demo:** `appsettings.Development.json` seeds the ordinary role "Sales and Inventory
    (local demo)" with the four Sales/Inventory codes listed one by one (no wildcard) and gives it to `admin`. It is a
    normal role: admins can edit or delete it, and other environments start without it.
  - **`Platform.Authorization.Client`:** `AddPlatformAuthorization(configuration, declare)` registers the
    `PermissionsRegistry` (checked at start: own module prefix, three parts, Arabic and English names, no duplicates),
    `ManifestPublisher` (at every start, key = service, version = hash of the content, retries until Kafka answers),
    `SnapshotConsumer` (assigns every partition from the beginning and commits nothing, so each instance holds every
    user; ready once every partition reached its end), `PermissionCache`, the authorization handler (fail closed) and
    the `/health/ready` check. `.RequirePermission(...)` adds the requirement plus `401`/`403` to the OpenAPI document.
  - **Services:** Sales and Inventory declare their codes (`SalesPermissions.Declare`, `InventoryPermissions.Declare`);
    every endpoint has one; reads accept View or Manage; Sales' warehouse copy needs `Sales.Customers.View` (it feeds
    the customer form). Identity's `/users` API keeps its token policy and adds `Identity.Users.View` (reads; or
    Manage), `Identity.Users.Manage` (changes) and `Identity.Sessions.Manage` (sessions). Identity's OIDC and account
    endpoints stay public, so the startup check is not used there.
  - **Web.Bff:** reads the snapshot topic itself (declares nothing); `/bff/auth/me` returns the user's sorted codes from
    that cache (`503` until it has caught up) with `Cache-Control: no-store`; `BffAuth:InterimPermissions` removed. New
    routes `/api/authz/*` (plus `openapi/`, `swagger/`) and the "Authorization" entry in `/swagger`.
  - **Frontend:** actions were already behind `<Can>`. Route and sidebar permissions now accept a list meaning "any of"
    (`AnyOfPermissions`), so the Customers and Warehouses pages open with View or Manage, like the API.
  - **Kafka wipe:** services resend their manifest at start; AuthZ reads its own snapshot topic with the same client
    and, once caught up, republishes every snapshot that is missing or differs from the database
    (`SnapshotReconciler`). Not covered: Identity does not resend `identity.users.v1`, so with a wiped topic **and** a
    new AUTHZ schema, users already in Identity stay unknown to Authorization until Identity republishes (a follow-up,
    like Inventory's `republish`).
  - **Demo run (2026-12-08, the five services from `dotnet run`, scripted through Web.Bff on 5016 with the browser's
    code + PKCE flow):** the catalog listed Authorization (4), Identity (3), Inventory (2) and Sales (2) with Arabic
    names; `admin` signed in and `/bff/auth/me` returned 11 codes; admin created user `phase3.*` (Identity) and role
    "Customers viewer" (`Sales.Customers.View`) and assigned it; the user changed the temporary password and signed in:
    `/bff/auth/me` → `["Sales.Customers.View"]`, `GET /api/sales/customers` → `200`, `POST /api/sales/customers` →
    `403`, `GET /api/inventory/warehouses` → `403`. Admin created role "Warehouse manager" (`Inventory.Warehouses.Manage`
    only) and assigned it: with the **same access token** `GET /api/inventory/warehouses` → `200` after **279 ms**;
    removing the role → `403` after 503 ms. Also: `PUT`/`DELETE` of the system role → `409`, a role with
    `Sales.Orders.Delete` → `400 errors.permissions`, the user on `/api/authz/roles` and `/api/identity/users` → `403`,
    AuthZ without a token → `401`. Every service reported `/health/ready` → `200` after catching up.
  - **Tests:** `AuthZ.Domain.Tests` (48: permission codes, manifests apply/deprecate/stale/invalid, roles, system role,
    user access, calculator), `AuthZ.Application.Tests` (32, in-memory fakes: role use cases and snapshots, assignment
    versions, last administrator, bootstrap, deactivation → empty snapshot, manifests, reconcile),
    `AuthZ.ArchitectureTests` (new: layers, contracts-only cross-service references, a client library without AuthZ
    internals), `Platform.Authorization.Client.Tests` (27: registry, cache versions and readiness, fail-closed handler,
    any-of requirements, the startup check). Identity's architecture test now allows other services' `*.Contracts`.
    Frontend: `RequirePermission` any-of tests.

### Phase 4: Admin console (the management dashboard) (done 2026-12-08)

- **Delivered:** the screens of §11, in Arabic (default, RTL) and English, each with its tests:
  - Overview (admin home)
  - Users (create, edit, disable, reset password, unlock) and their sessions
  - Permission catalog (per service)
  - Roles (permissions grouped by service: Sales, Inventory, ...)
  - User roles (assign / remove, users with no role)
  - A user's effective permissions (read-only, with the source role)
- **Demo, the target scenario:**
  1. Admin signs in and opens **Administration**.
  2. Creates user *Ahmed*.
  3. Creates role *Sales viewer + Warehouse manager* with `Sales.Customers.View` (from the Sales section) and
     `Inventory.Warehouses.View` + `Inventory.Warehouses.Manage` (from the Inventory section).
  4. Assigns the role to Ahmed.
  5. Ahmed signs in: sees Customers **read-only** (no New / Edit / Delete), and Warehouses with **full** management.
  6. Admin removes the role: Ahmed loses access within about a second.

- **Report (implementation notes):**
  - **Frontend modules.** Two modules, generated with plop: `identity-admin` (features `users`, `sessions`) and
    `authz-admin` (features `overview`, `permissions-catalog`, `roles`, `user-roles`, `user-permissions`). Both set
    `navSection: 'common:nav.administration'` (new optional field on `AppModule`), and the sidebar merges modules with
    the same heading, so there is one **Administration** section. Every nav item and route has a permission (one code
    or any-of); a user without any of them sees no Administration section, and a direct URL shows the "no access" page.
    Every action is behind `<Can>`. Typed clients for Identity and Authorization are generated by `npm run generate:api`
    (orval now also reads `/api/identity/openapi/v1.json` and `/api/authz/openapi/v1.json` through Web.Bff).
  - **Screens.** Overview: counters, users waiting for a role (link to User roles), services whose manifest has not
    arrived, last manifest per service. Users: search + status filter, paging, create local user with a temporary
    password (the user must change it at first sign-in), edit, disable/enable, reset password, unlock, Local / SSO
    badge, link to the user's sessions and roles. Sessions: pick a user (or `?userId=`), list sessions, end one or all.
    Permission catalog: one table per service with Arabic/English names, deprecated marked, last manifest time.
    Roles: list (permission count per service, user count), create/edit in a wide dialog with one section per service
    and a "select all" per section, delete with confirmation, "users of this role" dialog; the system role opens
    read-only. User roles: search, "only users with no role" (`?withoutRoles=true`), dialog to assign/remove (the
    "last administrator" `409` is shown as a message). User permissions: read-only, per service, with the granting
    role(s). Server validation codes (`role.name_already_used`, `user.user_name_already_used`, ...) map to translated
    field messages through `fieldErrorsFor` in `shared/api/problemDetails.ts`.
  - **403 handling.** `httpClient` gained `onForbidden(listener)`; `AuthProvider` subscribes and refetches
    `/bff/auth/me` on any `403` (and `/me` is refetched on window focus). A user whose role was just removed therefore
    sees the menu and the guarded routes update on their next action, not only at the next sign-in. Pages show a
    "you no longer have access" warning (`LoadError`) instead of a generic error for a `403`.
  - **Backend additions (owning services, same layering and tests):**
    - AuthZ `GET /overview` (`Authorization.Catalog.View`): `GetOverviewQuery` returns user, role and service counts,
      up to 5 users without a role, services with permission and deprecated counts and last manifest time, and the
      expected services that have not sent a manifest (`AuthZ:Catalog:ExpectedServices`, default Authorization,
      Identity, Inventory, Sales). Note: the user count is the users Authorization knows (from `identity.users.v1`).
    - AuthZ `GET /roles` also accepts `Authorization.UserRoles.Manage` (the User roles screen needs the role list).
    - Identity `GET /users` and `GET /users/{id}` also accept `Identity.Sessions.Manage` (the Sessions screen needs to
      find the user).
  - **Shared UI:** `Dialog` gained `size="wide"` (role editor); `LoadError` (403-aware) in `@shared/ui`.
  - **Dev proxy fix:** Vite proxied every path starting with `/identity` to Web.Bff, which also caught a page reload on
    `/identity-admin/...`; the rule is now `^/identity/`.
  - **Demo run (2026-12-08, the five services from `dotnet run`, Vite on 5173, in the browser pane):** admin signed in
    (Arabic, RTL), saw **الإدارة** with seven items; Overview showed counters, users waiting for access and "every
    expected service has sent its permissions". Users → created *Ahmed* (`ahmed`, Local, "must change password").
    Roles → created "Sales viewer + Warehouse manager" with `Sales.Customers.View` from the Sales section and
    `Inventory.Warehouses.View` + `Inventory.Warehouses.Manage` from the Inventory section (3 permissions shown as
    Inventory + Sales). User roles → assigned it to Ahmed. Ahmed signed in, was forced to change the temporary password,
    and saw only Customers and Warehouses (no Administration): Customers list without New / Edit / Delete, Warehouses
    with New, Edit and Delete. The admin removed the role while Ahmed was signed in: Ahmed's `/bff/auth/me` was empty
    **160 ms** after the `DELETE` returned, and his next click showed the "no permissions yet" page. English (LTR) pass:
    Overview, User roles (assigned again, then **removed from the dialog**: Ahmed's `/me`, polled every 50 ms by a
    script, lost the permissions before the browser's next call, under 0.4 s after the click), User permissions
    (per service with the source role), Sessions (ended Ahmed's active session), Roles (system role opens read-only,
    only "Close").
  - **Tests:** frontend 72 (12 files; new: users 7, sessions 4, overview 4, permission catalog 4, roles 8, user roles 5,
    user permissions 4, sidebar 4, `onForbidden` 1); `AuthZ.Application.Tests` 37 (+5 overview). `dotnet build` 0
    warnings, `dotnet test`, `npm run lint`, `npm run typecheck`, `npm test` and `npm run build` green.
  - **Seen, not changed (outside this phase):** the chosen language is not kept across a full page reload (already an
    open item in `frontend/README.md`); the Customers table keeps an empty "Actions" column for a read-only user.

### Phase 5: Audit and security events

**Done**, as its own plan: [AUDIT-PLAN.md](AUDIT-PLAN.md) (phases A to D, branch `feature/audit`). It covers everything
below and goes further: every service's data changes (not only access changes) are captured automatically, there are
three audit screens (audit log, security events, history of one record) and a retention job. One difference: the actor
of a change is read from the signed-in user when the change is saved, not from a `user-id` Kafka header (changes made by
Kafka consumers are recorded as `System`; the header stays a possible later step, AUDIT-PLAN §14 item 2).

The original scope of this phase, kept for reference:

- **Delivered:**
  - `Audit.Api` stores security events (`identity.security-events.v1`) and access changes (role created/changed, role
    assigned/removed, user disabled), with the acting user from the new `user-id` Kafka header.
  - Screen `audit/audit-log` (folder exists): search by user, event type and date.
- **Demo:** a failed sign-in, a lockout and a role assignment appear in the audit log with who did it and when.

### Phase 6: Corporate SSO (later)

- **Delivered:**
  - External providers in Identity: **OIDC** (`OpenIddict.Client`) and **SAML** (SAML handler), configured per provider.
  - `EXTERNAL_LOGINS`, just-in-time user creation with **no role** (decision D4).
  - "Sign in with company account" on the login page; local login kept only for the break-glass admin.
  - SSO sign-out; "Link SSO account to existing user" admin action.
- **Demo:** a corporate user signs in through SSO, lands on "no access yet", appears in "users with no role" on the
  overview, the admin assigns a role, the user can work. **No change in Sales or Inventory.**

### What you have at the end of phase 5

- Two new running services, `Identity.Api` (5061) and `AuthZ.Api` (5063), each with its own Oracle schema, behind the gateway.
- Real sign-in in the React app with your own token, refresh and sign-out.
- Every Sales and Inventory endpoint protected by a permission, and the screens showing only what the user may do.
- An **Administration** console to manage users, roles and their permissions across services, without code changes.
- A new service gets the same protection by declaring its permissions: its permissions appear in the catalog
  automatically and the admin adds them to roles.
- An audit trail of sign-ins and access changes.
- Everything ready for SSO: phase 6 changes the Identity service and the login page only.

### Where we stopped (handover)

**Work on this plan was paused on 2026-12-08 after phase 4, which is complete.** Phases 0 to 4 were developed on the
branch `feature/auth` and merged into `main`. Phase 5 (audit) was then built separately, as
[AUDIT-PLAN.md](AUDIT-PLAN.md), on the branch `feature/audit`.

**What is done (phases 0 to 4):**

- **Phase 0, contracts and spike:** this plan confirmed; OpenIddict on Oracle 23 proven with code + PKCE, refresh
  rotation and replay detection (findings in §13).
- **Phase 1, Identity service:** `Identity.Api` (5061, schema `IDENTITY`) with users, password policy, lockout, forced
  password change, sessions (`sid`), our own signed access token and reference refresh tokens, a seeded `admin`, and
  events on `identity.users.v1` and `identity.security-events.v1`.
- **Phase 2, real sign-in:** `Web.Bff` (5016) runs the code + PKCE flow, keeps the refresh token in an encrypted
  `HttpOnly` cookie, and serves `/bff/auth` (login, refresh, me, logout); the React login page, refresh before expiry,
  forced password change and the "no access yet" page.
- **Phase 3, authorization:** `AuthZ.Api` (5063, schema `AUTHZ`) with the permission catalog from service manifests,
  roles, role assignments and per-user effective permission snapshots on Kafka; `Platform.Authorization.Client` and
  `RequirePermission` protect every Sales and Inventory endpoint (fail closed); the UI shows only what the user may do.
- **Phase 4, admin console:** the **Administration** section in the React app: overview, users (create, edit, disable,
  reset password), sessions (end a session), roles with their permissions, user roles, effective user permissions and
  the permission catalog.
- **Architecture diagram:** [auth-architecture.svg](../architecture/auth-architecture.svg) shows the system as built.
- Build with 0 warnings and all backend and frontend tests green at the time of the merge.

**What the next person should do:**

1. **Phase 5, audit: done.** Built as [AUDIT-PLAN.md](AUDIT-PLAN.md) (status, measurements and remaining open items
   there). Merge `feature/audit` into `main` if that has not happened yet.
2. **Phase 6, corporate SSO,** once the SSO details in §15 item 1 are known.
3. **Before the first deployment:** key rollover (§15 item 3); several `Web.Bff` instances need sticky sessions or a
   shared store and a shared Data Protection key ring (phase 2 notes).
4. **Smaller follow-ups:** ~~keep the access token in memory only instead of `localStorage` (§11)~~ done in round 3; Identity has no way to
   republish `identity.users.v1` after a Kafka wipe (phase 3 notes); the chosen language is not kept across a full page
   reload, and the Customers table keeps an empty "Actions" column for a read-only user (phase 4 notes).

---

## 15. Still open

Items 1 and 2 are for phase 6; item 3 is needed before the first deployment.

1. **SSO details:** OIDC discovery URL or SAML metadata, which claims carry the user's id, name and email,
   and whether SSO groups should ever map to roles automatically (proposed: no, admins assign roles, per D4).
2. **Linking a JIT user to an existing local user** with the same email: proposed only by an explicit admin action,
   never automatically.
3. **Signing/encryption key rollover:** where the certificates live outside development (secret store), and how a new
   key is published in JWKS before it signs (OpenIddict accepts several keys; the procedure is to write down before the
   first deployment).

Settled on 2026-12-08: token lifetimes (D9), access only through roles (D8), ports (D10).

---

## 16. Out of scope

- Data-level permissions (for example "only warehouse X"). Can be added later as a separate concept on top of roles.
- Multi-tenancy.
- Production deployment, HA for the Identity service, HSM-backed keys.
- Multi-factor authentication for local login (the corporate SSO is expected to handle MFA).
