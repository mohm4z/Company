# The development cycle — install and how-to

From a request someone wrote by hand to merged pull requests: the team lead turns it into a spec and tasks on Azure Boards, each
developer codes one task in their own Claude session, the lead's AI merges each task through the factory's gates, and the
lead opens and approves the release's pull requests. The analysts' steps and deployments are not part of this cycle yet.

| Who | Does | Skill | Commands |
|---|---|---|---|
| Team lead | files the request, clarifies it, writes the spec | `lead-intake` | `factory request`, `factory spec-check` |
| Team lead | splits it into tasks with paths and dependencies | `lead-split` | `factory publish` |
| Developer | takes one task to an open pull request | `dev-task` | `factory start`, `factory resume`, `factory spec-check --kind lane`, `factory code-gate`, `factory verify`, `factory finish` |
| Team lead's AI | reviews each task pull request on the lead's PC: merges it, returns it, or escalates it to the lead | `lead-merge` | `factory review-pr`, `factory merge`, `factory activate`, `factory note`, `factory add` |
| Team lead | releases at the sprint's end | `lead-merge` | `factory verify --full`, `factory release-prs` |
| Anyone | reads, adds and moves register rows | `register-commands` | `factory show`, `factory add`, `factory note`, `factory activate`, `factory close`; the lead's `factory init` once (it runs `factory setup`), `factory sprint-start` each sprint |

## 1. Set up a PC (once, lead and developers alike)

**The shortest path.** Install Git, clone the product anywhere (for example `git clone <the repository's URL> E:\Shop`), open
Claude in the clone and say «ابدأ التجهيز» (start the setup). Nothing is asked about the PC or a folder: you are the person
your Azure token names, this PC is the computer's own name (`COMPUTERNAME`), and the clone stays where you put it.
Claude runs the script below itself, reads its checklist and walks you through it one step at a time; you
do only what only you can: press Yes on a Windows permission window, type the token in Notepad, sign in. The blocked words
are the project's, never yours to add: they come with the clone and each pull (§2). Until Python answers, or while the
project has no blocked-words list yet, it is in setup mode: every message goes through with a notice that messages are not
checked for blocked words, and without Python the only command Claude may run is the setup script. The lead's project setup works the same way: say «جهّز المشروع» (set up the project)
and the `project-setup` skill runs `factory init` with you.

**One script.** Install Git (`winget install --exact --id Git.Git`), clone the product anywhere, then from the clone,
in Windows PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File .factory\tools\dev-pc\setup.ps1
```

It needs no Python. It prints one numbered checklist, ✓ done or ✗ with the step left for you: the tools of
`dev-pc.manifest.json` (installed with winget; an optional one is asked), Claude Code with its native installer and your
sign-in, the .NET tools and npm globals, the second-family reviewer (`[reviewer]`: Codex installed at the kit's pin, your
`codex login`, then a one-word ping at the project's model and effort; the PC is not ready without it), git's long paths and credential manager, the work folder and the `PATH` entry, the
token file (Notepad opens it; you type the token, the script never reads it), the project's blocked words (information only:
«from the project (N)», or «waiting for the lead's project setup»), the Azure Repos sign-in, «this PC: <COMPUTERNAME>; you: <your Azure name>», the token-saving Claude settings, and the project's restore
(`dotnet restore`, `npm ci`). Run it again until no ✗
is left; it changes nothing already right, and `-Check` only reports. Then open a new terminal and run `factory doctor`:
it reads the same manifest, so the two agree. Until Python answers, the clone's hooks are in setup mode (above).

The rest of this section is the same, by hand.

**Tools.** The versions the trial ran on are in brackets.

| Tool | Why | Check |
|---|---|---|
| Git for Windows, with Git Credential Manager (git 2.56) | clones, worktrees, pushes; signs you in to Azure Repos | `git --version` |
| Python 3 (3.15.0) | the factory CLI and its hooks: standard library only | `python --version` |
| .NET SDK 10.0.401 (pinned by `orders/global.json`) | the API's build and tests | `dotnet --version` |
| Node.js 24 (24.22) | the storefront's install, type check and tests | `node --version` |
| Claude Code CLI | the coding sessions | `claude --version` |
| Codex CLI (`@openai/codex`, the version `dev-pc.manifest.json` pins) | the second-family reviewer: every task's argue, and the hunt | `codex --version`, then `codex login status` |

Install Claude Code with the native installer (PowerShell):

```powershell
irm https://claude.ai/install.ps1 | iex
```

Then run `claude` once and sign in in the browser. If an npm install of Claude Code says `claude native binary not installed`,
the optional package was skipped: reinstall with `npm install -g @anthropic-ai/claude-code@latest` (with no `--omit=optional`),
or use the native installer above.

Install the reviewer at the version `dev-pc.manifest.json` pins (`npm install -g @openai/codex@<that version>`; `setup.ps1`
does it), then sign in once with your own account: `codex login` (the browser opens). Nothing of the kit reads its credential:
`codex login status` answers for it. Without it every task's argue stops before the spec is argued and names this step.

**Folders.** Clone the product wherever you like; no layout is required. The factory keeps its lane and session files in a
work folder beside the clone, `<clone>-work` (the same in `factory` and in `setup.ps1`); `FACTORY_PCS` overrides it:

```
E:\Shop\                         your clone of the product repository
E:\Shop-work\<this PC>\wt\<id>\    one worktree per task, made by factory start
E:\Shop-work\<this PC>\.factory\   claims, bindings, each session's task, journals and the inbox's seen list, written by the factory only
```

`<this PC>` is the computer's own name (`COMPUTERNAME`; `FACTORY_PC` overrides it; `factory whoami` prints it with your Azure
name and the work folder). It only keeps one person's PCs apart: in a claim, in these folders and in the team's PC registry.
A claim reads «<your Azure name> — <this PC>»: it is yours from this computer only. The work folder sits beside the clone,
not inside it, so it is never committed and every clone has its own.

```powershell
git clone https://dev.azure.com/<org>/<project>/_git/orders E:\Shop
```

The factory lives inside the product's repository (`.factory/FACTORY.md`), so this one clone brings the rules, agents, skills, guards
and the `factory` command. The first clone opens the browser once to sign you in (Git Credential Manager); later fetches and pushes use that sign-in.

**Your token.** Create a personal access token in Azure DevOps (User settings → Personal access tokens → New Token) for the
organisation; under Scopes choose Custom defined (Show all scopes) and tick each scope of the one list
(`.factory/tools/dev-pc/dev-pc.manifest.json` «tokenScopes»; `factory scopes --list` prints it, `setup.ps1` shows it):

Token scopes, developer: **Code: Read & write** · **Work Items: Read & write** · **Project and Team: Read** · **Identity: Read** (optional: names straight from Azure; without it they come from the team's roster)

Save it in a file outside every repository, for example `%USERPROFILE%\.factory\factory.env`, written in Notepad (never typed on a command line):

```
AZDO_ORG=<org>
AZDO_PROJECT=<project>
AZDO_PAT=<your token>
```

The factory reads only this file, pins every call to that one project, and never prints the token.

Right after the token is saved, `setup.ps1` probes each scope live through `factory scopes` (the token stays in its file),
one line each: ✓, or ✗ with its name and the fix «Edit the token in Azure, tick <scope>, Save; the token itself does not
change». Setup is not done while a line is ✗; after the fix it probes again without asking for the token. A write is
proved by a request Azure cannot carry out (a work item validated, never saved; a pull request with no branches); what no
such request proves says UNVERIFIED in its own line. `factory doctor` probes the same list, and any command Azure refuses
with 401 or 403 names the scope that call needs.

The lead's token ticks the lead's list instead (`factory scopes --role lead`; `factory init` probes it as its token step):

Token scopes, lead: **Code: Read, write, & manage** · **Work Items: Read & write** · **Project and Team: Read** · **Identity: Read** · **Process: Read, write, & manage** · **Security: Read & manage**

Process is for `factory setup` (`.factory/FACTORY.md`, «The tracker's fields»: the kit's fields and types on the project's
process, once per project); Code's manage level for the branch policies and the sprint's branch (`factory init`,
`factory sprint-start`); Security for `factory init`'s reading of branch security. A developer's token never needs these.

**Environment.** Set two user variables once, then open a new terminal (`FACTORY_PCS` and `FACTORY_PC` are optional
overrides nobody is asked for):

```powershell
[Environment]::SetEnvironmentVariable('FACTORY_ENV', "$env:USERPROFILE\.factory\factory.env", 'User')
```

```powershell
[Environment]::SetEnvironmentVariable('Path', [Environment]::GetEnvironmentVariable('Path', 'User') + ';E:\Shop\.factory\tools\bin', 'User')
```

Check: `factory --help` lists the commands, then `factory doctor` (or `factory doctor --offline` with no network) prints one
line per check with its fix: the tools of `.factory/tools/dev-pc/dev-pc.manifest.json`, the token file, the guard, the token-saving keys
of `<home>/.claude/settings.json`, a personal skill that shadows the kit's, a language-server plugin that competes with the
kit's, and what the skills' descriptions cost at every session start. It installs nothing and never prints a token.

**The team.** Last, doctor's `team` check: are you on the team's roster (the Azure team's members), and is this PC's line in
the team's PC registry current? The registry is one Task, «Team PCs», tagged `factory-pcs`, with one line per person and PC:
`<your Azure name> — <COMPUTERNAME> — ready — <date>, kit <commit>`. When no other check FAILs, doctor writes or updates this
PC's line (a line from before, `<old folder name> — <name> — …`, is rewritten in this order); the next run then shows `ok`.
This check only ever warns.
`factory team` (`--json` for the data) shows each member, their ready PCs and last-ready date, then who has no PC yet; it
writes nothing.

**Language servers.** `.claude/settings.json` enables the kit's `project-lsp` plugin (`.factory/tools/claude-marketplace/`), so a session
sees compiler diagnostics after each edit. It needs `csharp-ls` and `typescript-language-server` (the manifest names the install
commands); set the client's folder in its `plugin.json`.

**MCP servers.** A project that wants one shared MCP server (the tracker's, a documentation server) writes `.mcp.json` only
after the lead approves that server; each developer then approves it once at their first session. A personal server is added at
user scope (`claude mcp add --scope user …`), never in the clone.

**Windows notes.**
- Git Bash and PowerShell differ: a `/tmp/…` or `/c/…` path is not converted inside a script or a heredoc; give drive paths
  (`C:/…`). Commands in this guide are PowerShell.
- npm installs commands as `.cmd` shims: a process that starts one directly needs `cmd /c <name>` (the language-server plugin
  does this), and `npm.cmd` in Python's `subprocess`.
- Windows PowerShell 5.1 reads a script without a BOM in the ANSI code page: the kit's `.ps1` files are UTF-8 with BOM.
- If Claude Code's built-in search fails, install ripgrep (`rg`) and set `USE_BUILTIN_RIPGREP=0`.
- After a winget install, open a new terminal: a running process keeps the `PATH` it started with. Never repair `PATH` with
  `setx PATH "%PATH%;…"`: it joins the machine's entries into the user's and cuts the result at 1024 characters.
- A wrong or expired Azure token is replaced in Control Panel → Credential Manager → Windows Credentials → the
  `git:https://dev.azure.com` entry → Remove; the next `git fetch` asks again.

**The blocked words.** The prompt guard stops a message that names a word of `.factory/tools/guards/blocked-words.txt`. That
list is the project's: the lead fills it in the project setup and commits it (§2), and your PC gets it with the clone and
each `git pull`. There is nothing to add on your PC. An old copy of your own from before (one git does not track) makes git
refuse the pull that brings the project's list: `setup.ps1 -Check` and `factory doctor` remove it when the project's list
holds each of its words, and otherwise name its lines for you to send to the lead (never in a chat with Claude), then you
delete it and pull.

**Skills and agents.** Nothing to install: every Claude session opened in the clone (the lead's and a developer's) loads the rules,
agents, skills and the two guards from the clone's own `CLAUDE.md` and `.claude/`. A `git pull` updates them.

## 2. The lead: from a request to tasks

**The project's blocked words.** Before the first request, in the project setup (`factory init`, or say «جهّز المشروع»): the
prompt guard's list is yours to fill, once, for the whole team. Copy `.factory/tools/guards/blocked-words.example.txt` to
`blocked-words.txt` beside it, replace its placeholders with the project's words in Notepad (one per line; `!` for an
exception), save, and commit it: `factory init` shows «✓ blocked words: N listed». Every PC gets it with the clone and the
next `git pull`, and so does each later edit of yours. Until then, every PC's messages go unchecked, with a notice.

1. Save the request as it came (an e-mail, a message) in `lead\requests\<date>-<short-name>.txt`. Do not edit it.
2. Open Claude in your clone, so it can read the code: `cd D:\factory-work\lead\orders`, `claude`.
3. Say **"new request"** and give the file. The `lead-intake` skill files it at once (`factory request <file>`: a User Story tagged
   `request`, the text as received), reads the repository's rules and code, and asks you every unclear point as a question with
   options. Answer them; it writes `SPEC.md` beside the request (story, acceptance `AC-n`, scenarios, paths, non-goals, reuse,
   tests, risks), runs `factory spec-check`, and files the spec on the story (`factory request <file> --spec <SPEC.md>`).
4. Say **"split it"**. The `lead-split` skill cuts by feature: each task a vertical slice a user can see, from the table to the
   screen, that its developer can try alone (a small story is one task; a data / server / screen cut only when a slice is too big
   or the team splits server and screen work), one pull request of 1–3 days each, every `AC-n` covered, paths that do not overlap, and what each task waits for (`none`, `data`, `code`, `contract`,
   `order`). It shows you the table, writes `split.json`, runs `factory publish <split.json> --dry-run`, then `factory publish`:
   the tasks appear in the sprint as Ready, assigned, with their paths. Running `publish` again changes nothing.

Before you publish, check two things the trial found: a screen task's paths must include the styles folder, and a server task's
paths the files its guards regenerate (the contract, the client's generated constants). If one of your guard tests calls a class
a task must change, change the guard first in a task of your own.

## 3. The developer: one task

Everything happens in the one Claude session you are talking to (the desktop app or `claude` in your clone): you never open a
terminal or another Claude window, and you type no command. Say **«ابدأ التاسك 3280»** («start task 3280»); the `dev-task`
skill runs, in this session:

```powershell
git -C E:\Shop fetch origin
factory start 3280 --repo E:\Shop
```

`start` claims the task and prepares its worktree (`E:\Shop-work\<this PC>\wt\3280`, branch `task/3280-…` from the sprint's branch,
`origin/sprint/NN` (factory.json `branches.integration`), pushed empty at once so its name is reserved, and recorded as the task's
branch), and makes it this session's task. It is refused while a task this one waits for has not landed, for a task outside the
current sprint, for a second branch of the same task, for a branch name already taken on the server, or for a main branch as its
base (`--base`). Its pull request goes to that sprint branch.

The session then reads the task and its story itself (`factory show`, with no id), writes its lane spec (`specs/<feature>/tasks/3280/SPEC.md` in the worktree) until
`factory spec-check --kind lane` passes, and has it argued (`factory argue`; a task tagged `small` skips it); then `factory code-gate`
opens the coder's gate — before it, the guard refuses every source write. Nothing goes back to the lead before the code is
finished: he reviews the pull request. Something you add beyond the task is allowed: list it under SCOPE in the report, so his
review sees it. The `coder` sub-agent writes the failing tests first and codes inside the task's paths, by the worktree's absolute
paths; the session runs `factory verify --base <sha>`, writes `.verify/report.md` (keep it near 2,500 characters: it becomes the
PR's description, and Azure takes 4,000), commits by name (`git -C <worktree> add <file> …`), and runs `factory finish 3280`:
it verifies again, pushes exactly the verified commit and opens the PR linked to the task. Send the lead the PR number it prints.

**How the guard holds the task.** A write inside `…\wt\3280\` is judged by task 3280's binding, whichever session makes it:
inside the task's paths and past the code gate, by the session or its `coder`; anything else there is refused. While this session
works on 3280, nothing else in your clone is written. Two tasks never mix: a write in one task's worktree is judged by that
task's paths alone, and a session works on one task at a time.

**Later, or in another session.** Say **«كمل التاسك 3280»** («resume task 3280») in any session: the `resume` skill runs
`factory resume 3280`, which finds the worktree and its binding, makes the task that session's, and prints the journal's next stage.
Review comments: the same, then fix, commit and `factory finish 3280` again (the same PR is refreshed). In the desktop app the
skill may offer to open the task as its own session in the sidebar; the default is the session you are in.

## 4. The lead: review and merge

No click from the lead: the lead's AI, on the lead's PC, runs the `lead-merge` skill on each task PR the inbox lists, or when
told **"review PR 262"**:

```powershell
factory review-pr 262
```

It reads the PR, its task's acceptance and the story's, runs the Codex hunt over the diff and the escalation checks. The agent
reviews the diff line by line, names every addition beyond the task, refutes every finding and writes `findings.json`; then
`factory review-pr 262 --apply` acts on it. A confirmed finding is never merged: the task goes back to the
developer (a PR comment per finding, the task Active again with a note), or a Bug or a new Task is opened, assigned to the
developer and naming the PR. A change beyond the task touching schema, contract, permissions or exposure, a protected path, a
conflict with another task, or a disagreement left after the argue rounds is left open for the lead, with a comment saying
why. When all is green it comments «approved by the lead's AI: review + Codex + CHECK on tree <id>» and takes the path of
`factory merge 262`: CHECK again on the PR's head in a fresh worktree, the lead's approval, a squash of exactly that head;
every task the PR links is marked landed (`Custom.FactoryLanded`), so the tasks waiting for it can start. Tell those developers.

`factory review-pr --summary` prints the day's merged, returned, held and escalated PRs, one line of why each.
An escalated PR is the lead's to rule on, then `factory merge 262` by hand.

**The release.** At the sprint's end, in the integration branch's worktree, pushed: `factory verify --full` (CHECK whole), then
`factory release-prs --worktree <wt> --repo-name <repo>`. It opens one pull request per main branch, in the order of
`factory.json` `release.targets`, and stops at the first target that would conflict, naming the helper branch
`<branch>-<target>` to make (merge the target into it, resolve each hunk from both sides, push it, run it again). A helper that
changes a file neither side changed stops with «source change required»: make that change in the integration branch first.
It never completes a pull request; completing each is your own step.

**Retention.** `factory prune` lists the task worktrees whose item landed more than 30 days ago (`--days`), and the
items not landed, which stay; `--apply` removes the listed ones.

**What waits for you: `factory inbox` and the watch.** Messages between Claude sessions reach only the same PC, so Azure is the
team's channel and each PC asks it. `factory inbox` (read only) lists what waits for whoever the token is, each line
ending with its next command. A developer: tasks of the current sprint to start (`factory start …`), tasks that wait for
another to land (never startable), tasks the lead sent back Active with a note (`factory resume …`), and their pull requests
with review comments or a vote. The lead (the one CLAUDE.md names, or the required reviewer `init` set): pull requests waiting
for `factory merge <pr>`, the sync pull request for `factory sync-pr <NN>`, requests with no spec yet, and Active tasks
unchanged for `--days` (3). `--json` gives `{kind, id, title, why, next}` per entry; `--new` lists only what this PC has not
shown before (`<clone>-work\<this PC>\.factory\inbox-seen.json`). Say **"bring me my tasks"** («هات التاسكات اللي عليّ»): `dev-task` shows
the list and starts the first startable task. Say **"watch my inbox"** («راقب المهام»): `watch-inbox` runs it every 10 minutes
(`/loop`) and says only what is new; for the lead it only tells, it never merges or approves.
When the PC is off, Azure's own e-mail notifications (a work item assigned to me, a pull request review requested) are the fallback.

## 5. When something is refused

| Message | What to do |
|---|---|
| `item X waits for KEY (item N) to land first` | wait until the lead merges N |
| `origin/<target> moved since this task started` | `factory update <id>` (exit 5: merged, verify again; exit 4: a conflict — resolve each hunk from both sides, `git add`, then `factory resolved --worktree <wt> --map <file>`; exit 7: a generated file conflicts — run its generator) |
| `a merge in the branch is not recorded` | merge only with `factory update`; a hand-finished merge goes through `factory resolved` |
| `locked: …` (exit 9) | another worktree creation or merge runs on this PC: wait; remove the lock only when its holder is gone |
| `item X is in '…', not the current sprint '…'` | ask the lead to move it into the sprint |
| `no code before the lane spec passes and is argued` | run `factory spec-check --kind lane`, fix it, `factory argue`, answer each finding in the spec, then `factory code-gate` |
| `the second-family reviewer has not argued it` | `factory argue`, then `factory code-gate` again |
| `the lane spec changed after its gate` | `factory code-gate` again: your own check, no one else's word |
| `the branch name … is taken` · `item X already has the branch …` | one branch per task: ask the lead which branch is the task's |
| `no env file: set FACTORY_ENV` · `no token in the env file` | §1 «Your token» and «Environment», in a new terminal |
| `the claude command is not on PATH` | install Claude Code (§1) and sign in |
| `verify failed` with a test's name | in the task's session (`factory resume` takes it into any), fix, commit, finish again; the log is `.verify/verify.log` in the worktree |
| `the description is N characters, over Azure's 4000` | shorten `.verify/report.md`, then finish again |
| `NETSDK1004 … project.assets.json not found` (in a new worktree) | run `dotnet restore` once in the worktree before `dotnet ef` |
| the migration guard: «differs from the file the generator wrote» | the manifest's hashes: the file's UTF-8 text without its BOM, LF line ends; compare with an existing entry |
| a write refused outside the task's paths | the file belongs to another task or to the lead: ask the lead, do not work around it |
| `factory.json has unknown keys …` · `has the key '__proto__'` | a misspelt or foreign key: fix it; the reader refuses rather than ignore it |

**Exit codes.** Every command: 0 done · 1 a check failed (verify red, a guard check) · 2 a usage error · 3 refused (the
message says why and what to do). `update`, `sync` and `gate-merge` also: 4 a conflict to resolve · 5 merged, verify again ·
7 a generated file conflicts (run its generator) · 9 locked by another worktree creation or merge. `release-prs`: 4 stopped at a
target (the output names it and why).

## 6. What this cycle does not do yet

- The analysts' and architects' steps, and deployments to Test and later environments.
- A task is not closed when it lands: it stays Active with its landed mark until it is verified on an environment.
- The task guard (a write judged by the task worktree it lands in) was proven by the kit's tests, not yet in a live session on a
  developer PC.
