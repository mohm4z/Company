---
name: lead-intake
description: "The team lead turns a hand-written request (an email, a message, a note, never reviewed) into a clarified spec on Azure Boards, asking the lead every unclear point instead of guessing. Use when the lead says 'new request', pastes a requirement, or gives a file with one. Ends by handing over to lead-split."
---

# lead-intake — a hand-written request becomes a clarified spec

**Who runs it:** the team lead, in a Claude Code session opened in the product repository (main, up to date).
**Input:** the request as it came — a file path, or text the lead pasted (save it first, word for word, to a file outside the repository, e.g. `requests/<yyyy-mm-dd>-<two-words>.txt` on the lead's PC).
**Output:** one parent work item on Boards holding the request as received and the clarified spec; a `SPEC.md` beside the request file.

## How

1. **File it at once, as received.** `factory request <request file>` — the parent item is created (a User Story tagged `request`, the text untouched). Say its id. Running it again finds the same item by its title.
2. **Read before asking.** Read the repository's `AGENTS.md`, `docs/ARCHITECTURE.md`, the glossary (`guards/glossary.json` if present) and the contract (`contracts/`). For every noun and verb in the request, search the code: what exists already (an entity, a state, an endpoint, a screen, a permission), what is new, which words the request uses that the glossary bans. Write down what you searched.
3. **List what the request does not decide.** Typical gaps: who may do it (roles, ownership); which states allow it and which refuse it; what each refusal answers; what is stored or changed; what other systems or screens see; what the screen shows (loading, empty, error, success, confirmation); limits and volumes; what is explicitly out of scope. A point the code already decides is not a question — cite the code instead.
4. **Ask the lead, never guess.** One AskUserQuestion per point, 2–4 options each, the recommended option first and marked "(Recommended)", each option one concrete example. Points about the business go to the lead; technical points you decide yourself and say why in the spec. If the lead does not know, the point stays open and the spec is not filed.
5. **Write `SPEC.md`** beside the request file, in exactly these sections (spec-check reads them):
   - `## Story` — the request quoted, the date it was read (yyyy-mm-dd), then each answer as `- yyyy-mm-dd · question → answer (lead)`.
   - `## Acceptance` — numbered criteria `AC-1`, `AC-2`… each one observable (an answer, a state, a screen state), each decided:
     the developers' agents code from it without asking, and no plan comes back before the pull request. `spec-check` refuses a
     criterion with an open point (TBD, «etc.», «if needed», «appropriately», a question mark).
   - `## Scenarios` — Gherkin; every scenario preceded by its `@AC-n` tag(s); include every refusal and the screen's states.
   - `## Paths` — the repository globs the whole change may touch, one per line (`- src/Orders.Api/**`).
   - `## Non-goals` — what is out (or `none`).
   - `## Reuse` — what you searched for and what is reused.
   - `## Tests` — which test projects prove which criteria.
   - `## Risks` — what could break, or `none`.
6. **Check and file it.** `factory spec-check SPEC.md` until it prints no problems; then `factory request <request file> --spec SPEC.md` — the spec lands on the same parent item. Say "filed: item N, M criteria" and go on with **lead-split**.

## Never

- Rewrite or "improve" the request text on Boards: it stays as received; the spec is beside it.
- Guess an answer, or carry an open `[NEEDS CLARIFICATION: …]` into the spec (spec-check refuses it).
- Put a password, token or personal number in the request file or the spec (`factory request` refuses them).
