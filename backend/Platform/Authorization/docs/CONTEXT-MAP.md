# Authorization - Context Map

Relationships between the Authorization bounded context and the other contexts. Full design: [docs/plans/AUTH-PLAN.md](../../../../docs/plans/AUTH-PLAN.md) (§7, phase 3).

Authorization answers **what a user may do**. It never signs anyone in: that is the Identity context. Code everywhere
checks permissions, never role names, and the token carries no permissions.

| Context | Direction | How |
|---|---|---|
| Identity | upstream | Authorization consumes `identity.users.v1` (registered / updated / deactivated / reactivated) into its own user copy. A deactivated user gets an empty permission set. The seeded local `admin` gets the system role "Platform Administrator" when registered. |
| Every API service (Sales, Inventory, Identity, Authorization itself) | both | Upstream of Authorization for the catalog: each declares its permissions with `Platform.Authorization.Client` and publishes a `PermissionsManifest` on `authz.permission-manifests.v1` at start. Downstream for decisions: each reads `authz.effective-permissions.v1` into memory and enforces `.RequirePermission(...)`, failing closed. |
| Web.Bff | downstream | Reads `authz.effective-permissions.v1` like a service (declares nothing) and returns the user's permissions on `/bff/auth/me`, for the SPA's show/hide. Routes the admin API as `/api/authz/*`. |
| Frontend (SPA) | downstream (through Web.Bff) | Hides pages and actions the user lacks (`<Can>`, route and sidebar permissions); the APIs enforce. Admin screens (phase 4) call `/api/authz/*`. |
| Audit (phase 5) | downstream | Will consume role and assignment changes. |

Published language: `AuthZ.Contracts` (topics `authz.permission-manifests.v1`, `authz.effective-permissions.v1`; events
`PermissionsManifest`, `PermissionDefinition`, `EffectivePermissionsSnapshot`). Both topics are compacted: the latest
manifest per service and the latest snapshot per user stay. Other services reference only `AuthZ.Contracts` (through
`Platform.Authorization.Client`), never the other AuthZ projects.
