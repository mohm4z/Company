---
name: react-rtl-screen
description: Build or change a screen of the project's React client (frontend/project-web) — an Arabic, right-to-left page, table, form or dialog over the project's API — in the right order and in the right files. Use this whenever the work adds or edits a page, a component, a hook, an API call, a label or a style of the client, or reviews one for right-to-left, theme, state or reuse defects — even if the request only says "build the UI", "add a screen", "add a column to the table" or "make it look right".
---

# A screen in the project's client

The rules are the repository's `CLAUDE.md`, and this file copies none of them: it is the order of work for a screen in
`frontend/project-web` and the files each step touches. Every part ends with the sections of `CLAUDE.md` it follows, cited by
name — read the section before doing the part. A path that starts `src/` is under `frontend/project-web`.

## 1. The files of a screen, in order

1. **The answer's type** — `src/shared/api/types/<resource>.ts`, re-exported by `src/shared/api/types/index.ts`. Search the
   folder first; a type that exists is extended.
2. **The call** — one function for the endpoint in `src/shared/api/endpoints.ts`.
3. **The key and the hook** — the key in `src/shared/api/queryKeys.ts`, the hook in the resource's own file beside it
   (`src/shared/api/queues.ts` shows the shape: the query, its key, its call, and the invalidation its writers use).
4. **The feature folder** — `src/pages/<feature>/`: the screen files at its root, its other components in `components/`,
   its hooks in `hooks/`.
5. **The route** — `src/app/routes.tsx`; `src/app/router.tsx` builds the router from it.
6. **The test** — beside the file it tests, written first and seen failing before the code exists.

Follows «Where a file lives» and «Reuse is proved, and data access has one home».

## 2. Right-to-left

`frontend/project-web/index.html` opens with `<html lang="ar" dir="rtl">`: a screen sets no direction of its own, and its CSS
has no opinion about sides.

- Logical properties only: `margin-inline-start`, `padding-inline-end`, `border-inline-start`, `inset-inline-start`,
  `text-align: start`. A `margin-left`, a `padding-right`, a `left:` or a `right:` in a diff is a defect waiting for its
  screen.
- Flex and grid follow the direction by themselves; reach for them before any positioning.
- An icon that encodes a direction (back, next, an arrow, a chevron) mirrors. An icon that encodes a thing (search, print,
  a calendar) does not — a mirrored magnifying glass is the classic sign that nobody looked.
- An identifier or a number inside Arabic text is isolated, or the bidi algorithm reorders its punctuation: `(ABC-123)`
  reads `)ABC-123(`. In a table set the column's `ltr` (`Column.ltr` of `DataTable`): the column stays where an Arabic
  reader expects it and the value inside reads correctly. A plate is `Plate`; any other run is `<span dir="ltr">…</span>`.

Follows «Code quality standard» (usability).

## 3. Labels and messages

- Every word a person reads comes from `src/shared/i18n/ar.ts`. Search it for the word first, then add the key beside its
  neighbours; a function there builds a sentence that carries a value.
- The sentence that confirms a write is a key under `ar.done`, shown through `useToast`.
- A failure shows the server's own message as it came — `ErrorState` for a screen that could not load, the toast's
  `danger` for an action that failed.

Follows «the project's words», «API responses» and «Errors».

## 4. Dates

- A date becomes text, and text a date, through `src/shared/utils/dates.ts` and nothing else: `fmtDate`, `fmtDateTime`
  and `fmtTime` for display, `toHijriLabel` and `hijriDayText` for the Hijri reading, `dayStartIso` and `dayEndIso` for a
  filter's range. A format that is missing is added there.
- A date input is `DateBox` of `src/shared/ui`: the form keeps the Gregorian day and the Hijri reading is only shown.
- `src/shared/utils/dates.guard.test.ts` fails on a formatter written anywhere else.

Follows «One approach, never two» (the date bullet).

## 5. Talking to the API

- Requests go through `api<T>` of `src/shared/api/client.ts`, called from `endpoints.ts`; a page reads through the
  resource's hook (part 1).
- A failure arrives as `ApiError`: the catalogue's code, the server's message, the HTTP status, the fields it names, and
  the answer's reference (its error id or trace id) the failure body carries (Project values: API envelope); no
  correlation header is read. Hand it to `ErrorState` or to the toast, which shows it beside the message.
- Errors that name a field go onto the form's own inputs through `src/shared/api/fieldErrors.ts` (`applyFieldErrors`).
- A list that pages gives `DataTable` its `page`, `pageSize`, `count` and `onPage`; the page asked for goes to the server
  with the hook's arguments.
- The port is the shell's: `src/shared/api/client.ts` sends the chosen one with every request, and the shell draws
  `PortRequired` in place of a screen that needs a port and has none. A screen adds no picker.
- Whether an action is offered comes from the server's answer for that row or that page; the screen reads the flag.

Follows «API responses», «Errors», «The screen offers exactly what the server accepts» and «The authority split».

## 6. Both themes, and the tokens

- Colours, sizes, spacing and fonts come from `src/shared/styles/tokens.css` as `var(--…)`. A value that is missing is
  added there, in both blocks: the light one under `:root`, the dark one under `:root[data-theme='dark']`.
- The theme is `data-theme` on `<html>`: `frontend/project-web/public/theme-init.js` sets it before the first paint and
  `src/shared/theme.ts` (`useTheme`, `applyTheme`) changes it afterwards.
- Look at every screen you touch in both themes, at each entry of the support matrix, before it is called done.

Follows «Support matrix and accessibility».

## 7. States and shared components

Everything below lives in `src/shared/ui` (`src/shared/ui/index.tsx` exports the components); search the folder before
writing a component, and add a prop where one screen differs.

- The four states of a read: `Loading`, `Empty`, `ErrorState` (with `onRetry`), and the screen itself. `NoAccess` and
  `PortRequired` are the shell's.
- A form: `FormGrid` for the layout, `Field` around every control (its label, its hint, its error), `Input`, `Textarea`,
  `Combo` and `Check` in place of the native select and checkbox, `DateBox`.
- A table: `DataTable` with its `columns`, `rowKey`, `loading`, `error` and `onRetry`; `TableToolbar` above it.
- A dialog: `Dialog`. A question before a destructive action: `useConfirm` (`src/shared/ui/confirm-context.ts`), naming
  what will happen. A result: `useToast` (`src/shared/ui/toast-context.ts`).
- Status is a `Pill` — a colour and a word together.

Follows «One concept, one source of truth» and «Code quality standard».

## 8. Before calling it done

- The three client checks of `factory.json` `verify`: the types, the suite and the build —
  the scripts `typecheck`, `test` and `build` of `frontend/project-web/package.json`. In a lane the suite runs through the
  lane's wrapper config, as that document says.
- The guards run with the suite; read the one your change meets when it fails: `src/clientTree.guard.test.ts` (a file
  outside its place), `src/shared/api/resourceHooks.guard.test.ts` (a call or a key outside its hook),
  `src/shared/utils/dates.guard.test.ts` (a date formatted elsewhere), `src/app/screens.a11y.test.tsx` (every routed
  screen drawn and read by axe — a new violation fails it) and `src/shared/ui/a11y.test.tsx` (the shared controls worked
  by keyboard).
- The report lists every new type, call, key, hook, component, CSS rule and `ar.ts` key, with what was searched first.

Follows «Delivery» (CHECK) and «The pipeline» (the gate).
