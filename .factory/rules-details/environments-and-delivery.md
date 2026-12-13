# Environments and delivery — the full rules

## Built once, configured per environment
- Nothing that differs between environments lives in source: hosts, URLs, port numbers, connection strings, paths, timeouts, flags, credentials, schedules. Bind a named options object; never read a
  magic string at a call site.
- A default in code is allowed only where configuration wins over it and it is harmless. A missing required value stops the start and never falls back to a developer's machine. A default never carries
  a credential.
- The environments are listed in Project values: Environments. The first is a developer's machine.
  - Only the developer's machine may skip HTTPS. The API reference page and diagnostic pages appear only there.
  - Startup code asks for the developer environment by its name, never through a framework helper that also matches other environments.
- Secrets live in the environment-specific configuration. Never echo, log or paste one.
- Data, identities, secrets and credentials are separate per environment. Production data or privileges never reach a lower environment without approved masking.
- If the project keeps settings in a table, everything not needed to start and reach the database is a row there. The lookup order is row, then configuration file, then code default.
  - Such a value is deleted from every configuration file when it moves.
  - What cannot move is a short, named list of bootstrap keys: values needed before the table can be read. Adding one means adding it to that list.
  - The test is not «needed early» but: would a wrong or missing value stop the service starting, or stop someone signing in? Then it stays in the file, the only way back when the screen is out of reach. A value that moves is read tolerantly: a bad one is named in the log and its default used, never a refused start. The settings screen lists the bootstrap keys read-only, saying whether each is set, never its value.
- Client configuration comes from the server (the session answer). The API base address is the only build-time value.
- **Every file the system needs lives in the repository and ships with the build.** A setting that points at a file holds a relative path, never a drive letter or a network path.
- The gate searches the changed source for environment values (host names, addresses, drive letters, `localhost`, credentials) and classes each hit: a guarded default, a deployment file, the development server's configuration, or a violation.

## Settings — general and business, one default and a scope's override
- A required setting is flagged by the code that reads it, never by an administrator. A requirement is met by any one of its settings, since some needs have two valid answers, and «set» means usable: a switch stored as off has a value and satisfies nothing. A check that passes while the thing it guards cannot work is worse than none, because it counts as evidence.
- A missing required setting stops the feature that needs it, by name, not the whole system.
- Saving a masked secret unchanged keeps its old value; no API reads a secret back after it is set; it is only replaced.
- A Boolean override works in both directions, and the effective value says its state: inherited, overridden on, overridden off, or configured. Changing a default reaches every scope that inherits it without rewriting their rows.
- General and business settings are separate models, grouped by responsibility and searchable by name, description and category; an empty or misleading category is removed. Each setting has validation, an owner, an audit trail and a safe failure. The settings screen is a projection of one authoritative model, and reviewing a setting follows its whole path: catalogue, API, client, configuration files, consumers, inheritance and tests.

## Repository hygiene
- Only application code is committed, with the documents the project keeps by kind (Project values: Solution layout and allowed dependencies): no build output, exports, analysis, session reports or personal launch files.
- Configuration files that carry real values are committed only if Project values: Accepted risks says so, and are never printed anywhere. The record states the cost: a committed value stays in the history, and deleting it later does not remove it.
- **Branches** (Project values: Main branches, Integration branch, Task branch pattern):
  - The integration branch is the lead's alone, made from the main branch when the cycle starts. One task branch per work item, made from it by the developer it is assigned to, named by the task
    branch pattern. The main branches take only the lead's pull requests; where the project has no integration branch (Project values: Integration branch), task pull requests go to the main branch instead.
  - Only the lead pushes to the integration branch, to create it and to sync it with the main branch. A developer's work reaches it as «Delivery» says.
  - **A sync is a fast-forward or one merge commit** (`factory sync` for the integration branch, `factory update` for a task branch, which is always one merge commit). Staged and unstaged changes are kept apart; never a stash, checkout, reset, restore or `add -A` on a tree with work in it: the command refuses a tree with changes.
  - **A merge is proved, not trusted.** git merges (so `.gitattributes`, binaries and line ends are its own); then every line the other side added must be in the result and every binary it changed must be its blob, or the merge is aborted. Merges into one tree take its lock one at a time, and so does every worktree creation on a PC. A merge voids the task's verify, hunt and refute.

## Delivery — commit, merge, push, pull requests
This is the one full text of delivery. The main branch is closed to any push that is not a pull request.
- **Before anything changes, the state is read**: status, branch, worktrees, remotes, and any unfinished merge, rebase or cherry-pick, which stops the step.
- **A task reaches the integration branch only by its own pull request.** One work item, one task branch, one pull request. It is opened after CHECK (Project values: Check commands) passes on the task
  branch with the integration branch merged in. The developer's own agent and the second-family reviewer review it first; then the lead's AI reviews it and merges it (Project values: Integration branch), and the branch is deleted.
- **The lead's AI merges task pull requests under the lead's standing word.** On the lead's PC, with the lead's token, `factory review-pr` (the `lead-merge` skill) reviews the diff against the task's and the story's acceptance, has the second-family reviewer hunt it, refutes every finding, runs CHECK again on the pull request's head and squash-merges it, with a comment saying it was the lead's AI. A confirmed finding is never merged: it goes back to the developer, or becomes a Bug or a Task assigned to the developer and linked to the pull request. What only the lead decides is left open with a comment and goes to the lead: a change beyond the task touching schema, contract, permissions or exposure; a protected path; a conflict between tasks; a reviewers' disagreement left after the argue rounds (Project values: Round and time limits). The approval is recorded under the lead's identity, because the token is the lead's.
- **The release is the lead's own hand.** CHECK runs whole on the integration branch, then the lead opens pull requests from it to the main branches (Project values: Main branches), in order, and approves and
  completes each one by hand; the lead's AI never completes one. The next integration branch is made only after they are completed, from the main branch.
- **A push approval authorizes one push**: the current branch, once CHECK passes on its clean tree, then `origin/<branch>` is verified equal to the local commit. It covers no commit, merge or pull request,
  and it refuses the main branches and a detached HEAD. A developer's approval covers only their own task branch; the integration and main branches are the lead's alone.
- **A cheap worker runs the commands** (commit, merge, CHECK, push, pull request). A failure of the commit, the merge, CHECK or the push stops the sequence and comes back to the main agent. A conflict
  comes back to the main agent as well.
- **A new branch is pushed the moment it is made, empty**, so its name is reserved on the remote. Before it is made, the remote must show the name free. A taken name stops the step and is reported; it
  is never reused.
- **CHECK** is what "the checks pass" means for anything pushed: the commands of Project values: Check commands, run from the tree's root.
  - PASS means every command exits 0, each suite and each expected test project ran at least one test, and none failed. A project with no result, with no test passed, or with any failure fails CHECK.
  - The tree id, the exit codes and each project's passed, failed and skipped counts are recorded. A missing tool, an interrupted check or an unreadable result is a failure.
  - **The client test run bounds its parallel workers in the command itself.** A test-runner process that cannot start in time leaves its file unrun, counted neither passed nor failed; an unbounded run on a machine with
    many CPUs does this. A CHECK with files unrun is red and is run again whole.
  - The gate uses the same bound and runs the selection for the changed area; CHECK runs the whole suite.
- **Protected generated files are never resolved by hand**: migrations, generated scripts and generated documents (Project values: Protected paths).
  - A conflict in one aborts that merge, is reported with the paths, and stops the sequence before any push. A conflict on a generated file is solved by running the generator again after the merge.
- **A conflict is resolved hunk by hunk from both sides.** Never `-X ours` or `-X theirs`, never one side wholesale, never a resolution that drops a test.
  - A merge finished by hand is recorded with its evidence: every line the merge left missing is mapped «missing: <file>:<line> => <replacement>», and the record is marked as resolved by hand: stage the resolution, then `factory resolved --worktree <wt> --map <file>`. Every merge commit of a task branch carries its record, and the push is refused for one that does not hold.
  - **A target that conflicts gets a helper branch** `<work branch>-<target>` carrying that target's resolution; it is merged into nothing but its target and gated before its push.
  - **The shared-source gate:** a change one target's resolution needs is made first in the shared source branch; a resolution that would make the targets diverge stops with «source change required».
- **Never a force-push**, a skipped hook (`--no-verify`), `git add -A`, a hard reset or a clean (the guard refuses each). A rejected push stops and is reported. A remote branch carrying commits the local branch lacks stops the sequence. After a push the remote tip equals the local commit.
- **The commit**: one commit, naming the work items it closes by id, ending with the attribution the session prescribes.
  - Only application code, migrations, deploy scripts and documentation go in. A stray file is left out and reported, never committed and never deleted. A clean tree needs no commit.
- **The pull request**: titled by Project values: Pull request title pattern.
  - The description holds the work items closed with their ids, the checks with their numbers for the tree that was checked, what is not true yet, and the attribution footer. Never a credential, a
    personal value or an example copied from a transcript.

## Running locally
- **A brand-new PC starts from the project's setup guide**: the tools to install and in which order, the source host access and the personal access token with its scopes, the clone, the database, the
  mock server, the API, the client, then the pipeline. Each step has its check. The guide lives there alone. On a new PC, or
  when the developer asks to set it up («start the setup», «ابدأ التجهيز»), the pc-setup skill runs it: Claude runs the script and explains each line; the developer does only what only a person can (a Windows permission window, the token in Notepad, the sign-ins). Until Python answers, or while the project has no blocked-words list yet, it is in setup mode: messages go through unchecked, with a notice, and only the setup script runs without Python (FACTORY.md «Accepted risk: unchecked prompts while a PC is not set up»). The lead's project setup is the project-setup skill's («set up the project», «جهّز المشروع»): Claude runs `factory init` and walks the lead through each ✗. The blocked-words list is the project's: the lead fills it in the project setup and commits it, and every PC gets it with the clone and each pull; it is never a developer's or a PC's step.
- Start in this order: the internal mock server, the API, then the client.
- To see a screen as a role, the agent signs in itself and never asks the lead to.
- Stop only a process you started, by its port number or its command line, never by image name, which stops another session's server.
- **A server a session starts dies with the session.** On Windows start it detached and hidden through WMI (`Invoke-CimMethod Win32_Process Create`, a `Win32_ProcessStartup` with `ShowWindow = 0`), from a stable folder in the work folder; then prove the port with `curl` answering (never `netstat` listing it), its health endpoint, and that its parent chain reaches `WmiPrvSE.exe`.
- **Windows notes:**
  - Git Bash eats backslashes in a path or in `printf` (`\t` becomes a tab, `\a` a bell, `\b` a backspace): use forward slashes.
  - `PATH` is never split on `:` (the drive letter's colon breaks every entry); split on the platform's separator.
  - A command line holds at most 32,767 characters: a long prompt goes on stdin and a long list of paths through a file («Argument list too long» was seen at 978 paths).
  - A file is written atomically: a temporary file, then a rename. A shell variable is never named `TMP` or `TEMP`: emptying the exported Windows temp variable broke the build.
- **A restore never clears a shared cache.** The package restore runs plain: never forced, never a command that clears the package caches, nothing deleted outside the repository.
  - A stale build is cleared only by deleting the projects' own `bin` and `obj`. A restore refused on a locked file is reported with the process that holds it, never forced.
