# Recipe A. A new business feature (CRUD) in an existing service

Reference: Sales → Customers.

**Domain** ([backend.md «Domain layer»](../backend.md#4-domain-layer))
1. `<Svc>.Domain/<Aggregates>/<Aggregate>.cs`: sealed aggregate, private constructor, `static Result<T> Create(...)`,
   intention methods returning `Result`, `IVersioned` if edited in a form, private EF constructor.
2. `<Aggregate>Id.cs` (`readonly record struct` over `Guid` with `New()`), `<Aggregate>Errors.cs` (max lengths and the
   `Error`s built from the service's catalog definitions; each new code through
   [Recipe M](m-error-code.md)), `I<Aggregate>Repository.cs`.
3. Domain tests for every rule and error.

**Application** ([backend.md «Application layer»](../backend.md#5-application-layer))
4. `Features/<Aggregates>/Commands/{Create,Update,Delete}<Aggregate>/` with command + handler.
5. `Features/<Aggregates>/Queries/{List<Aggregates>,Get<Aggregate>ById}/` + `I<Aggregate>ReadStore.cs`.
6. `<Aggregate>Dto.cs`, `<Aggregate>Mapping.cs` (`ToDto()`), `<Aggregate>Cache.cs` (tags) and `<Aggregate>Realtime.cs`
   (topic) if used.
7. Permission constants in `Permissions/<Svc>Permissions.cs` (`<Svc>.<Aggregates>.View` / `.Manage`).
8. Register the handlers in `DependencyInjection.cs`.
9. Application tests for each handler path.

**Infrastructure** ([03](../data-persistence.md))
10. `Persistence/Configurations/<Aggregate>Configuration.cs` (UPPER_SNAKE names, keys, indexes, `ROW_VERSION`,
    `IsAuditable`).
11. `DbSet` in the `DbContext`; `Repositories/<Aggregate>Repository.cs`; `ReadModels/<Aggregate>ReadStore.cs`
    (`AsNoTracking`, projection, keyset paging if unbounded); `Caching/Cached<Aggregate>ReadStore.cs` if cached.
12. Register them in `DependencyInjection.cs`.
13. `dotnet ef migrations add Add<Aggregates> ...`; integration tests for the read store.

**Api** ([backend.md «Api layer»](../backend.md#7-api-layer))
14. `Requests/<Aggregate>Request.cs` with `[Description]`s and `Version` for updates.
15. `Endpoints/<Aggregates>/<Aggregate>Endpoints.cs`: group, names, descriptions, `Produces*`, `.WithIdempotency()` on
    create (decide `required` / `atomic`; never on a response that carries a one-time secret: rule 7.3),
    `.RequirePermission(...)` last, never `.AllowAnonymous()` (rule 6.1).
16. Manifest entries in `Permissions/<Svc>PermissionManifest.cs` (English + Arabic); `app.Map<Aggregate>Endpoints()` in
    `Program.cs` before `VerifyEveryEndpointRequiresAPermission()`.
17. Realtime topic declared in `Infrastructure/Realtime/<Svc>RealtimeTopics.cs` if screens should refresh themselves.

**Frontend** ([06](../frontend.md))
18. Run the service + Web.Bff; `npm run generate:api -- --project <svc>` (only that client; [frontend.md «Calling the backend»](../frontend.md#5-calling-the-backend)).
19. `npm run generate:feature -- <module> <aggregates> page`.
20. `permissions.ts`, route `handle.permission`, `nav.ts`, query keys, realtime topic constant.
21. `api/use<Aggregates>Query.ts`, `api/use<Aggregate>Mutations.ts` (idempotency key on create, version on update).
22. `schema.ts` (same rules as the aggregate), `components/<Aggregate>FormDialog.tsx`, `components/<Aggregates>Table.tsx`,
    the page with loading/empty/error states, server field errors through `fieldErrorsFor(error)` and other failures
    through `ErrorAlert` (no per-feature code map: [frontend.md «Forms»](../frontend.md)), delete confirmation, History link to the
    audit trail.
23. Texts in `locales/ar/<module>.json` and `locales/en/<module>.json`.
24. `<aggregates>.test.tsx` covering [frontend.md «Tests»](../frontend.md#13-tests).

**Finish** (`CLAUDE.md` «Delivery»)
25. All gates green; open the screen and use it against the real services; update the root README features table.
