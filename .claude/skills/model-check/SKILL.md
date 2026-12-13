---
name: model-check
description: "Before a stage relies on a model: check that it answers, and that its effort is set on the command line, never trusted from a run's success. Use when a model is new to the project, after a CLI or app update, or when a reviewer's answers look empty or off."
---

# model-check

The models and their efforts are Project values: Main model and reviewer models.

## Ping before trusting

- **Codex:** `codex exec -s read-only -m "<model id>" -c 'model_reasoning_effort="<effort>"' --skip-git-repo-check - <<< "Reply with exactly: OK"` — a non-empty `OK` means live. `codex` is the npm global the PC setup installs at the manifest's pin; the setup's «reviewer» item and `factory doctor` run this same ping. A catalogue or registry is not proof: it has listed models that were gone or never existed.
- **A Claude sub-agent:** one Agent call with the model named and the prompt «Reply with exactly: OK».
- Record the date, the CLI version and the answer time beside the project value when a check passes.

## Effort flags are not validated

A CLI may accept any effort value (`xhigh`, `max`, a typo) silently, with no error and no effect. A successful run is never evidence the effort applied: the effort written in the project values, passed on every call, is the only source. Two wrong claims came from this before (an effort reported as working that the model did not have).

## Direct API calls

A token limit applies to direct API calls only: give a reasoning model a `max_tokens` of 8,000 or more, or it fills its reasoning and writes no answer; count only the answer text, never the reasoning, as the model's answer.
