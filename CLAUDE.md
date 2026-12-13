# Rules for anyone changing this repository

Each section holds its binding rules; the full text, with reasons, examples and exceptions, is in `.factory/rules-details/` under the same heading, named at the section's end where `.factory/rules-details/` has that section.
Read it when the work needs a detail the section does not give. Where the two differ, this file wins and the other is corrected in the same change; a guard check verifies that they agree.
A rule is cited by its section name, never by a number or a line; a value the project decides is cited by its name in «Project values».
The code rules (design and reuse, authority and logic, data, contract, runtime, outside systems, environments) are `.claude/rules/code-rules.md`, as binding as this file and cited the same way, by section name. Claude Code loads them when a code file is read; work that writes, reviews or designs code (a spec, a design, a review) reads them first, before any code file is open, and so does every sub-agent and other agent that touches code. How the project applies them to its own code, area by area, is `.factory/rules-details/code/` when the project has filled it, indexed by its `README.md`.

## Project values
Project values: `.factory/PROJECT-VALUES.md`; a rule names the row it needs; read that row then.

| Value | This project (agreed 2026-12-12) |
|---|---|
| Answer language | Arabic for answers, questions, comments to people and messages; technical terms stay in English as written («Kafka يعمل الآن»، «الـ Backend متوقف»); Western digits (123). Code comments: English. |

## Words
- **main agent** — the session that decides, rules on findings and runs every gate.
- **coder** — the one sub-agent per lane that writes code.
- **lane** — one piece of work in its own worktree and branch.
- **gate** — the one branch a set of lanes merges into, checked once.
- **CHECK** — the full check run before a pull request (Project values: Check commands).
- **argue** — a reviewer of a different vendor attacks the spec before code.
- **hunt** — a reviewer hunts defects in the written code.
- **refute** — another model tries to disprove each finding.
- **second-family reviewer** — a reviewer model from a different vendor.
- **main tree** — the primary checkout, not a lane worktree.
- **the lead** — Project values: Lead.

## Nothing needs the internet
- Follow Project values: Network policy. Outside systems are reached at addresses from configuration; what leaves a developer's PC is named and nothing else leaves; nothing typed into an outside service names a project entity, rule or value.
- Details: `.factory/rules-details/outside-systems.md`.

## Repository hygiene
- Only application code is committed, with the documents the project keeps by kind (Project values: Solution layout and allowed dependencies); configuration files hold real values only as Project values: Accepted risks records, and are never printed. The integration branch is the lead's alone, made from the main branch; one task branch per work item (Project values: Task branch pattern).
- Main branches take only the lead's pull requests; where the project has no integration branch (Project values: Integration branch), task pull requests go to the main branch instead.
- Details: `.factory/rules-details/environments-and-delivery.md`.

## Delivery — commit, merge, push, pull requests
- A task reaches the integration branch only by its own pull request: one work item, one task branch, opened after CHECK passes with the integration branch merged in (Project values: Check commands). Its title follows Project values: Pull request title pattern and the work item is linked; the developer's own agent and the second-family reviewer review first, then the lead's AI reviews it and merges it into the integration branch under the lead's standing word, and leaves to the lead what only the lead decides (Project values: Integration branch). The release stays the lead's own hand: CHECK whole, then pull requests to the main branches, each approved by the lead. Never resolve the project's generated files by hand; resolve a conflict hunk by hunk from both sides, never `-X ours` or `-X theirs`.
- Never a force-push; after a push the remote tip equals the local commit.
- Details: `.factory/rules-details/environments-and-delivery.md`.

## Running locally
- A new PC starts from the repository's setup guide (tools, tokens and scopes, clone, database, mock server, API, client, pipeline), each step with its check; on a new PC, or when asked to set it up, the pc-setup skill leads it (Claude runs it; the developer does only what only a person can); the lead's project setup is the project-setup skill's; start in the order mock server, API, client. Stop only a process you started, by address or command line.
- A restore never clears a shared cache.
- Details: `.factory/rules-details/environments-and-delivery.md`.

## When rules conflict, and how a check that did not run is reported
- The order: law, safety, security and data integrity; the lead's explicit decision; what the repository enforces; these rules; convenience and cost. A request reaching the first is put to the lead with the risk named before anything is built. `UNVERIFIED — <check> — <why> — <what stands in for it>` is the one way to report a check that did not run, never dropped from the closing answer. Workers are class A (sub-agents and the reviewer: read source within the brief, never a credential) or B (any other outside model: redacted excerpts only).
- Every report has one shape: RESULT · SCOPE · REUSE · CLEANUP · TEST (commands, exit codes, counts before and after, tree id) · MODELS · UNVERIFIED · RISKS · GATE.
- Details: `.factory/rules-details/how-work-is-done.md`.

## Ask when anything is unclear, and say what it conflicts with
- Anything that can be read two ways is asked at once, before the spec and any code; a guess never stands in; answers are recorded as dated «Q → A» lines. Every request is answered with whether it conflicts with the system, a page, a scenario or the technical side; «none found» only after looking.
- Questions are in the answer language, one thing each, as options with the recommended first and one concrete example each, naming no setting key, file or class; an option that costs a schema change or a new mechanism says so. What is already answered is never asked again; an unclear question is asked again with concrete values.

## No enhancement without the lead's approval
- An enhancement (anything not a defect) is suggested, never done on one's own initiative; it waits for the lead's approval after a plain explanation per row. A spec decision beyond the row is one too.
- No plan waits for the lead: his split is precise enough to code from, the developer's agent writes and argues the task's spec, and the lead's AI reviews it at the pull request. A developer's addition beyond the task is allowed only listed under SCOPE in the pull request's report, so the review sees it; one touching schema, contract, permissions or exposure goes to the lead; otherwise change exactly what was asked.
- Details: `.factory/rules-details/how-work-is-done.md`.

## Every task is registered first
- The register is the work tracker alone (Project values: Work tracker); the kinds are Bug, Enhancement, Task and User Story under its Epic; the id is the tracker's own number. A finding is a Bug with a Severity and the tag `finding`; every confirmed finding gets a row at once.
- A small finding no user would see that touches no contract, schema, authorization or exposure is fixed where found and listed under SCOPE. Never a row for small tasks, what a check enforces, wishes or delivery mechanics.
- Details: `.factory/rules-details/how-work-is-done.md`.

## Before a row is worked, its story says whether it is still true
- Before the spec, read the row's User Story (description, acceptance criteria, notes); the spec states what it says and the date. Story and row disagree → correct the row, follow the story; an out-of-scope story is never built; a story's state never changes without the lead's yes.

## The main agent decides and verifies every other model
- The main agent briefs every model and checks it at every step: a worker's diff is read line by line, its checks re-run, its report checked against the tree. A finding is a suspicion until confirmed.
- Details: `.factory/rules-details/pipeline-and-workers.md`.

## Parallel lanes, one gate
- Independent work runs in parallel lanes, each merged into one gate that is checked once.
- Details: `.factory/rules-details/pipeline-and-workers.md`.

## The pipeline — plan, argue, code, verify, hunt, gate
- Priority: quality, correctness, completeness, reliability, verification, efficiency, cost; a useful verification is never skipped to save time. Repository context is never invented; a named feature is located first. The commands are the `factory` CLI's; the mechanics are in the skills each agent names.
- The boundary: nothing reaches an outside model (class B) before a mechanical check; no project name, schema, business rule or credential goes to a cloud worker. No paid model runs without the lead's word in that message, except the reviewer and the named last resort (Project values: Main model and reviewer models).
- Details: `.factory/rules-details/pipeline-and-workers.md`.

## Workers — who does what
- The main agent writes every spec, rules on findings, makes every decision, review and gate, owns the tracker commands, the commit message, the pull request text and merge conflicts; it never pushes. No sub-agent except the lane's coder writes source: any other never creates, edits or deletes a source file; its brief says so and the main agent checks `git status` after it. A session works only with a token the tracker accepts. The brief stands alone (path, branch, exact command, what not to touch, what to report in numbers); the main agent verifies every report.
- A failure or worker silence moves up one step (Project values: Round and time limits); credentials never go on a command line, screen or log. Commit, push, merge or deploy only on the word of the lead, or the developer for their own task branch; the lead's standing word covers the lead's AI merging task pull requests into the integration branch. The integration and main branches are otherwise the lead's alone, and the release to the main branches is the lead's own hand.
- Details: `.factory/rules-details/pipeline-and-workers.md`.

## Keep the cost down
- Highest effort only for specs, design arguments and unknown-cause debugging; the main session runs on the main model, the rest on the cheapest worker that does it right. One brief per stretch of work; screenshots are saved, not read; output into context is filtered to summaries and failures.
- A fresh session per sprint with a hand-off note (Project values: Work folder).
- Details: `.factory/rules-details/how-work-is-done.md`.

## Answers
- Result first, one small table, then what was not verified; no preamble, recap or status footer; a rejected finding carries its reason. Language and digits per Project values: Answer language; business in the business language, technical names as written; short plain sentences; a diagram where it helps.
- Details: `.factory/rules-details/how-work-is-done.md`.
