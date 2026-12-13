# Design and reuse — the full rules

## One concept, one source of truth
- Fix at the highest shared level that owns the concept, never only where reported. Find every consumer first, then the parallel implementations. Never a defensive patch at several call sites when one shared correction is right.
- Search before adding any component, hook, service, validator, query, DTO, type or constant. Extend the shared one. Share only what is the same concept; add a prop where one consumer differs.
- A controller carries no logic that belongs in the logic layer. A screen carries no copy of its own of a component, format helper, label or permission check; those live in the client's shared folders and hooks. Screens that must match import one component, never a shared CSS class: an undefined class name fails nowhere, and a typed component turns the mistake into a compile error.
- A shared concept several modules need (for example attachments or notes) gets **one table and one service**, the only way in or out. The business tables carry its id. The shared table never names its owners. A new need adds a lookup row and its own foreign key and leaves the shared table alone.
- If the project has several business subsystems, each joins by data: each role, permission group, reference list and screen belongs to one of them or is general. A shared screen divides by that data and never names a subsystem; a field of one subsystem on it sits in a section under that subsystem's name, shown only to what belongs to it. A new subsystem is new rows, and no shared screen's code changes.
- Where two systems keep the same fact, one owns it and the sync is explicit. A divergence is shown, never hidden behind a dashboard or a retry loop.
- Not done until the root cause, every consumer and every equivalent are found, the fix is applied at the shared source, every affected layer is updated, no duplicate is left, and the systemic behaviour is verified, not only the reported screen.

## One approach, never two
- Things of one kind share one convention: codes, enum spellings, column names, formats, units, labels, routes, DTO shapes. Match what exists, or change the existing ones in the same change.
- A database engine's or an outside system's difference lives at the edge (an adapter, one mapping column), never in the schema.
- **One comparison key for any value with several spellings:** every search and match compares one normalized form held in one indexed key column, never the stored text. The value is stored and shown as it came in. The key never merges two distinct values: normalise only the spelling family you know.
- **A date becomes text, and text a date, in one place** per side: one helper class on the server, one module on the client. Every format is spelled once, with the invariant culture and one fixed calendar, so the machine's culture never changes a file name, a number or a comparison. A guard check on each side holds it.
- A lookup the code branches on is closed: the upsert refuses a code outside its enum.
- Every column that names a catalogue row by code is a foreign key, an id, or deleted. The few unkeyed ones allowed are listed with a reason; a new one needs the lead's word (Project values: Guard checks). Never a composite foreign key out of the row's own key columns.
  - The reasons that qualify are few: another system's own identifier, text a vendor sent, an audit record of what was asked (even what does not exist), and a reference that must survive a new version of its owner. A stored copy of a code another column of the row already identifies is a defect. A column holding another system's code is named for what it holds. The audit is a query over the schema, never a kept list.

## Reuse is proved, and data access has one home
The same SELECT, insert, converter, logic or repository class written twice is a defect, on the server and on the client.
- **Every coder's report lists each new query, class, method, converter, helper, component, hook, CSS rule and label key it added**, with what it searched for first and why nothing existing fit. A report without that list is not done.
- **The gate checks each listed item against the codebase** and the merged diff for anything not listed. A duplicate fails the gate, gets a work item, and is moved onto the existing one before the lane closes.
- **Server data access has one hierarchy.** Each table has one repository class in the data project that owns its writes and tracked loads (insert, update, delete), and one read store that owns its reads (select, search, count) and returns records declared beside it. Services, jobs and controllers depend on their interfaces and never write LINQ on that table's generic repository or `DbSet`. A business rule a query needs stays in the logic layer and is passed in as an argument; the data project names no business code. Other databases the system touches follow the same rule. A guard check fails on data access outside a table's repository. For a table not yet moved, search first and reuse an equivalent, or move it into one shared place.
- **The client follows the same hierarchy.** Every call to the server is one function per endpoint. Every server resource has one hook with its key from one key file, used by every screen that reads it. An answer's type is declared once. A page never calls the HTTP client or `fetch` itself and never writes its own query key. Once a resource has its hook, a guard check fails on a direct call or inline key for it elsewhere.
- **Logic is generic, written once.** Before writing a rule or calculation, search for where the system does the same kind of thing. Use it or make it generic: differences become parameters or data, such as a strategy chosen by a column. A second way is a finding with its work item. The spec names what was searched and what is reused; the report and the gate check it.

## Where a file lives
The authority split says which tier decides. This says which folder a file sits in: the same boundary drawn on disk.
- **One dependency direction between server projects**, as in Project values: Solution layout and allowed dependencies. A reference the other way is a defect. Every project is in the solution file.
- The domain layer depends on no screen framework, transport, database engine, search store, job runner or real-time library.
- If the project has a modular monolith, it moves one module at a time. Each module is a contracts project plus an implementation project over its own schema, reached only through its contracts, in process, with the shared kernel under all of them. An HTTP boundary between modules needs a measured reason and the lead's word. No database key joins two modules' tables: an id from a request is checked at the door, a delete is the owner's in-process event in the same transaction, and a scheduled job reports a row that names a missing one. A guard check holds this.
- A module counts as separated only when it is its own system. It references only its own projects, the kernel, the shared persistence base and other modules' contracts, owns its logic, entities, context and tables, and shares no save with another module. A read between modules is a contract call; a command that changes another module's state is an integration event, delivered reliably, each consumer applying an event's key once. Report a module's state with what still ties it, with counts. Moving code into new projects while every edge stays is not a separation.
- The solution's layout follows Project values: Solution layout and allowed dependencies.
- The client's folder holds everything the client builds or ships; the server's holds everything the server compiles or serves from its own assembly. Never server source in the client's folder, never a web asset among server classes. A web asset the server must ship stays in the client's folder and the project file references it as an embedded resource.
- A file in the wrong place is moved with `git mv`, never copied. Two copies diverge.
- The client's pages are laid out per the project's client layout (Project values: Solution layout and allowed dependencies). API request and answer types live in one shared types place. A guard check fails on a file outside its place.

## Nothing left unused after a change
- **A change removes everything it leaves unused, in the same change**: a column or table (through a migration, on every supported engine), an entity property, a DTO field, a method, a class, a test of removed behaviour, an endpoint, a permission, a setting, an unreleased error code, a page, a component, a hook, a CSS rule, a label string, a script, an image, any file. Search every use first, then delete it and everything that existed only for it. Rows the code stops reading are retired the seed's way.
- This needs no approval of its own. Unused code that **no** current change left behind is a finding: registered, and removed on approval.
- Every coder's report lists what it deleted. The gate checks the merged diff for it.

## Code quality standard
Every coder follows best practice and repeats nothing; the review and the gate check each line below.

**Design**
- One responsibility per class and per method. A method that needs section comments is split.
- Depend on interfaces registered in DI, never on a concrete class across layers. No `new` of a service, no static state that holds data between requests.
- A pattern only where it removes a real duplication or coupling.
- An interface stands at a boundary or where several implementations exist today, never "for later":
  - A **port** is an interface the logic layer declares for what it needs from outside it (a store, an outside system,
    the unit of work) and the data or adapter layer implements. One implementation is normal: the port is what keeps
    the logic layer free of the database and the network, and the layer guard holds it.
  - Several implementations that exist today (one connector per vendor, strategies chosen by data) share one interface.
  - Inside a layer a class is used directly: no interface for one class (`ICustomerService` for `CustomerService`),
    none added only so a test can mock it (a test mocks ports only), and none over what the platform already gives
    (`TimeProvider`, `ILogger<T>`, `IOptions<T>`, `IHttpClientFactory`).
- Async all the way, with the `CancellationToken` passed on. No `.Result`, `.Wait()` or `async void`.
- Composition over inheritance. No file is named for a kind rather than a responsibility (`Models`, `Types`, `Common`, `Helpers`, `Misc`, `Utils`): utilities are grouped by responsibility, and a business rule in a vaguely named helper is a defect. One test class per file, each test named for one behaviour; one client component per file, its props type beside it.

**Security** (on the server, for every endpoint and input)
- Every endpoint carries a permission, or is explicitly anonymous with a reason, and checks any scope the caller acts on.
- Every input is validated on the server, whatever the screen checked. Data access only through the ORM and parameters, never a SQL string built from input.
- No personal value, secret, token or connection string in a URL, a log line, an error to the caller or a test fixture. A decided audit-log exception, if any, is in Project values: Accepted risks.
- An uploaded file is checked for size, type and content, and never served back with a type the client chose.
- A resource is fetched by its id only together with the caller's right to it.
- The review names the web attack classes: cross-site scripting, request forgery, server-side request forgery, unsafe deserialisation and path traversal. Cross-origin access is narrow; cookies are Secure and HttpOnly with a chosen SameSite; TLS, the content security policy and the security headers are configured and tested.
- A secret or personal value also stays out of screenshots and the client bundle. Sensitive values are encrypted at rest and masked by default; revealing a personal value needs its permission and writes an audit line; a secret is never read back after it is set. An upload is stored under a name the server makes. Retention and deletion of personal data are set per class of data. A report never accepts query text from the browser.

**Usability** (every screen)
- Every action has its loading, empty, error and success state and, where they apply, retry, disabled and denied; nothing waits silently. A dashboard shows a failure or a gap in its data, never a plausible zero.
- Messages are clear sentences from the one label file, saying what happened and what to do, never a raw technical error. A second language would be a second label file, not a change to any screen.
- Keyboard reachable, every control labelled, contrast from the design tokens, text direction correct, the support matrix passed (Project values: Support matrix). One component serves one kind of control everywhere.

**Readability**
- Names say what a thing is, in the business's words. Comments say why, never what.
- No magic number or string: a setting when it may change per environment, a named constant otherwise.
- Small functions, early returns, no dead branches. A warning is fixed, not suppressed, unless the suppression says why.
- No commented-out code, debug print, temporary bypass or invented production data is committed.

**Testing**
- Every change carries a test at the layer that owns the rule, shown failing before the change (fail-first). A defect gets a test that reproduces it; a race is proven before it is fixed.
- The suite holds API contract tests (status map, envelope, errors, authorization, paging, idempotency, the fields banned on the wire), security tests (access without the right, injection, uploads, secrets, leakage), end-to-end journeys, and client tests of every state and of the keyboard.
- Deterministic: no real sleeps or wall-clock bounds. A test that fails under load is a finding, not a rerun. A test file whose test-runner process never started ran nothing, so the gate runs it once more.
- Before a lane is done, its affected server test classes, the type check and the client test files its change reaches pass, with counts before and after. The gate runs the selection for the changed area; CHECK runs all (Project values: Check commands).
- After a change to a shared rule (a setting, a reference code, a permission), the business journeys it can reach are rerun with several users and scopes, then the regression scenarios.
