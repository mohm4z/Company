---
name: lld
description: Author or revise a Low Level Design document of one the project piece — an endpoint, a feature, a background job, a screen or a module's internals — down to types, tables, routes, errors, sequences, states and tests, as a local file under the project's Docs folder, every name checked against the code. Use when asked to write, update or review an LLD or a detailed technical design. Not for answering how something works, a lane's spec, or writing the code.
---

# the project LLD

An LLD answers, for one piece, **which types, tables, routes, rules and tests make it work, in what order, and what
happens when something fails** — precise enough that a coder could build or review it without asking. Above it sits the
HLD (the `hld` skill): the LLD cites the HLD section it refines, or says that no approved HLD covers it and names the
nearest authoritative design source instead. This file is the method; it copies no rule, and names the `CLAUDE.md`
section where a rule governs a step — that section wins.

**An LLD is not a lane's spec.** A lane's `SPEC.md` belongs to «The pipeline» (the `spec-feature` skill). An LLD documents a
piece as built, or designs one before its row is planned; a lane may cite it. A request that is really «build this»
goes to the pipeline, not to this skill.

## 1. Settle the brief

| Decision | Options (default first) |
|---|---|
| **Piece** | an endpoint (`VERB /api/...`) · a feature (one register row or story) · a job · a screen · a module's internals |
| **Tense** | *as-built* — the code at a named commit · *to-be* — a design for a row not built yet |
| **Depth** | the full template · only the sections the reader named (the rest say «not covered — why») |

What the request leaves open, and every conflict the piece has with another page, scenario, contract or test, is asked
or reported as «Ask when anything is unclear» says — whenever it turns up, not only at the start.

**A *to-be* LLD starts from its story.** Read the row's story, its acceptance criteria and its decision notes first, and
date them, as «Before a row is worked, its story says whether it is still true» says; a later-scope story is out of
scope and stops the LLD. Each new element then carries two separate statuses: **approval** (in the story or row /
approved by the lead on <date> / proposed — waiting) and **implementation** (built / not built). Only approved elements
form the design the coder builds; a proposal stays in «Open questions and proposals» with its cost («No enhancement
without the lead's approval»).

**Output** — a file on this PC: `<root>/the project\Docs\Architecture\LLD\<Module>\<Piece>-LLD-v<N>.md`
(`<Piece>` in English, kebab-case; the folder created when missing). Pin the commit (`git rev-parse --short HEAD`) and note uncommitted changes under the
paths read. A version is never overwritten; the next is `v<N+1>`, with a change-log line.

## 2. Gather the facts — follow the execution, from its real entry point

The `hld` skill's `references/sources.md` maps each kind of fact to its file and lists the files never opened. Start
where the piece starts, and write down each hop with its `path:line` as you go:

| Piece | Entry point, then follow |
|---|---|
| endpoint | the host pipeline first — `backend/Host/Project.Api/Program.cs` middleware order and `backend/Host/Project.Api/Middleware/` (what can answer before the action: the port header, authorization, the queued author, idempotency, rate limiting, the exception mapping) — then the action's metadata (route, verb, permission, binding source of each parameter, defaults, nullability), the action, its service, repositories, the serializer's output, the client's decoder |
| job | `backend/Modules/BackgroundJobs/Project.BackgroundJobs.Infrastructure/JobSchedule.cs` (or the enqueue call) → the job class → the contracts it calls |
| screen | `frontend/project-web/src/app/router.tsx` → the page → its hooks in `shared/api/<resource>.ts` → the endpoints → back to the endpoint row above |
| module internals | its registration file (from `Program.cs`) → each registered service → its contract interface |
| feature | list its entry points first — every endpoint, job and screen its story or row names, or the code shows — then follow each by its row above; the scenarios join them |

**How deep, as-built**: every middleware is listed with one line — whether it can answer or change this route, read from
its own file; only those that can are followed further. One that was not examined is a row «not examined» in the
document, not a silent omission. Read a large file by line ranges, not whole.

Then, for every piece: every table touched and the transaction owner; every outside port, job, event, cache key and
setting key; every outcome — each status, **including the ones middleware produces before the action**, each media type
(JSON envelope, `204`, a file stream), each error from the catalogue, each refusal flag the screen reads; the client's
invalidation after a write; and the tests that already cover it (search the test projects for the controller, the
service, the error codes).

More than about fifteen files go to one Explore or Sonnet sub-agent, chosen and briefed as «Workers» says, with the file
list and the never-opened list, returning hops with `path:line`. Read the decisive lines yourself.

## 3. Write

Use `assets/lld-template.md`. What makes a the project LLD good:

- **Names exactly as the code spells them**, in backticks, so the lint can prove each one; a name not in the code yet is
  `` `Name` (new) `` whatever its approval (the tables record approval), another product's `` `Name` (external) ``, a
  removed one `` `Name` (historical) ``. In *as-built*, a file with uncommitted changes is read as committed
  (`git show HEAD:<path>`), or the claim says it describes the uncommitted file.
- **The contract per outcome**: for each status — the condition, who produces it (middleware or action), the media type,
  the body shape (the envelope of «API responses», an empty `204`, a binary stream with its headers), the catalogue
  error. Request fields with their binding source, type, required, default and range; paging and its ceiling;
  idempotency; the concurrency token; compatibility with the existing client — or «none» said out loud.
- **Scenarios carry ids** (`S1`, `S2` …). Each sequence diagram (Mermaid sequenceDiagram, participants the real
  classes) is one scenario — the happy path and at least one failure — and each rule row, state transition and test row
  names the scenario it belongs to.
- **State transitions are executable**: from, to, trigger, the guard evaluated (`path:line`), who may, what commits in the
  same transaction, the side effects, the refused outcome, what a retry does, the test. A state the workflow engine owns
  cites the workflow definition and its version, never redrawn as the feature's own.
- **Rules are located, not restated**: each business rule names the one class that enforces it and its test; a rule
  found only in the client, or in two places, is a finding, not a design.
- **Reuse and cleanup are visible** — what was searched for and reused, what a *to-be* design deletes («Reuse is
  proved», «Nothing left unused after a change»).
- **What runs together and what waits**, the transaction boundary and the duplicate request («Independent work runs
  together», «A request happens more than once»).
- **Every new file has its place in the layout** of «Where a file lives» (`.factory/rules-details/design-and-reuse.md`): a *to-be* design
  names, for each type it adds or moves, its module, its project (`.Contracts`, `.Domain`, `.Application`, `.Infrastructure`)
  and its feature folder; a call into another module goes through that module's `.Contracts` — a read as a call, a command as
  an integration event through the outbox. A design that adds a reference to `Project.Logic`, `Project.Data` or another module's
  implementation is a finding. In *as-built*, a module not yet cut says what still ties it, with counts.
- **Tests by layer**, existing ones by class and method; for *to-be*, the one that must fail first.
- **Diagrams** carry a visible caption `*Figure <n> — <title>. Key: … .*`; no value from a configuration file, no secret,
  no personal data, no host address; words, language and digits as «the project's words» and «Answers» say.

## 4. Verify — three separate checks, each reported on its own

1. **Reference lint** — the `hld` skill's `scripts/check_refs.py <document.md> --repo <repository root>` (run with
   `python -I`; who runs a command is «Workers»; `--final` only for an Accepted document, as the `hld` skill says). It
   proves the names exist, not that the statements are true. Then every diagram is rendered with `mmdc`, as the `hld`
   skill's step 4 says; a chart that fails is a defect of the document.
2. **Claim review** — each outcome, rule location, transition guard and test claim is checked against the line it cites;
   every acceptance criterion maps to a scenario and a test in the trace table; every error in the contract appears in a
   scenario.
3. **Reader test** — a fresh Sonnet sub-agent gets only the document (the whole of it, read in line ranges if its tools
   cut long files) and five questions a coder or reviewer would ask
   (what status does X return when Y; which class decides Z; what happens on a double submit; which test proves W; what
   the screen shows while loading). Claude checks each answer against the code. A question the document failed is a
   gap: fix the document, then ask a fresh sub-agent that question again — the check passes only when it does.

The claim review is written down as the template's claim ledger — claim, evidence cited, verdict — so its counts are
counted, not estimated. The three results describe the delivered version: the lint runs again after the last edit, and
a claim edited after its review is reviewed again.

**A review-only request** (an existing LLD) runs this step on that document and reports; it writes a new version only
when asked. **A question asked and answered while writing** is a dated «Q → A» line in §14, and its answer is applied
where it belongs.

A second opinion from Codex, and what may reach any outside model, are «The pipeline» and «Claude decides and verifies
every other model»; Codex's balance is small, so it argues an LLD only when the lead asks.

## 5. Answer

As «Answers» says, the three checks each on its own line, every `UNVERIFIED` line in the format of «When rules
conflict…». A finding the LLD uncovered is reported; registering it is the separate step of «Every task is registered
first».

## Files

| File | Read it when |
|---|---|
| `assets/lld-template.md` | writing |
| the `hld` skill's `references/sources.md` | gathering the facts, and the files never opened |
| the `hld` skill's `assets/adr-template.md` | a design choice needs its own record |
| the `hld` skill's `references/standards.md` | what each viewpoint borrows and its licence |
| the `hld` skill's `scripts/check_refs.py` | step 4 |
