# Skills archive

A skill moved here is kept in the repository and out of Claude Code's reach: only `.claude/skills/` is loaded, and every
description there is paid for at every session and sub-agent start (`factory doctor` prints the cost).

- Move a skill with `git mv .claude/skills/<name> .factory/tools/skills-archive/<name>`, and add one line below: the name, the date,
  who decided, and why.
- Bring it back the same way, and delete its line.
- A personal copy in `<home>/.claude/skills/` of a kit skill shadows the kit's; `factory doctor` reports it.

| Skill | Archived on | Decided by | Why |
|---|---|---|---|
