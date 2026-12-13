# How work is done — the full rules

## When rules conflict, and how a check that did not run is reported
- The order: 1 law, safety, security and data integrity; 2 the lead's explicit decision; 3 what the repository already enforces (guard checks, schema, contracts); 4 these rules; 5 convenience and cost.
- A request that reaches level 1 is put to the lead before anything is built, with the risk named in one line.
- An accepted risk is recorded: the decision, the date, the reason, what compensates for the risk, and when it is reviewed. The records in force are listed in «Project values: Accepted risks».
- A record with an empty field or a past review date is no acceptance: the rule is followed and the conflict goes under RISKS. No record waives a legal or safety obligation.
- `UNVERIFIED — <check> — <why> — <what stands in for it>` is the one way to report a check that did not run: a test, a render, a measurement, a live check. No other word (unmeasured, skipped, untested) replaces it, and it is never dropped from the closing answer.
- Workers are of two classes. Every brief names the class.
  - **A**: the main agent's own sub-agents and the second-family reviewer. They may read the source within their brief's file list. They never read a credential.
  - **B**: every other (free or outside) model. It gets a spec or a redacted excerpt that passed the boundary check in "The pipeline".
- Every report has one shape, whether from a coder, a worker or the gate: RESULT · SCOPE (files) · REUSE (the list the reuse rule requires) · CLEANUP (the list the unused-code rule requires) · TEST (commands, exit codes, counts before and after, tree id) · MODELS (model per stage and each worker's class) · UNVERIFIED (the shape above) · RISKS (conflicts, approvals needed) · GATE (PASS, or FAIL with the failing output pasted).

## No enhancement without the lead's approval
- **An enhancement is suggested, never carried out on the agent's own initiative.** It is anything that is not a defect: a new behaviour, button, alert kind, setting, column or index; moving a rule between layers; a clean-up, a refactor, a speed-up. A defect is the system doing something wrong today that a user, the data or a log would show.
- An enhancement finding gets a work item and **waits**. Its spec, review and code start only after the lead approves it in chat.
- **The approval follows a plain explanation** per item: what changes, what a user sees differently (or "nothing visible"), why, the cost, and what it conflicts with. A list of ids is not that explanation; "start work on ..." over bare ids approves only the defects among them.
- A decision taken while writing a spec that goes beyond what the item says is itself an enhancement. Working alone, stop and ask before the code. On a team, a developer's addition beyond the task is allowed: it is listed under SCOPE in the pull request's report, and the lead rules on it at the review (keep it, or open a Bug or a Task for it).
- **An option states its cost.** One that costs a schema change, a table or a new mechanism says so in the question; a coder who meets such a cost later stops, and the question is asked again. Granting an existing permission is offered before adding a mechanism, with what that grant also allows.
- **No plan waits for the lead.** Nothing returns to the lead before the code is finished: his story spec and split are precise enough to code from (each task's acceptance observable, its paths complete, every decision taken), the developer's agent writes the task's spec, `factory spec-check` passes it and the second-family reviewer argues it, then `factory code-gate` opens the coder's gate. The lead approves at the pull request: against the task's acceptance and the story's spec, an addition beyond the task seen under SCOPE. A defect there goes back to the developer (the task Active again, a comment saying what to fix) or becomes a Bug or a Task assigned to the developer, linked to the pull request.
- **On a team**, the lead approves enhancements, and each task at its pull request. A developer's daily questions are answered by the developer for their own task branch and otherwise by the lead; what is still open goes on the work item to the lead. Where these rules ask for a step on a developer's own PC (a question, a commit, a push of their own task branch), the lead, or the developer for their own task branch, gives the word. Shared branches, a story's state, a new table or mechanism, and these rules stay the lead's.
- **Change exactly what was asked.** Never propose a change to a person's own tool settings they did not ask about; a needed side note is one line of fact.
- **A rule nobody follows devalues the rules beside it.** A rule a machine can check becomes a check; each correction the lead makes is logged in the work folder, so it is never needed twice.

## Every task is registered first
- **The register is the work tracker (Project values: Work tracker), and it lives there alone.** A row is a work item. Every register command is the tracker's command line, each developer with their own token.
- **States, kinds, priorities, sprints and board columns** follow Project values: Work tracker. A work item is Closed only when verified in the environment that Project values: Environments names for verification, against its acceptance criteria; the closing comment says how, and the lane's final spec is posted on the item first as a note. Never Resolved.
- **A finding is a Bug** with its severity and the tag `finding`. A scenario is a Task tagged `scenario`: written as a flow that names its actors, setup, steps, expected result, data changes, notifications and live check, so it can run as a test. A story is a User Story under its Epic, its fields as Project values: Work tracker names them.
- **Every finding gets an item** the moment it is confirmed, however rare, small or old, and whether or not it is fixed now. A report, a lane note or a code comment never stands in for it. Only a finding rejected after checking gets none, and the answer says why.
- **A small finding is fixed where it is found.** It is one no user would see (a stale comment, an unused line, a duplicated helper, a read that takes more than it uses, a fragile test) and it touches no API contract, schema, authorization or data exposure, and nothing a screen shows. It is fixed in the lane that found it, in the same change, with its test where one can hold it, and gets no item and no question. The lane's report lists each one under SCOPE (the file, what was wrong, why small) and the gate checks the list. A suspicion is verified first; one that is not true is dropped with its reason. Everything else still gets its item, and an enhancement among them still waits.
- **Never an item:** small tasks (a file change, a pull or push, a search, a translation); what a guard check enforces; a rule; a wish; delivery mechanics (commit, push, merge, branch, start or stop); a database or infrastructure operation.
- **Every lane has its tracker item from the moment it takes its number**. The item shows each stage once, as a note.

## Keep the cost down
- **The strongest effort level** only for specs, design arguments and debugging an unknown cause; medium or high otherwise.
- **A fresh session per sprint.** When the sprint's pull requests are completed, the agent writes the hand-off note (Project values: Work folder) and says "start a new session". When the context grows large in the middle of a sprint, it says so and asks to compact.
- **The main session runs on the main model** (Project values: Main model and reviewer models); everything else goes to the cheapest worker that does it right.
- **One brief per stretch of work.** Every worker pays its own start-up (the rules and the tool list). Jobs that follow one another without a decision between them go in one brief, never one brief per command.
- **Each agent declares only the tools it needs**, never a wildcard: every tool's definition is paid in its start context. A lean list cut one command agent's start context by 47 %; denying the tools nobody uses saved 16 %; a brief that hands the worker its context and line ranges cut its start-up by 35 %.
- **Save screenshots; read at most one per gate.** An image read stays in the context and is paid again on every later step. The rest are checked through the page's text.
- Output into the context is filtered: test runs by their summary line and failures, file reads by the lines needed.
- **Read the rules first**: `CLAUDE.md` and the `.factory/rules-details/` sections the task touches, before the work and again after a compaction.
- **Several sessions at once:** one coordinates — it orchestrates and keeps the gate and starts no lanes itself; each work item has one writer (its claim). A change that touches another running session is sent to that session.

## Answers
- The result, one small table, then what is not true yet.
- Answer language and digits: per «Project values: Answer language». A technical name is written by its own name, never translated.
- The shape is the constraint:
  - Part 1: the verdict, the number or the path, in one or two sentences. No preamble and no recap of the request.
  - Part 2: one small table, or nothing. A larger table means the detail belongs in a file.
  - Part 3: what was not verified, left out or still standing, in one short paragraph, never dropped for brevity.
  - No second-level headings (one bold lead-in line is allowed) and no status footer repeating the previous answer. A standing fact is said once, and again when it changes.
  - Anything outside the question is one sentence in part 3, or nothing. A stage that produced nothing gets one line.
  - A rejected finding or a corrected claim always carries its reason and is never trimmed.
- An answer that explains a mechanism (a flow the work introduced, a design of several parts, a decision between two shapes, a rule with an order of precedence) carries a diagram where it helps, rendered and never only described. A status answer (a count, a pass, a path) gets none. A concept explained by an analogy uses the `explainer-graphic` skill: one concept, at most fifty words on the graphic, each language on its own line.
- Where an answer mixes business and technical content, business parts (what a user sees, any business question) are plain short sentences; technical questions and details stay in English, and technical terms stay as written.
- Where the answer language runs right to left, no line mixes it with English: such a line displays out of order. Each language goes on its own line.
