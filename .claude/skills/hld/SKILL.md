---
name: hld
description: Author or revise a High Level Design document of the project — the platform, one business system or one module — as a local file under the project's Docs folder, every statement traced to the code or a decision. Use when asked to write, update or review an HLD, an architecture blueprint or a solution architecture document. Not for a quick question about how something works, a single diagram, or code changes.
---

# the project HLD

An HLD answers, for one scope, **what the parts are, who owns what, how they talk, where they run and why** — and stops
before classes, columns and endpoints, which are the `lld` skill's. This file is the method. It copies no rule: where a
rule governs a step, the step names the section of the repository's `CLAUDE.md` that holds it, and that section wins.

## 1. Settle the brief

| Decision | Options (default first) |
|---|---|
| **Scope** | one module (its Azure row) · one business system · the whole platform |
| **Tense** | *as-built* — what the code does at a named commit · *target* — where it is going |
| **Variant** | *internal* — `assets/hld-template.md`, Markdown, for the team · *ea* — `assets/ea-blueprint-outline.md`, Word, for an architecture board |
| **Reader** | developers · the lead · an architecture board · operations — it sets the depth, never the facts |

Take each from the request. What it leaves open, and any conflict the scope has with another system, page, scenario or
technical part, is asked or reported as «Ask when anything is unclear» says — again whenever a new one turns up while
writing, not only at the start. Each answer is recorded in the document's «Decisions» or «Open items» with its date.

**The baseline of an *ea* document** is the newest blueprint **of the same system** under
`<root>/the project\Docs\` (each system has its own `Blueprint` folder; list the versions, never assume V1). When
the scope has no blueprint of its own, or the newest version is not obviously the accepted one, ask which to follow. Its
headings, columns and styles are kept; **its content is not carried over** — every carried line is re-checked or removed.

**Output** — a file on this PC, never a cloud document («Nothing needs the internet»):
`<root>/the project\Docs\Architecture\HLD\<Scope>-HLD-v<N>.md` (and `.docx` for *ea*), the folder created
when missing. A version is never overwritten: the next one is `v<N+1>`, with a change-log line. A section that does not
fit the scope (a module with no schema of its own, no deployment of its own) stays and says so — that absence is itself
a fact the reader needs; a source that gives no date or author is written «not dated in the sources read».

## 2. Gather the facts — what the code does first, summaries second

`references/sources.md` maps each section to the files that hold its facts.

1. **Pin the revision.** Record the commit (`git rev-parse --short HEAD`) and whether the worktree has changes under the
   paths read (`git status --short -- <paths>`). An *as-built* document describes that commit: a file with uncommitted
   changes is read as committed (`git show HEAD:<path>`), or the claim says it describes the uncommitted file.
2. **Inventory the real edges before reading any summary**: the host's composition (`backend/Host/Project.Api/Program.cs` —
   each `AddProject…` call, followed to its registration file), the project references (`Project.slnx`, each `.csproj`), the
   middleware order, the module schemas (`OwnedSchema`) and the boundary tests. Then read `docs/ARCHITECTURE.md` and
   `docs/DOMAIN-BOUNDARIES.md` against that inventory.
3. **Three columns, never merged.** For every part: what is **built** (the inventory), what is **approved** (the lead's
   recorded decisions: `CLAUDE.md` and `.factory/rules-details/` by section name, the register's rows), and the
   **transitional exceptions** between the two (an edge kept «until its module moves»), each with its owner row and the
   condition that retires it.
4. **A source that disagrees with the code is a finding**, written under «Risks and open items» with both citations — the
   HLD never quietly corrects a stale document, and never drops what the code does because a summary omits it.

A wide read (a whole module, many projects) goes to one Explore or Sonnet sub-agent, chosen and briefed as «Workers»
says — the scope, the file list, the files it must not open (every `appsettings*.json`, `*.lic`, `.env*`), and the order
to return facts with their `path:line`, never prose. Read the lines that carry a decision yourself.

**What the HLD never invents**: a decision nobody took, a number nobody measured, a boundary the code and the decisions
do not show. A gap is `[NEEDS CLARIFICATION: …]`; a choice the HLD would like to make is listed under «Proposed
decisions» and waits («No enhancement without the lead's approval»).

## 3. Write

Follow the variant's template. What makes a the project HLD good:

- **Every statement has its source** — `path`, `path:line`, an Azure row, a decision's date — and its status: *built*,
  *approved, not built*, or *proposed* (not approved).
- **C4, one abstraction per diagram** (c4model.com): the context diagram shows the people and the outside systems around
  the project; the container diagram shows what runs or stores data separately — the API (which also serves the client's files),
  the browser client, Oracle as one database container (the schemas the scope owns named inside it), Redis, Kafka,
  Elasticsearch, the mock — each arrow a verb and its technology. **A module is a component inside the API container**
  and is drawn only in a component diagram of that container; a schema or a tool is never a component, it is the store
  or container the component uses. Hangfire runs inside the API process: its jobs are components, its store is in Oracle.
  Deployment (Kubernetes objects, environments) is its own diagram — never mixed into the logical ones.
- **Diagrams are Mermaid** (flowchart, sequenceDiagram), at most about fifteen boxes each, and every diagram has a
  **visible caption** under it: `*Figure <n> — <title>. Key: <shapes and line styles>.*` Mermaid comments are invisible
  and never carry the title or the key.
- **Modules as the layout draws them** («Where a file lives», `.factory/rules-details/design-and-reuse.md`): the component view shows
  each module with its own data, reached only through its `.Contracts`; a read between modules is a call, a command is an
  integration event through the outbox and the broker. A module is drawn as separated only when it references no
  `Project.Logic`, no `Project.Data` and no other module's implementation; one that still does is drawn with those edges and
  their counts, its status *proposed* or *approved, not built* for the cut.
- **Concerns → views**: one table, each reader's concern and the section that answers it; an unanswered concern is a gap.
- **Quality goals are scenarios**, not adjectives: the stimulus, the environment (load, data volume, which environment),
  the response measure with its threshold, the mechanism, the evidence and its date, the owner. A value from «The
  numbers» keeps the status that section gives it; an objective nobody approved is an open item, never a guess.
- **Continuity is owned**: for each failure, what keeps working, who restores it (the project or which team, as «What the project owns
  in operations» says), and how anyone knows it recovered.
- **Decisions are an index**: the decision, its date, who took it, the Azure row, its consequence; a decision that needs
  its reasoning gets an ADR from `assets/adr-template.md`.
- **Words, language and digits** follow «the project's words» and «Answers». No credential, connection string, host address or
  personal value appears in any view («Built once, configured per environment»).

## 4. Verify — three separate checks, each reported on its own

1. **Reference lint** — `scripts/check_refs.py <document.md> --repo <repository root>` (run with `python -I`); add
   `--final` only when the document is to be marked Accepted. A question that blocks acceptance stays a
   `[NEEDS CLARIFICATION: …]` marker, so the final lint refuses it; only a non-blocking open item moves to «Risks and
   open items». It proves only that every cited path, type, table, route and `path:line` exists; mark a name not in the
   code yet `` `Name` (new) `` — whatever its approval, which the tables record — another product's `` `Name` (external) ``,
   a removed one `` `Name` (historical) ``. Who runs a
   command is «Workers»; a lookup that could not run is `UNVERIFIED`, never «absent».
   **Then every diagram is rendered** with Mermaid CLI into a scratch folder — `mmdc -p <config> -i <document.md> -o
   <scratch>/<document>.md`, where `<config>` is a one-line Puppeteer file `{"executablePath": "<the PC's own Chrome or
   Edge>"}`, because the CLI's own browser download is not run on this PC. A chart that fails is a defect of the
   document; one rendered figure is looked at as an image; a PC without `mmdc` reports
   `UNVERIFIED — diagram render — mmdc not installed — the Mermaid source`.
2. **Claim review** — every consequential claim (an ownership, an edge, a failure behaviour, a status, a number) is
   checked against the declaration, the test or the decision it cites: the claim, its evidence, the verdict. Done by
   Claude, or by a Sonnet sub-agent briefed with the claim list and the cited files only, then spot-checked.
3. **Reader test** — a fresh Sonnet sub-agent gets only the document — the whole of it, told to read it in line ranges
   when its tools cut long files — and five questions its reader would ask. It measures
   whether the document *answers*; Claude then checks each answer against the code, so a fluent wrong answer is caught.
   A failed question is a gap: fix the document, then ask a fresh sub-agent that question again.

The claim review is written down as the template's claim ledger (claim, evidence, verdict), so its counts are counted.
The three results describe the delivered version: the lint runs again after the last edit, and a claim edited after
its review is reviewed again.

**A review-only request** (an existing HLD) runs this step on that document and reports; it writes a new version only
when asked.

A second opinion from Codex, and what may reach any outside model, are «The pipeline» and «Claude decides and verifies
every other model»; Codex's balance is small, so it argues a document only when the lead asks.

**The Word file** (*ea*): built with the `docx` skill from the verified Markdown, then checked **as the delivered file** —
headings against the outline, every figure present and readable, nothing left from the baseline. Each figure is the
PNG `mmdc` renders from the verified Markdown (as in step 4, with `-s 2` for print). A diagram that cannot
be rendered to an image on this PC goes in as a labelled table of its elements and relations, with the Mermaid source in
an appendix, and is reported `UNVERIFIED — diagram render — <why> — <the table that stands in>`.

## 5. Answer

As «Answers» says, with the three checks' results each on its own line and every `UNVERIFIED` line in the format «When
rules conflict…» defines. Reading the register (`Boards show`) is part of gathering; **registering** a finding the
HLD uncovered is a separate step under «Every task is registered first», never done silently by this skill.

## Files

| File | Read it when |
|---|---|
| `assets/hld-template.md` | writing the *internal* variant |
| `assets/ea-blueprint-outline.md` | writing the *ea* variant |
| `assets/adr-template.md` | a decision needs its own record |
| `references/sources.md` | gathering the facts — which file answers which section (the `lld` skill reads it too) |
| `references/standards.md` | what is borrowed from arc42, C4, ISO/IEC/IEEE 42010, MADR, IEEE 1016, and their licences |
| `scripts/check_refs.py` | step 4 — run it; its header says what it proves and what it never opens |
