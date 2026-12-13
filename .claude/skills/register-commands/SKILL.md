---
name: register-commands
description: The work tracker's register through the factory CLI — read an item with its story (show), add rows from a file (add), comment (note), move to Active or Closed (activate, close), and the lead's one-time field setup. Use whenever a finding, task or bug must be registered, a row's story read before a spec, or a row's state changed.
---

# The register's commands

The tracker is the one register (CLAUDE.md «Every task is registered first»). Every command runs from the kit's root with
`PYTHONPATH=tools`, signs in with the token file `FACTORY_ENV` names, and is pinned to the one project. Text is always given
in a file, never on a command line, and is scanned before it leaves: a key, token or password-shaped string stops the command
with nothing sent.

| Command | What it does |
|---|---|
| `python -m factory show <id> [<id> …]` | Prints each item as JSON: id, kind, state, title, description, acceptance criteria, tags and parent, as plain text. Read only. Exit 1 when an id cannot be read. |
| `python -m factory add <rows.json>` | Creates the rows of a JSON list. Each row: `type` (Epic, Feature, User Story, Task, Bug, Enhancement), `title`; optional `description`, `acceptance`, `parent` (an id), `tags` (`a; b`), `severity` (`1 - Critical` … `4 - Low`), `iteration` (a path, or `current`), `area`, `assigned` (the person the item goes to), `pr` (the pull request a review finding came from: named at the head of the description). Every row is checked before any is sent; a row whose kind and title already exist is kept, so running it twice creates nothing. |
| `python -m factory note <id> --file <note.md>` | Adds the file's text to the item's history. |
| `python -m factory activate <id>` | Moves the item to Active. A Closed item is not reopened here: that is the lead's step on the board. |
| `python -m factory close <id> --file <note.md>` | Moves the item to Closed with the note, which says where it was verified (Project values: Environments). |
| `python -m factory setup [--apply]` | The lead's, once per project: the kit's fields (`Custom.Factory*`) on the project's inherited process and on Task, Bug, User Story and Enhancement. A dry run without `--apply`; safe to run again. A system process stops it with the one manual step (make an inherited child, move the project to it). The token needs the lead's «Process» scope (`factory scopes --role lead --list`). |

## Rules the commands hold

- A finding is a Bug with a Severity and the tag `finding`; `add` refuses one without both.
- An unknown key in a row is refused, never ignored (a misspelt key would drop a field in silence).
- Every write is revision-checked: a change in between reads the item again once, then stops.
- The commands never print the token; a refusal names what to fix.

## When to use which

- Before a spec: `show <row>` (the scout does this; `.claude/skills/scout/PROMPT_SCOUT.md`).
- A confirmed finding: write its row to a file and `add` it at once.
- Work starts on a row: `activate`; it is verified on the environment: `close` with the note.
