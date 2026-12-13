"""The PreToolUse policy: one decision per tool call, from the session's binding and its trusted role profile.

Fails closed: an unknown tool, an unreadable command, an unreadable binding or claim, a path it cannot place, all deny.
Each profile states what it may write, which programs it may run, which MCP methods it may call and which subagents it may
start; a subagent is judged by its own profile, never more than its host's.
"""
import json
import os
import re

from . import paths as P
from .splitter import split, SplitError

ALLOW, DENY = "allow", "deny"

READ_TOOLS = {"Read", "Glob", "Grep", "LS", "NotebookRead", "TodoWrite", "ToolSearch", "Skill", "AskUserQuestion",
              "TaskCreate", "TaskUpdate", "TaskList", "TaskGet", "TaskOutput", "EnterPlanMode", "ExitPlanMode"}
WRITE_TOOLS = {"Edit", "Write", "MultiEdit", "NotebookEdit"}
RESEARCH_TOOLS = {"WebSearch", "WebFetch"}
AGENT_TOOLS = {"Agent", "Task"}

SECRET_GLOBS = ["**/.secrets/**", "**/.env", "**/*.env", "**/*.pfx", "**/*.pem", "**/*.key", "**/id_rsa*",
                "**/appsettings.*.local.json", "**/.git-credentials"]
PROTECTED = [".git/**", ".claude/**", ".factory/**", ".verify/**", "**/Migrations/**", "pipelines/**",
             "azure-pipelines*.yml", "AGENTS.md", "CLAUDE.md", ".factory/PROJECT-VALUES.md", "factory.json", "guards/**",
             "tests/**/*Guards*/**",
             ".gitignore", "**/*.snk"]

REPORT = ".verify/report.md"
READ_ONLY_PROGRAMS = {"ls", "cat", "head", "tail", "grep", "rg", "find", "wc", "sort", "uniq", "cut", "tr", "echo", "printf",
                      "pwd", "diff", "test", "[", "true", "false", "which", "file", "stat", "du", "basename", "dirname",
                      "realpath", "jq", "less", "more", "tree", "date", "sleep", "cd", "type", "awk", "sed", "xxd", "od",
                      "sha256sum", "md5sum"}
MUTATING_PROGRAMS = {"rm", "rmdir", "mkdir", "touch", "mv", "cp", "tee", "chmod", "ln", "install", "truncate", "dd"}
BUILD_PROGRAMS = {"dotnet", "npm", "pnpm", "node", "python", "python3", "py", "tsc", "vitest", "factory"}
WRAPPERS = {"env", "nohup", "time", "command", "builtin", "exec", "nice", "stdbuf", "xargs", "timeout", "bash", "sh", "eval"}

GIT_READ = {"status", "diff", "log", "show", "rev-parse", "ls-files", "blame", "grep", "merge-base", "describe",
            "cat-file", "shortlog", "branch"}
GIT_WRITE = {"add", "commit", "restore", "stash", "rm", "mv", "clean", "reset"}

FACTORY_AGENT_COMMANDS = {"verify", "evidence", "test-select", "scope-check", "spec-check", "code-gate", "journal", "argue",
                          "hunt", "cost", "result", "boundary-check",
                          "migration-gate"}
ALWAYS_DENIED_PROGRAMS = {"curl", "wget", "az", "kubectl", "helm", "ssh", "scp", "sftp", "nc", "ncat", "telnet", "npx",
                          "sudo", "doas", "su", "runas", "powershell", "pwsh", "cmd", "reg", "sc", "schtasks", "docker",
                          "invoke-webrequest", "iwr", "irm", "certutil", "bitsadmin", "start-process", "taskkill", "kill"}

MUTATING_VERBS = {"create", "update", "delete", "add", "remove", "link", "unlink", "set", "complete", "merge", "run", "queue",
                  "approve", "vote", "reply", "resolve", "close", "reopen", "assign", "move", "edit", "write", "post",
                  "upload", "push", "trigger", "cancel", "abandon", "patch", "put", "manage", "rename"}
READ_VERBS = {"get", "list", "search", "query", "read", "show", "find", "fetch", "describe", "download", "view", "status"}

# Each profile: its authority class, where it may write (globs, with {feature} {item} {run} filled from the binding), the
# programs it may run (None: no Bash), the MCP grants, research rights, and the subagents it may start.
PROFILES = {
    "coder": dict(cls="W", write=["{paths}"], bash=BUILD_PROGRAMS | READ_ONLY_PROGRAMS | MUTATING_PROGRAMS | {"git"},
                  git=GIT_READ | GIT_WRITE, mcp=["playwright:*", "azure-devops:read"],
                  agents={"spec-writer", "pr-reviewer", "qa-verifier", "Explore"}),
    "spec-writer": dict(cls="D", write=["specs/{feature}/tasks/{item}/**"], bash=None, mcp=[], agents=set()),
    "business-analyst": dict(cls="D", write=["docs/specs/**"], bash=None, mcp=["azure-devops:read", "figma:read"], agents=set()),
    "domain-check": dict(cls="D", write=[], bash=None, mcp=[], agents=set()),
    "solution-architect": dict(cls="D", write=["docs/adr/**", "specs/{feature}/**", "{contracts}"], bash=None,
                               mcp=["azure-devops:read", "figma:read"], agents={"critic", "Explore"}),
    "work-item-splitter": dict(cls="D", write=["specs/{feature}/split/**"], bash=None, mcp=["azure-devops:read"], agents=set()),
    "lead-assistant": dict(cls="D", write=[], bash=None, mcp=["azure-devops:read"], agents=set()),
    "critic": dict(cls="R", write=[], bash=None, mcp=[], agents=set()),
    "pr-reviewer": dict(cls="R", write=[], bash=None, mcp=["azure-devops:read"], agents=set()),
    "security-reviewer": dict(cls="R", write=[], bash=None, mcp=[], agents=set()),
    "qa-verifier": dict(cls="T", write=[".verify/{run}/**"], bash=BUILD_PROGRAMS | READ_ONLY_PROGRAMS | {"git"},
                        git=GIT_READ, mcp=["playwright:*"], agents=set()),
    "research": dict(cls="D", write=[], bash=None, mcp=["learn:*"], research=True, agents=set()),
    "Explore": dict(cls="R", write=[], bash=None, mcp=[], agents=set()),
    "unbound": dict(cls="R", write=[], bash=READ_ONLY_PROGRAMS | {"git"}, git=GIT_READ, mcp=[], agents=set()),
}


class Decision:
    def __init__(self, decision, reason, needs_claim=False):
        self.decision, self.reason, self.needs_claim = decision, reason, needs_claim

    def __repr__(self):
        return "%s: %s" % (self.decision, self.reason)


def deny(reason):
    return Decision(DENY, reason)


def profile_for(binding, agent_type):
    """The effective profile: the subagent's own when the call comes from one the host may start, else the session's."""
    host = binding["profile"] if binding else "unbound"
    if not agent_type:
        return host, None
    name = agent_type.split(":")[-1]
    if name not in PROFILES:
        return None, "subagent %r has no profile" % name
    if name not in PROFILES.get(host, {}).get("agents", set()) and name != host:
        return None, "subagent %r is not allowed in a %s session" % (name, host)
    return name, None


def decide(event, binding, agent_def_model=None):
    """event is the PreToolUse input. Returns a Decision; needs_claim marks an allowed write the caller must confirm."""
    tool = event.get("tool_name", "")
    tin = event.get("tool_input") or {}
    if binding and binding.get("_revoked"):
        return deny("the claim on item %s was lost (%s): this session writes nothing more" % (binding["item"], binding["_revoked"]))
    prof_name, err = profile_for(binding, event.get("agent_type"))
    if err:
        return deny(err)
    prof = PROFILES[prof_name]
    cwd = event.get("cwd") or (binding or {}).get("worktree") or os.getcwd()
    root = (binding or {}).get("worktree") or cwd

    if tool in READ_TOOLS:
        target = tin.get("file_path") or tin.get("path") or tin.get("notebook_path")
        if target and _is_secret(target, root):
            return deny("reading a secret file is not allowed: %s" % target)
        if prof_name == "research" and target and P.relative(target, root) is None:
            return deny("the research profile reads only its own folder")
        return Decision(ALLOW, "read")
    if tool in WRITE_TOOLS:
        target = tin.get("file_path") or tin.get("notebook_path")
        if not target:
            return deny("a write with no path")
        why = _write_refusal(target, root, prof, binding)
        return deny(why) if why else Decision(ALLOW, "write inside the item's paths", needs_claim=True)
    if tool == "Bash":
        return _bash(tin.get("command", ""), cwd, root, prof_name, prof, binding)
    if tool in AGENT_TOOLS:
        return _agent(tin, prof_name, prof, binding, agent_def_model)
    if tool in RESEARCH_TOOLS:
        if not prof.get("research"):
            return deny("%s is only for the clean research profile" % tool)
        return _identifier_check(tin, binding)
    if tool.startswith("mcp__"):
        return _mcp(tool, tin, prof_name, prof, binding)
    return deny("unknown tool %r: not in the policy" % tool)


# ---------- writes ----------

def _fill(patterns, binding):
    out = []
    b = binding or {}
    for p in patterns:
        if p == "{paths}":
            out.extend(b.get("paths") or [])
        elif p == "{contracts}":
            # Step 5: the contract is written only on the design item's own docs branch, docs/<item>-<slug>.
            if str(b.get("branch", "")).startswith("docs/%s-" % b.get("item", "-")):
                out.append("contracts/**")
        else:
            out.append(p.format(feature=b.get("feature", "-"), item=b.get("item", "-"), run=b.get("run_id", "-")))
    return out


def _is_secret(target, root):
    rel = P.relative(target, root)
    probe = rel if rel is not None else P.norm(target)
    return P.matches(probe, SECRET_GLOBS) or P.matches("x/" + probe, SECRET_GLOBS)


def _write_refusal(target, root, prof, binding):
    if os.path.basename(str(target)) in ("/dev/null", "nul") or str(target) in ("/dev/null", "NUL", "nul"):
        return None
    rel = P.relative(target, root)
    if rel is None:
        return "write outside the worktree: %s" % target
    if _is_secret(target, root):
        return "write to a secret file: %s" % rel
    if rel == REPORT and prof["cls"] == "W":
        return None                                      # the writer's evidence report; evidence.json stays verify's alone
    allowed = _fill(prof["write"], binding)
    protected = PROTECTED + list((binding or {}).get("protected") or [])
    if P.matches(rel, protected) and not (prof["cls"] == "T" and P.matches(rel, allowed)):
        return "write to a protected path: %s" % rel
    if not allowed:
        return "the %s profile writes nothing" % (binding or {}).get("profile", "unbound")
    if not P.matches(rel, allowed):
        return "write outside the item's paths: %s" % rel
    if prof["cls"] == "W":
        from . import codegate                           # no source before the lane spec passes and is argued
        return codegate.refusal(binding)
    return None


# ---------- Bash ----------

def _bash(command, cwd, root, prof_name, prof, binding):
    if prof.get("bash") is None:
        return deny("the %s profile runs no commands" % prof_name)
    try:
        cmds = split(command)
    except SplitError as e:
        return deny("the command cannot be read with certainty (%s)" % e)
    if not cmds:
        return deny("an empty command")
    writes = False
    cur = cwd
    for c in cmds:
        if not c.argv:
            if c.redirects:
                for op, target in c.redirects:
                    if op not in ("<", "<<<"):
                        why = _write_refusal(P.norm(target, cur), root, prof, binding)
                        if why:
                            return deny(why)
                        writes = True
            continue
        prog = c.program
        for a in c.assignments:
            name = a.split("=", 1)[0].upper()
            if name in ("GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "LD_PRELOAD", "PATH", "FACTORY_BINDING", "FACTORY_BOARDS",
                        "FACTORY_ENV", "PYTHONPATH", "NODE_OPTIONS"):
                return deny("setting %s in a command is not allowed" % name)
        if prog in ALWAYS_DENIED_PROGRAMS:
            return deny("%s is not allowed in an agent session" % prog)
        if prog in WRAPPERS:
            continue                                     # the splitter already returned the wrapped command
        if prog not in prof["bash"]:
            return deny("%s is not on the %s profile's command list" % (prog, prof_name))
        for arg in c.argv[1:]:
            if not arg.startswith("-") and ("/" in arg or "\\" in arg or "." in arg) and _is_secret(P.norm(arg, cur), root):
                return deny("a command touching a secret file: %s" % arg)
        why, w = _program_refusal(c, prog, cur, root, prof_name, prof, binding)
        if why:
            return deny(why)
        writes = writes or w
        for op, target in c.redirects:
            if op in ("<", "<<<"):
                if _is_secret(P.norm(target, cur), root):
                    return deny("reading a secret file: %s" % target)
                continue
            why = _write_refusal(P.norm(target, cur), root, prof, binding)
            if why:
                return deny(why)
            writes = True
        if prog == "cd":
            dest = c.argv[1] if len(c.argv) > 1 else root
            nd = P.norm(dest, cur)
            if P.relative(nd, root) is None:
                return deny("cd outside the worktree: %s" % dest)
            cur = nd
    needs = writes or prof["cls"] in ("W", "T")
    return Decision(ALLOW, "commands within the profile", needs_claim=needs and binding is not None)


def _program_refusal(c, prog, cur, root, prof_name, prof, binding):
    """(reason or None, whether it writes)."""
    args = c.argv[1:]
    if prog == "git":
        sub = next((a for a in args if not a.startswith("-")), "")
        if sub not in prof.get("git", set()):
            return "git %s is not allowed for the %s profile (pushes are a person's)" % (sub or "(none)", prof_name), False
        if sub == "branch" and [a for a in args[1:] if not a.startswith("-")]:
            return "git branch may only list", False
        if sub == "reset" and "--hard" in args:
            return "git reset --hard is not allowed", False
        if sub == "clean":
            return "git clean is not allowed: it deletes what the build and the evidence need (ask the person)", False
        if sub in ("rm", "mv"):
            after = args[args.index(sub) + 1:]
            operands = [a for a in after if not a.startswith("-")]
            for o in (operands[-1:] if sub == "mv" else operands) + (operands[:-1] if sub == "mv" else []):
                why = _write_refusal(P.norm(o, cur), root, prof, binding)
                if why:
                    return why, False
        if any(a.startswith("--git-dir") or a.startswith("--work-tree") or a == "-C" for a in args):
            return "git with another repository or worktree is not allowed", False
        return None, sub in GIT_WRITE
    if prog == "dotnet":
        if len(args) >= 2 and args[0] == "ef" and any(a in ("migrations", "database") for a in args[1:3]):
            return "dotnet ef migrations and database commands are the launcher's", False
        if args[:1] == ["tool"] or args[:2] == ["nuget", "push"]:
            return "dotnet %s is not allowed" % " ".join(args[:2]), False
        if (args[:1] == ["add"] and "package" in args[1:3]) or args[:1] == ["package"]:
            return "a new or changed package is the lead's decision: name it in the report instead", False
        return None, True
    if prog in ("npm", "pnpm"):
        if args[:1] in (["exec"], ["dlx"], ["publish"], ["login"], ["adduser"], ["config"]):
            return "%s %s is not allowed" % (prog, args[0]), False
        if any(a.startswith("--registry") for a in args):
            return "another package registry is not allowed", False
        if args[:1] and args[0] in ("update", "up", "upgrade", "uninstall", "remove", "rm", "un", "add", "dedupe", "prune",
                                    "audit") and (args[0] != "audit" or "fix" in args[1:]):
            return "a new or changed package is the lead's decision: name it in the report instead (npm ci restores)", False
        if args[:1] and args[0] in ("install", "i"):
            # with a package it adds one; bare, it may rewrite the lockfile: either way the manifest is no longer the reviewed one
            return "%s install changes the manifest or the lockfile: use %s ci to restore exactly what is committed" % (prog, prog), False
        return None, True
    if prog in ("node", "python", "python3", "py"):
        if c.heredoc_into:
            return "%s fed a here-document is not allowed" % prog, False
        if not args or args[0] in ("-c", "-e", "-", "--eval", "-m") and not (args[0] == "-m" and len(args) > 1 and args[1] in ("pytest", "unittest")):
            return "%s with inline or standard-input code is not allowed: run a file in the worktree" % prog, False
        script = next((a for a in args if not a.startswith("-")), None)
        if script and args[0] != "-m" and P.relative(P.norm(script, cur), root) is None:
            return "%s may only run a file inside the worktree" % prog, False
        return None, True
    if prog == "factory":
        sub = args[0] if args else ""
        if sub not in FACTORY_AGENT_COMMANDS:
            return "factory %s is a person's command" % (sub or "(none)"), False
        return None, True
    if prog == "find" and any(a in ("-delete", "-exec", "-execdir", "-ok", "-fprint") for a in args):
        return "find with -delete or -exec is not allowed", False
    if prog == "sed":
        # GNU sed's e command runs a program and its w command writes a file, after an address such as 1, $ or /x/.
        scripts = ([args[i + 1] for i, a in enumerate(args[:-1]) if a in ("-e", "--expression")]
                   or [a for a in args if not a.startswith("-")][:1])
        if any(re.search(r"(^|[;{}\s\d$/])[ew](\s|$)", s) for s in scripts):
            return "sed's e and w commands run a program or write a file: not allowed", False
        if any(a.startswith("-i") or a == "--in-place" for a in args):
            files = [a for a in args if not a.startswith("-")][1:]
            for f in files:
                why = _write_refusal(P.norm(f, cur), root, prof, binding)
                if why:
                    return why, False
            return None, True
        return None, False
    if prog == "awk" and any("system(" in a or "print >" in a or "print>" in a or "getline" in a or a.startswith("-i")
                             or a == "--include" for a in args):
        return "awk with system(), getline, output files or in-place editing is not allowed", False
    if prog in MUTATING_PROGRAMS:
        operands = [a for a in args if not a.startswith("-")]
        if prog == "dd":
            operands = [a[3:] for a in args if a.startswith("of=")]
        elif prog in ("cp", "ln", "install"):
            operands = operands[-1:]
        if not operands:
            return "%s with no operand" % prog, False
        for o in operands:
            why = _write_refusal(P.norm(o, cur), root, prof, binding)
            if why:
                return why, False
        return None, True
    return None, False


# ---------- agents, MCP and research ----------

def _agent(tin, prof_name, prof, binding, agent_def_model):
    sub = str(tin.get("subagent_type") or "general-purpose").split(":")[-1]
    if sub not in prof.get("agents", set()):
        return deny("the %s profile may not start the %s agent" % (prof_name, sub))
    model = str(tin.get("model") or agent_def_model or "inherit").lower()
    if "fable" in model:
        return deny("no Fable anywhere")
    allowed = ((binding or {}).get("stage_models") or {}).get(sub)
    if allowed is not None and model not in [m.lower() for m in allowed]:
        return deny("the %s agent runs %s here, not %s" % (sub, "/".join(allowed), model))
    return Decision(ALLOW, "agent %s on %s" % (sub, model))


def _grant(grants, server, method):
    for g in grants:
        gs, _, gm = g.partition(":")
        if gs != server and not server.endswith(gs):
            continue
        if gm == "*":
            return True
        if gm == "read" and is_read_method(method):
            return True
    return False


def is_read_method(method):
    words = set(method.lower().replace("-", "_").split("_"))
    return bool(words & READ_VERBS) and not (words & MUTATING_VERBS)


def _mcp(tool, tin, prof_name, prof, binding):
    parts = tool.split("__", 2)
    if len(parts) < 3:
        return deny("an MCP call with no method: %s" % tool)
    server, method = parts[1].lower(), parts[2]
    if "learn" in server or "microsoft-docs" in server:
        if not prof.get("research"):
            return deny("the Learn MCP is only for the clean research profile")
        return _identifier_check(tin, binding)
    if not _grant(prof.get("mcp", []), server, method):
        return deny("MCP %s.%s is off the %s profile's list" % (server, method, prof_name))
    return Decision(ALLOW, "MCP %s.%s" % (server, method))


def _identifier_check(tin, binding):
    from . import boundary
    raw = boundary.fold_digits(json.dumps(tin, ensure_ascii=False))
    text = raw.lower()
    for ident in (binding or {}).get("identifiers") or []:
        if ident and ident.lower() in text:
            return deny("a research call naming a project identifier is not sent")
    if boundary.hits(raw, []):
        return deny("a research call carrying a date stamp or a board id is not sent "
                    "(«The pipeline — plan, argue, code, verify, hunt, gate»)")
    return Decision(ALLOW, "research call with no project identifier")
