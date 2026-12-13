# Recipe M. A new error code

Every failure a use case can report is a numbered code of its owner's catalog (Article 5,
[ERROR-HANDLING-PLAN.md](../../../../docs/plans/ERROR-HANDLING-PLAN.md) sections 3–4, [backend.md «Domain layer»](../backend.md#4-domain-layer)). Nobody types a
code or a number: the tool allocates it and generates everything else. Run the tool from the repository root.

1. **Look first** in [ERROR-CATALOG.md](../../../../docs/reference/ERROR-CATALOG.md): reuse the owner's code if one already means the
   same thing (another field is fine: `ToError(field, ...)`). A platform code (`PLT`) covers what the pipeline answers
   (stale version, duplicate key, idempotency, malformed request, …); never copy it into a service catalog.
2. **Choose** the category and kind (rule 5.2, 5.5): `VAL` + `Validation` for wrong input (usually with a
   field), `BUS` + `NotFound` / `Conflict` / `Forbidden` / `Unprocessable` for a rule, `INT` + `Unavailable` /
   `Unprocessable` / `Conflict` for a dependency or a partner. The kind decides the HTTP status; a use case never
   returns `Unauthenticated`, `TooManyRequests`, `Unexpected` or a precondition kind.
3. **Add** it with the tool, both messages for the end user (short, polite, what to do; no id, personal data or type
   name), values as `{camelCase}` placeholders:

   ```bash
   dotnet run --project backend/Tools/ErrorCatalog -- add --owner SAL --category VAL --name Customer.Note.TooLong \
     --kind Validation --field Note --en "Note can be at most {max} characters." --ar "يمكن أن تكون الملاحظة {max} حرفًا على الأكثر."
   ```

   The name is `<Aggregate>.[<Field>.]<Reason>` in PascalCase, unique in the owner; `--params` is only needed when the
   placeholders should be listed in another order. The tool prints the new code, writes the catalog entry and
   regenerates `<Class>.g.cs` next to the catalog, the frontend's `errorCodes.ts`, `messages.en.json`,
   `messages.ar.json` and `ERROR-CATALOG.md`. Commit all of them; never edit a generated file.
4. **Use** the definition, never the string: in the aggregate's `<Aggregate>Errors` class
   (`public static readonly Error NoteTooLong = SalesErrorCodes.Customer.Note.TooLong.ToError(("max", NoteMaxLength));`)
   or at the site (`ToError(field, params)`). A site may refine only the English message, the field, the logged error
   id or a `vendorCode` param with `with { … }`; code, kind and name come from the catalog.
5. **Test** with the generated constant: `Assert.Equal(SalesErrorCodes.Customer.Note.TooLong.Code, error.Code)`, never a
   typed `"VAL-SAL-…"` (`ErrorRulesTests` fails on a typed code). An endpoint test may assert the status and `codes` /
   `details` of the answer.
6. **OpenAPI**: an endpoint description that names a code builds the text from the definition (`code.Code`,
   `code.Name`), as Sales' create-customer does; regenerate the service's orval client
   ([frontend.md «Calling the backend»](../frontend.md#5-calling-the-backend)).
7. **Frontend**: nothing to map. The `errors` i18n namespace is the generated bundle, so `fieldErrorsFor(error)` shows
   the Arabic or English message under the field the answer names, and `ErrorAlert` shows a failure no field owns. Code
   that must react to one code (not only show it) compares with `ErrorCodes.<Owner>.…` from
   `@shared/api/problemDetails`. A screen test answers with `problemResponse(...)` from `@test/fixtures/problems` and
   asserts the message on the field in both languages ([frontend.md «Tests»](../frontend.md#13-tests)).
8. **Check**: `dotnet run --project backend/Tools/ErrorCatalog -- check` (what `ErrorCatalogTests` run), then the gates.

**Retiring a code.** When nothing produces a code any more:
`dotnet run --project backend/Tools/ErrorCatalog -- retire --code BUS-SAL-0001`. Its entry stays with state `retired`:
it leaves the C# and TypeScript definitions (so it cannot be produced and the compiler finds the last users), stays in
the message bundles and the reference page (an older pod or a stored answer may still carry it), and its number is never
given again. Never delete an entry or reuse a number; a new meaning is a new code. Renaming only the **name** is allowed
(edit the catalog's `name`, then `generate`).

**A new owner** (a new service or building block that reports its own failures):

1. Pick a 3-letter code that is not a category (`VAL`, `BUS`, `SEC`, `INT`, `SYS`) and not taken, and add it in the same
   pull request to the owner table of rule 5.3 **and** to `backend/error-catalogs.json` (`code`,
   `description`); `Owner_registry_matches_the_rules` fails if they differ.
2. Create the empty catalog in the project that holds the owner's `*Errors` classes (`<Svc>.Domain/Errors/` for a
   service):

   ```bash
   dotnet run --project backend/Tools/ErrorCatalog -- init --owner ORD --owner-name Orders \
     --catalog Services/Orders/src/Orders.Domain/Errors/error-catalog.json --namespace Orders.Domain.Errors --class OrdersErrorCodes
   ```

   It writes the catalog, its path in the registry and the generated files; the catalog path in the owner table of
   rule 5.3 must equal the registry's.
3. Add its codes with `add` as above.
