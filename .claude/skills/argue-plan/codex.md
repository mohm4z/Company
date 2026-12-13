# Calling Codex for the argue (and the hunt)

The rules (who argues, what may reach it, the round limit) are `CLAUDE.md` «The pipeline» and «Workers — who does what». The model id and its effort are Project values: Main model and reviewer models; this file is the command and its traps.

## Where it is

`codex` on PATH: the npm global `@openai/codex` that the PC setup installs at the one version `dev-pc.manifest.json` pins
(its npmGlobals entry marked «reviewer»), signed in once by the person with `codex login`. Its credential is never read:
`codex login status` answers for it. The PC setup's «reviewer» item and `factory doctor` ping it (the `model-check` skill: a
one-word prompt that must answer `OK`); `factory argue` and `factory hunt` stop before any model is asked when it is missing
or signed out, naming that setup step.

## The command

```bash
timeout 600 codex exec -C "<the task's folder>" -s read-only -m "<model id>" -c 'model_reasoning_effort="<effort>"' \
  --skip-git-repo-check -o ./ARGUE-codex.md - < ./codex-prompt.txt > ./codex.log 2>&1
echo "codex exit=$?"
```

- **The prompt goes on stdin** (`-` and `< file`), never as an argument: a 40,738-byte argument broke Windows' 32,767-character command-line limit.
- **Model and effort on every call.** The owner's `~/.codex/config.toml` is never changed, so nothing is left to its default.
- **`-s read-only` and `--skip-git-repo-check`** on every review; `workspace-write` is never used, since Codex writes no code.
- **The findings come in the final message.** Never ask the model to write a file: under a read-only sandbox it answers only «read-only sandbox». `-o` is written by the CLI from the final message, not by the model.
- **A time limit on every call**: 600 s for the argue, 900 s for a hunt of a large change.
- **A sandbox that cannot open the folder** (seen once): put the spec and the prompt inside the message — «Below are two documents. First the SPEC, then the REVIEW PROMPT. Do exactly what the review prompt says about the spec. Do not use any tool, do not read or write any file» — and keep the same flags.
- **Language:** the prompt ends «Respond in English»; replies once came back in another language without it.
- **Never in the message:** a configuration file holding real values, a credential, or anything `CLAUDE.md` «Nothing needs the internet» keeps on the PC.

## Long prompts and findings live in files

- A long prompt is written to a file in the task's folder and passed by a relative path or on stdin: an inline prompt was silently cut three times, and a sandbox refused a path outside its folder with exit 0 and no output.
- A worker's findings go to a file (`ARGUE-codex.md`, `HUNT.md`): stdout is cut, and a cut review looks like a short one.
- A wrapper's exit is not the step's: read the file it should have written before calling the step done.
