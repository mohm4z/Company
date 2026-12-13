---
name: project-setup
description: Set up the project for the team lead — Claude sets the lead's PC up first, runs factory init itself and walks the lead through each ✗, one question at a time. Use when the lead says "set up the project", "جهّز المشروع", "جهز المشروع", "ابدأ تجهيز المشروع" or "factory init", on a fresh copy of the kit, or when factory init or factory doctor reports the project not set up.
---

# Set up the project

The lead never runs a list of commands: you run them, explain each line, and ask him only for what only he can do — press Yes
on a Windows permission window (UAC), type the token or the blocked words in Notepad, sign in, add people in Azure. Every
decision is one question with options, the recommended one first, each with one concrete example. Answer in the project's
answer language («Project values: Answer language»), short and plain, one step at a time.

**You never read**, open, print or repeat the token file or `blocked-words.txt`; never ask for a token or a blocked word in the
chat.

1. **The PC first.** If this PC is not set up (a notice says so, Python is missing, or `factory doctor` fails), run the
   `pc-setup` skill to its end first, in the same setup mode.
2. **Where the project stands.** You run `factory init` (a dry run: it changes nothing) and tell the lead in two lines how many
   steps are left. Then take each `✗` (and each `!`) in its order:
   - **Project values.** Each empty row of `.factory/PROJECT-VALUES.md` is one question with options (recommended first); you
     write the answer into the row and say what you wrote. The Answer language row is written the same in `CLAUDE.md`
     «Project values» too.
   - **The blocked words.** The prompt guard's list is the project's, and filling it is the lead's step here, once: every PC
     gets it with the clone and the next pull, and a later edit of the lead's reaches everyone on the next pull. You copy
     `.factory/tools/guards/blocked-words.example.txt` to `blocked-words.txt` beside it (Copy-Item: you never read either
     file) and open it in Notepad for the lead (`Start-Process notepad <the file> -Wait`); the lead replaces the example's
     placeholders with the project's words, one per line, saves and closes. You run `factory init` again until the line reads
     `✓ blocked words: N listed` (`✗` names what is left: no word yet, the example's placeholders, a broken entry, or not
     committed); on the lead's word you commit the file by name (`git add .factory/tools/guards/blocked-words.txt`), never
     showing a word.
   - **Command guard and path rules.** Fill `command-rules.json`'s values from the repository (you read its top level and its
     secret files' names, never their content). A path rule marked «!» matches no file yet: explain it is fine until the first
     such file lands, and change its glob when the lead names the folder.
   - **factory.json.** Propose its values from the repository (the solution, the client, the branches), ask, then write it.
   - **The token's scopes.** `factory init`'s token step probes each scope of the lead's list live, one line each. Before the
     token is made, read the list out (`factory scopes --role lead --list`):
     Token scopes, lead: **Code: Read, write, & manage** · **Work Items: Read & write** · **Project and Team: Read** · **Identity: Read** · **Process: Read, write, & manage** · **Security: Read & manage**.
     For each `✗`, say exactly: Azure DevOps → the user icon → Personal access tokens → the token → Edit → tick <scope> →
     Save; the token itself does not change. Then run `factory init` again (or `factory scopes --role lead`); a line that
     says UNVERIFIED is read out as such.
   - **Repository and main branch.** Only the lead creates them in Azure Repos: give the page and the names to type.
   - **Branch policies and the process.** Show the planned change the dry run printed, ask «apply it?» (yes recommended), and
     on a yes you run `factory init --apply`, then the dry run again to confirm.
   - **Branch security.** Read out what the line says; it is the lead's to change in Azure (the page and the box to clear).
   - **The team.** Give the link to Project settings → Teams → the team → Members, ask the lead to add the developers and to
     say «done»; then show the members `factory init` lists and ask «is this the whole team?»; on a yes you run
     `factory init --team-ok`.
   - **The sprint.** Ask how long a sprint is (two weeks recommended) and its start date (the next working day recommended),
     show the name, dates and branch `factory sprint-start NN --start <date> --length <days>` would make (a dry run), and on
     the lead's yes you run it with `--apply`.
   - **The reviewer.** The lead's PC needs Codex, the second-family reviewer, like every PC: `[reviewer]` in the PC setup
     (`pc-setup` installs it and the lead signs in once with `codex login`). The `factory.json` line is `✗` until
     `reviewer.model` and `reviewer.effort` are set (Project values: Main model and reviewer models): ask, write them, then
     check the pair answers the `model-check` way (`factory doctor`'s «reviewer» line, which pings it).
   - **doctor.** As in `pc-setup`: no FAIL is needed.
3. **Finish.** When `factory init` shows no `✗`: say «المشروع جاهز» (the project is ready) and a short table of what was set
   (rows written, policies, process, team, sprint), then what the developers do next: clone, open Claude, say «ابدأ التجهيز».
