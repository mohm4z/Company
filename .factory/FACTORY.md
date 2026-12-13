# The factory — an AI development team inside the product's repository

The factory is five things copied once into the root of the product's repository and committed there: `CLAUDE.md`,
`AGENTS.md`, `.factory/PROJECT-VALUES.md`, `.claude/` and `.factory/` (with `.azuredevops/` on Azure DevOps). From then on every
Claude session opened in a clone of the product (the lead's and each developer's) loads the rules (`CLAUDE.md`, and the
code rules `.claude/rules/code-rules.md` once a code file is read), the agents and skills (`.claude/`), the two guards (`.claude/settings.json`) and the `factory` command (`.factory/tools/bin`). There is no
second repository and nothing to install as a plugin. The PC setup and the daily cycle are `.factory/docs/dev-cycle.md`.

```
<product>/
├── CLAUDE.md                  the rules every session needs: how work is done; the Answer language row
├── AGENTS.md                  rules for Codex and other agents: read CLAUDE.md and the code rules, their role, what they never do
├── .factory/PROJECT-VALUES.md     the «Project values» table, the product's to fill; the rules cite its rows by name
├── .claude/                   what Claude Code loads by itself from the project's root
│   ├── settings.json          wires the two guards (prompt guard, command guard) as hooks; the project-lsp plugin
│   ├── agents/                11 agents, one file each
│   ├── skills/<name>/SKILL.md 51 skills, one folder each
│   └── rules/                 8 path rules: loaded only when a matching file is touched; code-rules.md is the code
│                              sections of the rules (design, data, contract, runtime, authority, outside systems)
├── .azuredevops/              pull_request_template.md: Azure DevOps fills every new pull request's description from it
└── .factory/                  everything else of the factory, in one folder
    ├── FACTORY.md             this file
    ├── .gitattributes         line endings inside .factory only
    ├── rules-details/         9 files: each rules section's full text («Details:» points here; not .claude/rules/)
    │   └── code/              the project's own area files, one per area of its code; the kit ships its README only
    ├── docs/
    │   └── team-rules.md      dev-cycle.md
    ├── tools/
    │   ├── hooks/             prompt_guard.py, command_guard.py (+ run.py and kit-hooks.json, which doctor checks)
    │   ├── guards/            command-rules.json, blocked-words.txt (the project's, step 4) and its example, catalogue/ (guard-test catalogue)
    │   ├── factory/           the task engine (claim, start, verify, evidence, test-select, spec-check, publish …)
    │   ├── bin/               factory, factory.cmd — the engine's command
    │   ├── dev-pc/            dev-pc.manifest.json — the tools and settings `factory doctor` checks
    │   ├── claude-marketplace/ project-lsp — the C# and TypeScript language servers
    │   ├── skills-archive/    skills kept out of the session's reach
    │   └── db/                Add-Migration.ps1 — regenerate the database create files for both engines
    └── tests/                 engine/ (the engine's tests), hooks/ (guard and token-probe checks)
```

## Adding the factory to a product (once)

**One pass: `factory init`.** Once the files are copied (step 2), the lead says «جهّز المشروع» (set up the project) to
Claude in the clone: the `project-setup` skill sets the lead's PC up first if it is not (the `pc-setup` skill), then runs
`factory init` itself and walks the lead through each ✗, one question at a time. By hand, the lead runs `factory init`: a dry run that changes nothing and prints one numbered checklist, ✓ done or ✗ with the step
left. It checks the steps below in order, with the lead's token: the copy, «Project values» (it names each row still empty),
the command guard's values, the project's blocked words, the path rules, `factory.json`, the token's scopes, the repository and its main branches, the
branch policies, branch security, the process, the team and its members, the current sprint and its branch, and last
`factory doctor` on this PC. `factory init --apply` then sets, through Azure's API, what is not already right: the branch
policies of step 1 (the lead as required reviewer, his own vote counting; linked work items; resolved comments; the kit's
merge types) and the process of step 7. Branch security is read and reported, never changed. What only the lead can do (create
the repository, fill a row, add a member) stays a ✗ line with the exact step, and the next run checks it again. A second
run changes nothing that is right. The steps below are the same work by hand.

**The lead's token.** Its scopes are the lead's list of the one list (`.factory/tools/dev-pc/dev-pc.manifest.json`
«tokenScopes», read by `factory scopes`, `factory init` and `factory doctor`), ticked when the token is made (User settings →
Personal access tokens → New Token → Custom defined):

Token scopes, lead: **Code: Read, write, & manage** · **Work Items: Read & write** · **Project and Team: Read** · **Identity: Read** · **Process: Read, write, & manage** · **Security: Read & manage**

`factory init`'s token step probes each live, one line each: ✓, or ✗ with its name and the fix «Edit the token in Azure,
tick <scope>, Save; the token itself does not change»; init is not done while one is ✗. `factory scopes --role lead` is
the same probe alone.

**The team.** The roster is the Azure team's members: the team `factory.json` names (`"team"`), else the project's default
team. It is read through the current sprint's capacities (the Work Items scope answers them), else the team's members API;
`factory init`'s team step and `factory team` read it the same way. The PC registry is one Task, «Team PCs», tagged
`factory-pcs`: one line per person and PC, «<display name> — <COMPUTERNAME> — ready — <date>, kit <commit>», written by
`factory doctor` on a PC with no FAIL. `factory team` reads both.

**Who and where.** The person is the Azure identity of the token, and the PC is the computer's own name (`COMPUTERNAME`;
`FACTORY_PC` overrides it); neither is ever asked, and `factory whoami` prints both. The clone stays wherever it was cloned:
lanes and sessions go to `<clone>-work` beside it (`FACTORY_PCS` overrides it). A claim holds «<display name> — <pc>» in
Custom.FactoryClaimPC; `tools/factory/claims.py` says how it is matched and how a claim from before (a bare PC name) is honoured.
A task runs in the developer's own session (desktop app or CLI): `factory start` makes its worktree `<clone>-work\<pc>\wt\<id>`
and its binding, and the session works on it; `factory resume <id>` takes it into any other session. The guard
(`command_guard.py`) judges a write by the worktree it lands in, against that task's paths and code gate, and refuses any other
write in the clone while the session works on a task (dev-cycle.md §3).

1. **Branches and policies.** First, because the lead's merge reads them. The repository comes before it: the lead creates
   it in Azure Repos with its main branch. The lead decides the branches: the main
   branches («Project values: Main branches», and factory.json `release.targets`, steps 3 and 6), and the
   integration branch pattern, for example `sprint/` (Project values: Integration branch). Then, in Azure Repos (Project
   settings → Repos → Repositories → the repository → Policies, or Repos → Branches → the branch's «…» → Branch policies):
   - **Each main branch**: «Automatically included reviewers» with the lead, required; «Check for linked work items»,
     required; «Check for comment resolution», required; «Limit merge types» set to «Basic merge (no fast-forward)» only.
     This is the kit's rule, not a project's choice: a basic merge keeps the sprint's commits as the main branch's
     ancestors; a squash would leave the main branch with commits the sprint's branch lacks, so the next release from it
     would meet its own changes as conflicts. `factory release-prs` only opens the release pull requests; the lead completes
     them, with a basic merge.
   - **The integration prefix** («Protect current and future branches matching a specified pattern», for example
     `sprint/*`): the same, with «Limit merge types» set to «Squash merge» and «Basic merge (no fast-forward)», no rebase.
     `factory merge` completes a task's pull request with a squash of exactly the head it checked, and refuses while any
     blocking policy is not approved; the lead's sync from the main branch (below, «Each sprint») is completed with a basic
     merge, so the main branch's commits become the integration branch's ancestors. A squash there would leave them
     outside it, and every later sync would meet them again as conflicts.
   - **Branch security** (Repos → Branches → «…» → Branch security), on each main branch and the integration prefix: no one
     is allowed «Bypass policies when pushing», «Bypass policies when completing pull requests» or «Force push»; a policy
     makes the branch take pull requests only.
   No build agent and no Azure pipeline: nothing here needs one (see «Accepted risk: no protected run» below).
   `factory doctor` reads these policies (read only) and names what is still missing on each branch; `factory init --apply`
   sets them. The merge types are the kit's: into `sprint/*`, a squash for a task and a basic merge from main; into a main
   branch, a basic merge only.
2. **Copy.** Copy `CLAUDE.md`, `AGENTS.md`, `.factory/PROJECT-VALUES.md`, `.claude/` (with `.claude/rules/code-rules.md`),
   `.azuredevops/` and `.factory/` into the product's root. Before copying, look for a file the product already has at the
   same path (usually `AGENTS.md`, `CLAUDE.md`, `.claude/settings.json`): merge it by hand instead of overwriting it.
3. **Project values.** Fill the table in `.factory/PROJECT-VALUES.md` (26 rows: stack, layout, environments, branches, tracker,
   lead, answer language, limits, policies). The rules cite these rows by name. `CLAUDE.md` «Project values» repeats the
   Answer language row, which every reply needs: write it the same in both; `factory init` names a difference.
4. **The guards' values.** In `.factory/tools/guards/command-rules.json`:
   - `top_level.allowed`: every entry at the top of the product's repository (a write that would add another is refused);
   - `secret_files.names`: the product's secret files (settings with real values, licences, `.env`);
   - `worker_writes.allowed_inside`: where a sub-agent may write (the worktrees folder).
   And the prompt guard's **blocked words**, the project's list, filled by the lead once: copy
   `.factory/tools/guards/blocked-words.example.txt` to `blocked-words.txt` beside it, replace its placeholders with the
   project's words (one per line; `!` starts an exception), save, and commit it. `factory init` shows «✓ blocked words: N
   listed», or ✗ with what is left (no word yet, the example's placeholders, a broken entry, not committed). Git tracks it:
   every PC gets it with the clone and each pull, and a later edit of the lead's reaches everyone on the next pull; no PC
   makes, opens or fills its own. Words are counted, never printed.
5. **Path rules.** In `.claude/rules/`, replace each file's example paths (`frontend/…`, `src/Orders/…`) with the product's. Keep each file's `Rules:` line: it names rules sections, never a number, and a kit test checks it. `code-rules.md` is the exception: it holds the code sections themselves, and its `paths:` cast a wide net on purpose; add the product's own code folders and file kinds, never remove one.
6. **The engine.** Write `factory.json` at the root (shape: `.factory/tests/engine/fixtures/factory.json`): its `reviewer` block names the
   second-family reviewer's model and effort for `factory argue` and `factory hunt` (`factory init` shows a `✗` until both
   are set: every PC's setup pings the reviewer with them); `verify` may add `typecheck`, `lint`
   (`{"command", "baseline"}` for the ESLint count ratchet), `client_build` and `vuln` (`[{"command", "fail_when",
   "environments"}]`); the client test command carries its worker bound and may write a JSON report to `{report}`;
   `generated` lists the generated files a merge never resolves by hand; `release.targets` lists the main branches
   `factory release-prs` opens pull requests to, in order (a task never starts from one); `branches.integration` names
   the branch tasks start from and merge into, `"sprint/{sprint}"` by default in the shape, where `{sprint}` is the
   number ending the current iteration's name («Sprint 07» → `sprint/07`); `branches.kinds` renames a task branch's
   kind per item type (default `task`, `bug`, `story`, `enhancement`: Project values: Task branch pattern); `team` names
   the Azure team whose members are the roster (default: the project's default team). The reader refuses an unknown top-level key (a key starting with
   `_` is a comment) and `__proto__` anywhere.
7. **The tracker's fields.** The project must use an inherited process: a system one cannot take a field, so first make an
   inherited child of it and move the project to it (Organization settings → Process). With the lead's token
   («The lead's token» above), run `factory setup`: a dry run that only reads and
   lists what it would do. Then `factory setup --apply` creates the kit's `Custom.Factory*` fields, adds them to Task, Bug,
   User Story and Enhancement, and creates Enhancement on the Requirements backlog when the process lacks it. A second run
   keeps everything; a refusal shows Azure's own message.
8. **Each PC.** Install Git, clone the product, then run `.factory\tools\dev-pc\setup.ps1` from the clone (`.factory/docs/dev-cycle.md`
   §1): it needs no Python and does every step a PC needs, or names the step left. One of them is the second-family
   reviewer (`[reviewer]`): installed at the kit's pin (`dev-pc.manifest.json`), signed in once by the person (`codex login`)
   and pinged; the PC is not ready without it, and `factory doctor` shows the same. The blocked words are not one of them:
   the PC gets the project's list (step 4) with the clone and each pull, and the script shows it as information only. Without
   Python the clone's hooks are in setup mode (below, «Accepted risk: unchecked prompts while a PC is not set up»).

Check after the copy, from `.factory`: `python -m unittest discover -s tests/engine`, `python -I tests/hooks/command-guard.check.py
tools/hooks`, `python -I tests/hooks/token-probe.check.py tools/hooks`, and in a new Claude session in the product's folder `/agents` lists
the 11 agents.

## Each sprint (the lead)

1. **The iteration and its branch: `factory sprint-start NN`.** It asks the lead the sprint's start date and its length
   in days (or takes `--start` and `--length` or `--finish`); nothing is assumed, and the length last used is only shown as
   the answer Enter keeps. It refuses dates that overlap another iteration, and an existing «Sprint NN» with other dates.
   It prints the plan (the iteration, its dates, `sprint/NN` and the commit of `main` it is cut from) and creates nothing;
   `--apply` shows the plan again, asks for a yes, then creates «Sprint NN», selects it for the team, so it is the current
   iteration on its dates, and cuts `sprint/NN` from `main`. A second run keeps what exists. `factory start` refuses a task
   outside the current sprint and finds the sprint's branch from this name. The integration prefix's policies then hold the
   branch: it is never pushed to, fast-forwarded or deleted by hand. By hand: Project settings → Team configuration →
   Iterations, then Repos → Branches → New branch, based on `main`.
2. **A later change of `main`** (a hotfix, a release): open a pull request from `main` to `sprint/NN` with its work item,
   then `factory sync-pr NN` (`--item <id>` opens it when none is open): it casts the lead's approval and completes it with
   «Basic merge (no fast-forward)», never a squash, keeping `main`. In Azure's own page the default is a squash: choose
   «Basic merge» there by hand. When Azure reports a conflict: make a branch from `sprint/NN` in a worktree, run
   `factory sync --worktree <that worktree>` (it merges `origin/main` and stops at each conflict for you to resolve hunk by
   hunk, then `factory resolved`), push that branch and complete its pull request into `sprint/NN` the same way.

## Accepted risk: unchecked prompts while a PC is not set up

The lead's decision (2026-12-13): Claude, not the person, runs a PC's setup and the project's setup. So while Python is
missing, or the project's `blocked-words.txt` is missing or lists no word, a PC is in setup mode: the prompt guard checks no
message, and each prompt shows a notice that messages are not checked for blocked words. Without Python the notice says the
setup installs it, Claude is told to start the `pc-setup` skill at once, and the command hook lets only the setup script
itself run (`.factory/tools/hooks/no-python.sh`). Without the list the notice says the lead adds it in the project setup and
it arrives with a pull (the lead's ruling: the list is the project's, never a PC's step). Compensation: the window is the setup's
first minutes, it is said on every prompt, and the first word in the project's list ends it on every PC at its next pull; a
list that exists but cannot be read still stops every prompt.
Recorded as Project values: Accepted risks.

## Accepted risk: no protected run

The lead's decision (2026-12-13): no build agent and no Azure pipeline, on a developer's PC or anywhere else. So no check runs
where no person can change it, and a developer's evidence is never verified by a protected run. The lead's review is the gate,
and `factory merge`, on the lead's own PC, compensates: it never trusts the developer's evidence; it fetches the pull request's
head into a fresh worktree, runs CHECK there (`factory verify --full`, the whole suite), refuses a head that does not already
hold the integration branch's tip, then votes and squash-merges exactly that head with the lead's token. What remains is the
lead's: the lead's PC is trusted, and a merge takes as long as a full CHECK. Recorded as Project values: Accepted risks; review
it when the project can run an agent of its own.

## Accepted: the lead's AI merges task pull requests

The lead's ruling (2026-12-13): no human bottleneck on task pull requests. On the lead's PC, the lead's AI reviews, approves
and merges each task's pull request into the integration branch with `factory review-pr --apply` (the `lead-merge` skill),
under the lead's standing word and with no click from the lead. The approval is recorded under the lead's identity, because
the token is the lead's; each auto-merge's comment says it was the lead's AI («approved by the lead's AI: review + Codex +
CHECK on tree <id>»), and `review-log.jsonl` on the lead's PC keeps one line per outcome (`factory review-pr --summary`).
What only the lead decides is escalated and left open, never merged. The release pull request into a main branch stays a
manual approval by the lead. `factory.json` `review` may set `argue_rounds` and replace the escalation globs per kind
(`escalate`: `schema`, `contract`, `permissions`, `exposure`).

## State

| Part | State |
|---|---|
| `.factory/tools/factory` + `.factory/tests/engine` | runs: every test passes (`python -m unittest discover -s .factory/tests/engine`) |
| `.factory/tools/hooks/prompt_guard.py` | runs: every test passes (`python -m unittest .factory/tests/hooks/test_prompt_guard.py`) |
| `.factory/tools/hooks/command_guard.py` | runs: every check passes (`python -I .factory/tests/hooks/command-guard.check.py .factory/tools/hooks`) |
| `.factory/tools/hooks/token_probe.py` | runs: every check passes (`python -I .factory/tests/hooks/token-probe.check.py .factory/tools/hooks`) |

Ran against a real Azure DevOps project (2026-12-12): `factory setup`, its dry run and `--apply`, then a second dry run that kept
everything. Open: `factory release-prs` and `factory merge` have not run against a real Azure DevOps organisation.
