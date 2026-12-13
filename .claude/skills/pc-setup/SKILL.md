---
name: pc-setup
description: Set up this PC for the developer — Claude runs .factory/tools/dev-pc/setup.ps1 itself and walks them through it one step at a time. Use when the user says "start the setup", "set up this PC", "setup this PC", "ابدأ التجهيز", "جهّز الجهاز" or "جهز الجهاز", when a notice says this PC isn't set up yet, on a freshly cloned PC, or when factory doctor fails or a tool is missing.
---

# Set up this PC

You run the setup; the developer never runs a script or answers y/N in a terminal. You run the script, read its checklist,
explain each line, and ask the developer only for what only a person can do: press Yes on a Windows permission window (UAC),
type the token in Notepad, sign in (Claude, Azure, the reviewer Codex). Answer in the project's answer
language («Project values: Answer language»), short and plain, one step at a time. Paths and commands stay as
written.

**You never read**, open, print or repeat the token file (`factory.env`, `pilot.env`) or `blocked-words.txt`, and never ask the
developer to paste a token into the chat. Notepad is where they type the token; the script never reads it.

**The blocked words are the project's**, never a developer's step: the lead adds them in the project setup (the
`project-setup` skill) and commits the list, so this PC gets it with the clone and every pull. Neither you nor the script
opens, creates or asks for it, and a word of it is never printed.

**Setup mode.** Until Python answers, or while the project has no blocked-words list yet (setup mode), every message reaches
you with a notice that messages are not checked for blocked words (FACTORY.md «Accepted risk: unchecked prompts while a PC is not set
up»). Without Python the only tool call allowed is the setup script itself, exactly as the notice's context
gives it (the clone's full path, quoted, optionally `-Check`): run nothing else until Python answers.

The command, from the clone's root (use the full path the notice gives when Python is missing):
`powershell -NoProfile -ExecutionPolicy Bypass -File .factory\tools\dev-pc\setup.ps1`
Run it with a long timeout (600000 ms): an install can take minutes, and the script waits while Notepad is open.

1. **See where the PC stands.** You run it with `-Check` (`setup.ps1 -Check`): it changes nothing and prints a numbered
   checklist, `✓` done, `✗` still to do (the line says how), `-` not checked. Tell the developer in two lines how many items
   are left and what you will do first.
   - **Who and where are never asked.** The `pc name` line reads «this PC: <COMPUTERNAME>; you: <Azure display name>»:
     the PC is this computer's own name and the person is the one the Azure token names. Never ask for a PC's name, a
     person's name or a folder, and never move the clone: it stays where the developer cloned it, and lanes go beside it.
     Before the token is set, the line says the person comes once the «token file» item is done; it is never `✗`.
2. **Do what the script can do.** Say in one line what it will install or set, tell the developer a Windows permission window
   (UAC) may open, sometimes behind other windows, and that they press Yes; then you run it without `-Check`. Read its output
   and explain each `✓`/`✗` line in plain words.
   - An `asked:` line is a question only the developer answers (an optional tool, removing a broken npm Claude): ask it as one
     question with the options, the recommended one first; on a yes, you run the script again with `-Install <key>` (the key
     the line names; several: `-Install a,b`).
3. **What only the developer can do.** For each one still `✗`, say exactly what to click or type, wait for their «done», then
   you run `-Check` again and confirm that line turned `✓` before the next:
   - **The token.** The script opens the token file in Notepad and prints the scopes to tick. In Azure DevOps: the user icon
     (top right) → Personal access tokens → New Token → this organisation → Scopes: Custom defined (Show all scopes) → tick
     each scope of the one list (`factory scopes --list`), one per line as you read them out:
     Token scopes, developer: **Code: Read & write** · **Work Items: Read & write** · **Project and Team: Read** · **Identity: Read** (optional: names straight from Azure; without it they come from the team's roster).
     The lead ticks the lead's list instead (`.factory/docs/dev-cycle.md` §1). Then Create → copy; in Notepad paste it after
     `AZDO_PAT=`, save, close.
   - **The token's scopes.** Right after, the script probes each scope live: one line per scope, `✓`, or `✗` with its name
     and the fix. For each `✗`, tell the developer exactly: «Edit the token in Azure, tick <scope>, Save; the token itself
     does not change»; on their «done» you run `-Check` again (or `factory scopes`): the token is never asked for again.
     The PC is not ready while a scope is `✗`. A line that says UNVERIFIED is read out as such, never as a tick.
   - **The blocked words** are information only, never a step: `✓ blocked words: from the project (N)`, or
     `- waiting for the lead's project setup` while the project has none yet (say so once; nothing to do on this PC).
     A `✗` line here is an old local copy from before the list was the project's, holding words the project's list lacks:
     `git pull` is refused while it is there. Ask the developer to send the lead the words on the lines it names (never
     printed, never in this chat), then to delete that copy; you run `git pull` and `-Check` again. When the project's list
     holds every word of the copy, the script removes it itself and the line says so: you run `git pull`.
   - **Claude's sign-in.** In a new terminal: `claude`, then sign in in the browser it opens. You check with
     `claude auth status`. A line that says the npm install is broken: ask, then `-Install claude-native`.
   - **Azure Repos.** You run `git -C <clone> fetch origin`: the browser opens once; the developer signs in with the Azure
     account.
   - **The reviewer** (`[reviewer]`): Codex, the second-family reviewer every task's argue needs. The script installs it
     itself (`@openai/codex`, at the one version `dev-pc.manifest.json` pins), then the person's one step is the sign-in: «open
     a new terminal, run `codex login` and sign in in the browser with your own account»; on their «done» you run `-Check`
     again, which pings it the `model-check` way (a one-word answer at the project's model and effort). Never read, open or
     print Codex's credential: `codex login status` answers for it. The PC is not ready while `[reviewer]` is `✗`: read its
     reason out as it is (not installed, another version, not signed in, no model in factory.json, no answer).
   - **The person.** Once the token is in, run `-Check` again: the `pc name` line now names the developer as Azure knows them.
4. **Finish.** When `-Check` shows no `✗`: a **new terminal** sees the new PATH and variables, so ask the developer to open
   Claude again in the clone if `factory` is not found; then you run `factory doctor`. No FAIL: say «الجهاز جاهز» (the PC is
   ready). A WARN is read out with its fix; a FAIL sends you back to the item it names.
