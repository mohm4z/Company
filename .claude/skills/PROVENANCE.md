# The skills in this folder — where each came from

**Today: 51 skills in this folder.** The tables below are the record of how each came in; a row marked «since removed» is no longer here.

**Later on 2026-11-13, ten of the thirty-two left this folder.** A description is loaded at every session's start and at
every sub-agent's start, whether the skill is used or not, and ten of them had never been called by the work here: that
was 1,212 of the 4,293 tokens, paid again at every agent start of a ten-lane run. the lead's decision: **two deleted,
eight archived.** `docs` and `web-artifacts-builder` were deleted outright, because both end in something published to
claude.ai and «Nothing needs the internet» makes every deliverable a file on the developer's PC. The other eight moved to
`.factory/tools/skills-archive/`, which Claude Code does not read — they still travel with the clone and cost nothing, and its
`README.md` gives each one's cost and when it would be worth bringing back. **22 are loaded now, 3,081 tokens.** The
tables below describe the folder as it was before that move; the eight archived ones are marked in it.

the lead, 2026-11-13: every skill the work uses lives here, in the repository, so a clone brings all of them to any
developer's PC. Before that day only the project's own five were here; the other twenty-one were on one PC — eight installed by
hand into `%USERPROFILE%\.claude\skills`, thirteen delivered by Claude's own account sync — and a new PC had none of them
unless its developer happened to have the same account. They were copied in on 2026-11-13, each with its licence file
where it had one, and the eight hand-installed copies were then deleted from that PC so one copy exists and everyone
reads the same one.

Two things this folder does not decide: a skill's own content is its author's, not the project's, and `.factory/tools/dev-pc/dev-pc.manifest.json`
holds the tools (winget, .NET, npm) that a new PC needs — skills are here, tools are there.

## the project's own — written here, nobody else's

| Skill | Size | What it is |
|---|---|---|
| `schema-change` | 8 KB | a table, column or index, step by step, on Oracle |
| `react-rtl-screen` | 8 KB | the Arabic right-to-left React screens of `frontend/project-web` |
| `hld` | 54 KB | a High Level Design of the platform, a business system or a module, as a local file under `Docs`, every name checked by its `scripts/check_refs.py` |
| `lld` | 18 KB | a Low Level Design of one endpoint, job, screen, feature or module's internals, read with the `hld` skill's source map and checker |

## Copied in on 2026-11-13 — Apache-2.0, the licence file carried beside each one

Each of these has its own `LICENSE.txt` in its folder, which Apache-2.0 requires to travel with the copy. Six were
installed by hand on the development PC and five came from the account's sync; the licence text is what identifies them,
and none was verified against its upstream repository, so «from Anthropic's public skills repository» is read off that
licence, not confirmed from the source.

| Skill | Size | Used for |
|---|---|---|
| `canvas-design` — **archived** | 5664 KB | posters and static visual design (`.png`, `.pdf`) |
| `pptx` | 1288 KB | PowerPoint files, read and written |
| `docx` | 1250 KB | Word files, read and written |
| `xlsx` | 1240 KB | spreadsheets, read and written |
| `skill-creator` | 288 KB | writing, editing and evaluating a skill |
| `theme-factory` — **archived** | 154 KB | styling an artifact with a theme |
| `mcp-builder` — **archived** | 145 KB | building an MCP server |
| `pdf` | 89 KB | PDF files, including forms and OCR |
| `web-artifacts-builder` — **deleted** | 52 KB | multi-component HTML artifacts — **forbidden here** («Nothing needs the internet»: nothing is published to claude.ai), kept only because it was on the PC |
| `webapp-testing` | 32 KB | Playwright against the running client; the gate's render step |
| `brand-guidelines` — **archived** | 16 KB | Anthropic's own brand colours and type — nothing of the project's |

## Copied in on 2026-11-13 — no licence stated

the lead's decision of 2026-11-13, asked and answered in chat: copy them anyway and record what is known. Nothing here
states a licence, so none of it may be redistributed outside this repository, and two of them have no known source at
all. Eight are Anthropic's own, delivered through the developer's Claude account rather than downloaded.

Not in this repository: `deep-research` and `explainer-graphic`. Their rows below describe the kit; neither states a
licence, and this repository is public, so their files were left out when the kit was copied in.

| Skill | Size | Source | Used for |
|---|---|---|---|
| `ui-ux-pro-max` — **since removed** | 3852 KB | unknown — installed by hand, no licence, no author named | the client's design work: styles, palettes, font pairings, UX rules |
| `google-workspace` — **archived** | 232 KB | the Claude account's sync | Google Docs, Sheets and Slides — the project uses none of them |
| `morning` — **archived** | 48 KB | the Claude account's sync | the morning brief — nothing of the project's |
| `deep-research` | 32 KB | the Claude account's sync | research across many sources into one report (it wrote `Docs/reports/Claude Code skills and dev tools.md`) |
| `computer-use` — **archived** | 20 KB | the Claude account's sync | driving an app on the PC through screenshots |
| `built-in-browser` — **since removed** | 12 KB | the Claude account's sync | the browser pane inside the Claude app — the gate's render step |
| `chrome-browser` — **since removed** | 12 KB | the Claude account's sync | the developer's own Chrome through the extension |
| `import-memory` — **archived** | 12 KB | the Claude account's sync | importing a memory export — nothing of the project's |
| `explainer-graphic` | 8 KB | unknown — installed by hand, no licence, no author named | **required by `CLAUDE.md` «Answers»**: the one graphic of an answer that explains a mechanism |
| `docs` — **deleted** | 4 KB | the Claude account's sync | the Claude Docs connector — **forbidden here** («Nothing needs the internet») |

## Downloaded, read and amended on 2026-11-13 — six of ten

Ten were looked for; four were refused after their files were read, and six came in. Each was read file by file before it
was copied (Snyk's study of 3,984 published skills found 13.4 % with a critical issue and 76 malicious, so none is
installed unread), each carries its `LICENSE.txt`, and each one's `SKILL.md` now **opens with «the project's amendments»** —
what of it does not apply here, and which rule wins. Three of the six were cut down, which their licences allow and the
amendment states.

| Skill | Size | From | Licence | What it adds |
|---|---|---|---|---|
| `fp-check` | 68 KB | Trail of Bits | CC BY-SA 4.0 | the written method the refute stage had none of: a 13-item false-positive checklist, six gates, «am I inventing this?» |
| `analyzing-dotnet-performance` | 64 KB | Microsoft `dotnet/skills` | MIT | about fifty .NET anti-patterns — async, allocations, strings, LINQ, regex, I/O — found by read-only greps |
| `systematic-debugging` | 36 KB | `superpowers` | MIT | root cause before any fix, in four phases, and stop and question the design after three failed fixes |
| `optimizing-ef-core-queries` | 28 KB | Microsoft `dotnet/skills` | MIT | EF Core review: N+1, `Include` blow-up, hidden `SaveChanges`, keyset paging, `DbContext` overlap |
| `csharp-refactoring` | 24 KB | Microsoft `dotnet/skills` | MIT | a refactor that cannot change behaviour: classify the operation first, edit by symbol, never by text |
| `verification-before-completion` | 8 KB | `superpowers` | MIT | no claim of «done» without the command that proves it, run fresh, its output read |

**Refused, each for a stated reason** — the review is why they are not here:

| Refused | Why |
|---|---|
| `dotnet-webapi` | it mandates RFC 7807 problem details, maps framework exceptions to statuses and returns `TypedResults` — every one of those contradicts «Errors» and «API responses», which the project enforces with its own tests |
| `csharp-expert` | a router whose fallback is to tell the developer to register a remote plugin marketplace, and which instructs the agent not to explain its own routing |
| `dotnet-trace-collect` | its method is downloading profilers (`curl` from `aka.ms`, `dotnet tool install`, a container image), with `sudo` and privileged containers — «Nothing needs the internet» and the non-root rule both refuse it |
| `differential-review` | four fifths of it is Solidity and smart contracts, it checks out a baseline commit over the working tree, and it writes its report to the Desktop when the repository write fails |
| `playwright-cli`, `insecure-defaults` | they do not exist: the research report named both, and neither is in the repository it named — `microsoft/playwright-mcp` holds no skill at all |
| everything else in those repositories | `dotnet/skills` alone holds 116 skills and Trail of Bits 99; a skill's description sits in context in every session, so only what this stack uses comes in |

## What a new PC still needs, and what it gets twice

- **Nothing to install for a skill**: the folder arrives with the clone and Claude Code reads `.claude/skills/` at a
  session's start, once the developer accepts the folder as trusted.
- **The thirteen that came from the account arrive twice**: the account keeps syncing its own copy into
  `%USERPROFILE%\.claude\skills\synced\`, so a developer signed in to an account that has them sees each one twice — once
  as the account's and once as this folder's. Only this folder's copy is the same for everybody.
- **A personal copy wins over this folder's.** A skill of the same name in `%USERPROFILE%\.claude\skills` shadows the one
  here, which is why the eight were deleted from the development PC after the copy. A developer who installs one by hand
  again is reading his own copy, not the project's.
- **Two of these are forbidden by the project's own rules** and are kept only because they were on the PC: `web-artifacts-builder`
  and `docs` both end in something published to claude.ai, and «Nothing needs the internet» says every deliverable is a
  file on the developer's PC. They are never to be used here.
