# 11. How we work: branches, commits, plans, reviews, done

The process every developer and every AI agent follows from a request to a merged pull request. Binding articles:
Constitution Articles 11, 12, 13.

---

## 1. Before writing code

1. Read [README.md](README.md) of this knowledge base, the constitution, and the layer files you will touch.
2. Find the reference slice for your kind of work (Constitution 1.1) and read it end to end.
3. Read the plan or status document of the area (`docs/plans/<AREA>-PLAN.md`, `docs/status/WORKFLOW-STATUS.md`, the service's
   `docs/`), and its "still open" section.
4. For anything bigger than one feature in one service (a new service, a new building block, a new kind of
   infrastructure, a change to a rule), write a plan first (§4) and get it agreed.

## 2. Branches

- `main` is always releasable and protected by CI. Nobody commits to it directly.
- One branch per piece of work, cut from the latest `main`:

  | Prefix | For |
  |---|---|
  | `feature/<kebab-name>` | new capability (`feature/background-jobs`, `feature/integration-service`) |
  | `fix/<kebab-name>` | defects, review findings (`fix/round3-next-fixes`) |
  | `docs/<kebab-name>` | documentation only (`docs/ai-knowledge-base`) |
  | `assessment/<kebab-name>` | reviews and assessments that produce findings, not code |

- Keep a branch focused. Unrelated changes go to their own branch and pull request.
- Bring `main` into a long-lived branch with a merge, and resolve conflicts in favour of the rules here.

## 3. Commits

- English, sentence case, imperative or descriptive, no conventional-commit prefix. Start with the area when it helps:

  ```
  Integration service I3: outbound sync path and Sales tax-number verification
  CI: run the gRPC timing tests alone and close a race in the service-token renewal test
  HOW-TO-RUN: Integration browser checks, outbox stop and review before go-live
  ```

- The body explains **why**, in short bullets, and names the plan section or review finding it implements
  (`docs/plans/INTEGRATION-PLAN.md §5`, `round-2 B-01`, `PR 9 review R4`).
- One logical change per commit; the build and tests pass at every commit you push.
- Commits written with an AI agent end with its `Co-Authored-By:` trailer.
- Never commit secrets, `bin/`, `obj/`, `node_modules/`, `dist/`, local settings (`.claude/settings.local.json`,
  `appsettings.*.local.json`).

## 4. Plans (bigger work)

- A plan is `docs/plans/<NAME>-PLAN.md`, written in **English** so an implementing agent can follow it directly
  (root `AGENTS.md`).
- Shape of the existing plans: decisions table (numbered, with the reason), where we start from, architecture,
  data model, messaging, security, phases with deliverables and "done when", then an **As built** note per phase and a
  **Still open** list.
- Work is done in phases (`I0`…`I9`, `J0`…`J8`, `C0`…`C6`): one phase = one or more commits that leave everything green,
  ending with its "As built" note. Start the next phase only after the previous one is verified.
- A design that changes a rule of this knowledge base changes the rule in the same pull request.

## 5. Pull requests

- Title: what it delivers, in English (`Integration service: third-party hub, gRPC service-to-service standard (I0–I9)`).
- Description: what changed and why, how it was verified (commands and results), what is **not** done or not verified,
  links to the plan and findings. PRs written with an AI agent end with the agent's attribution line.
- Every CI job is green. A reviewer goes through [10-TESTING-AND-QUALITY.md §6](10-TESTING-AND-QUALITY.md#6-review-checklist-what-a-reviewer-human-or-ai-checks).
- Review findings get ids (`R1`, `F-012`) and are answered one by one, in code or in writing.
- Merge with a merge commit (the history keeps "Merge pull request #N from …").

## 6. Definition of done

A change is done only when all of these are true:

- [ ] It does what was asked, the way the reference slice does it.
- [ ] Backend: `dotnet build Company.sln` and `dotnet test Company.sln` pass. Frontend: `typecheck`, `lint`, `test`,
      `build` pass.
- [ ] New behaviour has tests; a fixed bug has a test that failed before.
- [ ] Every endpoint is protected as its caller requires (Constitution 6.1), documented in OpenAPI, idempotent on
      create as Constitution 7.3 decides, versioned on update.
- [ ] The frontend client is regenerated if the API changed; texts exist in Arabic and English.
- [ ] Migrations, topics, ACLs, gateway routes, Helm values, CI matrix and launch settings are updated for anything new.
- [ ] Documentation is updated: root README tables (services, ports, topics, features, status), `backend/README.md` or
      `frontend/README.md` where they describe the area, the plan's "As built", and this knowledge base if a rule changed.
      A new document goes in the folder of its kind under `docs/` (Constitution 12.4, `docs/README.md`).
- [ ] It was run: the screen opened and used, or the endpoint called, against the real services when the change is
      observable that way. If something could not be verified, the PR says so plainly.
- [ ] No secrets, no debug leftovers, no commented-out code, no unrelated changes.

## 7. Rules for AI agents (in addition to Constitution Article 13)

1. **Start of a session:** read `AGENTS.md`, this knowledge base's README, the constitution and the layer file of the
   task. Then read the reference slice. Only then plan.
2. **Scope:** do exactly what was asked. If you notice something else that is wrong, report it; do not fix it in the
   same change unless asked.
3. **Truth:** never invent an API, method, setting, package, permission, topic or file. If you are not sure it exists,
   search for it. If it does not exist, say so.
4. **Generators and tools first:** `npm run generate:module|feature|api`, `dotnet ef migrations add`. Never hand-write
   what a generator produces; never edit generated files.
5. **No shortcuts:** never disable a test, an analyzer, a lint rule, `TreatWarningsAsErrors`, a permission check or a
   security setting to make something pass. Never add `#pragma warning disable` or `eslint-disable` without a
   one-line reason next to it and a reviewer's agreement.
6. **Verification:** run the gates for what you changed and report the real output. "Should work" is not done.
7. **Uncertainty:** when two ways look valid, pick the reference slice's way. When the rules do not cover the case, stop
   and ask, or propose a rule change (Constitution Article 12).
8. **Language:** code, comments, docs, commits, plans in English; talk to the developer in their language.
9. **Hand-over:** end with what changed, what was verified and how, and what is left.

## 8. Keeping this knowledge base true

- When code and knowledge base disagree, apply the procedure of
  [README §3](README.md#3-order-of-authority-and-resolving-conflicts): a wrong document in the PR's area is fixed in
  the PR; a code defect found in passing becomes a row of README §5; an approved exception is written into its rule
  with its evidence. Say in the PR which case it was.
- When a new pattern is accepted, it is added here with its reference file and, if possible, a test that enforces it.
- Known differences between the code and these rules are tracked in [README.md §5](README.md#5-known-gaps-between-the-rules-and-the-code)
  until they are fixed.
