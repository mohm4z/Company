# Identity - Context Map

Relationships between the Identity bounded context and the other contexts. Full design: [docs/plans/AUTH-PLAN.md](../../../../docs/plans/AUTH-PLAN.md).

Identity answers **who the user is**. It never decides what the user may do: that is the Authorization context.

| Context | Direction | How |
|---|---|---|
| Web.Bff | downstream (client) | OpenID Connect: authorization code + PKCE, refresh, revoke, as the confidential client `web-bff`. Web.Bff keeps the refresh token in a cookie and gives the SPA the access token. |
| Every API service (Sales, Inventory, ...) | downstream | Validate our access token offline (JWT, RS256, keys from `/.well-known/jwks`), audience `company-api`. Read `sub` as the user id. |
| Authorization | downstream and upstream | Consumes `identity.users.v1` (user registered / updated / deactivated / reactivated) to keep its user list and to empty the permissions of a deactivated user. In turn, Identity declares `Identity.Users.View`, `Identity.Users.Manage` and `Identity.Sessions.Manage` (`Platform.Authorization.Client`) and enforces them on the `/users` API from the permission snapshots. |
| Audit | downstream | Consumes `identity.security-events.v1` (sign-in succeeded / failed, lockout, password changed, session revoked). |
| Corporate SSO (later) | upstream | OIDC or SAML. Identity maps the external subject to an internal user (just-in-time, no roles) and then issues **our** token. Anti-corruption layer: `ExternalLogin` (provider, subject). |

Published language: `Identity.Contracts` (topics, integration events, security events). Tokens follow §5 of the auth plan:
`sub`, `name`, `email`, `preferred_username`, `sid`, `amr`, `idp`, `aud=company-api`. No permissions in the token.
