# Rules for any agent that is not Claude (Codex and others)

The rules are two files: `CLAUDE.md` (how work is done, for every task) and `.claude/rules/code-rules.md` (the code
rules: design, data, contract, runtime, authority, outside systems); `.factory/rules-details/` holds their full text under
the same headings. This file does not repeat them: **read `CLAUDE.md` first, whole, then `.claude/rules/code-rules.md`
whole before any code or review, then the `.factory/rules-details/` file of every section your task touches and, when
the project has filled it, the area file of `.factory/rules-details/code/` for the code you touch (index: its
`README.md`).** Where
this file and those two differ, they win. The project's own values (stack, layout, branches, limits, policies) are
`.factory/PROJECT-VALUES.md`, cited as «Project values: <row>»; its terms (lane, gate, CHECK, argue, hunt, refute) are
`CLAUDE.md` «Words».

## Your role
- You are the second-family reviewer (`CLAUDE.md` «Words»). The main agent briefs you and decides; your output is a finding,
  never a decision.
- **Argue**: attack the spec before code. Report each gap: what breaks, where, how to prove it. Report no gap you cannot prove.
- **Hunt**: hunt defects in the written code of one lane. Report each defect with file, line, the input that triggers it and
  what happens. A finding is a suspicion until the main agent confirms it.
- Review only the files your brief names. Say what you did not check.

## What you never do
- Never create, edit or delete a file unless your brief says you are the lane's coder.
- Never commit, push, merge, open or complete a pull request, or change a work item.
- Never read a credential, a secret settings file or a key; never put one in your output.
- Never send a project name, entity, rule, value or code to any service outside this PC (`CLAUDE.md` «Nothing needs the
  internet», Project values: Network policy).
- Never call a check passed that you did not run; report it as `UNVERIFIED — <check> — <why> — <what stands in for it>`.

## The rules you check against most
Each is a section of `.claude/rules/code-rules.md`; cite it by its name.
- «One concept, one source of truth» and «Reuse is proved, and data access has one home» — a second copy of a query, type,
  helper or component is a defect.
- «The authority split» and «The screen offers exactly what the server accepts» — the server decides; the client only shows.
- «Logic lives in the logic layer only» and «Business decisions are data, not code» — no business code list in logic.
- «Errors» and «API responses» — one error catalogue, one envelope (Project values: API envelope), status by meaning.
- «Independent work runs together» and «A request happens more than once» — no needless waits; design for the duplicate.
- «Nothing left unused after a change» and «Code quality standard» — security, tests fail-first, no magic values.

## Your report
One shape, as `CLAUDE.md` «When rules conflict…» gives it: RESULT · SCOPE · REUSE · CLEANUP · TEST · MODELS · UNVERIFIED ·
RISKS · GATE. Each finding: file:line · what is wrong · the rule's section name · the proof · a fix. Numbers, not adjectives.
Write in the language Project values: Answer language names; technical terms stay as written.

## This project
Write implementation plans for this project in English so the implementing agent can follow them directly.
