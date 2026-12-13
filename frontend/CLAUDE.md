# Frontend — the rules of this folder

Loaded only when work enters `frontend/`. This is the short form of [`frontend.md`](../.factory/rules-details/code/frontend.md)
(folders, import rules, API hooks, forms, UI, i18n, styles, tests) and of rules 6.4 and 6.7 of
[`security-permissions.md`](../.factory/rules-details/code/security-permissions.md). The decisions taken so far are the "Differences" list
in `README.md`. Where this file and an area file differ, the area file
wins and this file is corrected in the same change. The rules of every folder are `../CLAUDE.md` and
`../.claude/rules/code-rules.md`.

Stack: React 19 + Vite + TypeScript, React Router, SCSS Modules, TanStack Query, React Hook Form + Zod, i18next (ar/en, RTL), Vitest + Testing Library + MSW. No Redux, no global store.

## Where code goes
- Business screens: `src/modules/<module>/features/<feature>/` (vertical slice). Create with `npm run generate:feature -- <module> <feature> [page|action]`, never by hand.
- New module: `npm run generate:module -- <name>` (registers it in `src/app/modules.ts`).
- Shared by features of one module: `modules/<m>/shared/`. Shared by modules: `src/shared/` only if business-agnostic.
- `src/app/` is wiring only (providers, router, layout, auth pages). No business logic.

## Hard rules (ESLint / stylelint enforce them: run `npm run lint`)
- Imports follow frontend.md «Import boundaries (ESLint boundaries, default: disallow)». A module never imports another module; `app/` imports a module only through its `index.ts`; features import other features only through their `index.ts`.
- Backend calls: only through generated clients (`npm run generate:api -- --project <service>` after an API change), wrapped in the feature's `/api` folder. Never edit `src/shared/api/generated/`. The one approved handwritten call is Web.Bff's `GET /api/jobs/overview` (`modules/jobs/shared/api/jobsOverview.ts`): Web.Bff publishes no OpenAPI document for it. Do not copy it for a service endpoint (frontend.md «Calling the backend»).
- Query keys come from `modules/<m>/shared/api/queryKeys.ts`; mutations invalidate through them.
- Components in `/components`: props in, events out, no API calls.
- `localStorage` and the token: only `shared/auth/tokenStorage.ts`. Env: only `shared/config/env.ts`.
- UI imports from `@shared/ui` only. Styles: `@use '@shared/styles' as *;`, CSS variables for colors/spacing, logical properties only (no left/right) for RTL.
- Permission checks in UI: `<Can>` / `usePermissions()` from `@shared/auth/permissions` (show/hide only; the API enforces). Route permissions: `handle: { permission }` in `routes.tsx` (one code, or a list meaning ANY of them, e.g. View or Manage; same for `nav.ts`). A rule may use `*` for one whole segment (`*.Jobs.View`); `<Can>` / `has()` take exact codes only.
- All user-facing text through i18n (`shared/i18n/locales/{ar,en}/<module>.json`). Arabic is the default locale.
- Every feature ships with its `<feature-name>.test.tsx`.

## Commands
`npm run dev` · `npm run build` · `npm test` · `npm run lint` · `npm run typecheck` · `npm run generate:api`
