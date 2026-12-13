"""The gates: migration-gate (the generator check and the migration manifest), the guard-manifest comparator, and deploy-gate
(the build manifest, the environment order, the receipts and the rollback authorization)."""
import hashlib
import json
import os
import time

from . import evidence
from . import paths as P

ENV_ORDER = ["test", "sit", "qa", "uat", "preprod", "prod"]
ROLLBACK_ROLES = {"lead", "platform-delegate"}
MIGRATION_KINDS = {"expand", "contract", "data"}


# ---------- migration-gate ----------

def migration_gate(changed, data_cfg, manifest=None):
    """Problems with a change's migrations. data_cfg: model_globs, migrations (folder glob), snapshot glob."""
    model = [f for f in changed if P.matches(f, data_cfg["model_globs"])]
    migs = [f for f in changed if P.matches(f, [data_cfg["migrations"]]) and not P.matches(f, [data_cfg["snapshot"]])]
    snap = [f for f in changed if P.matches(f, [data_cfg["snapshot"]])]
    problems = []
    if model and not migs:
        problems.append("a model-only change with no migration: %s" % ", ".join(model))
    if migs and not model:
        problems.append("a migration with no model change (only the pinned generator writes migrations): %s" % ", ".join(migs))
    if migs and not snap:
        problems.append("a migration without the model snapshot it was generated with")
    entries = {e.get("id"): e for e in (manifest or {}).get("migrations", [])}
    for m in migs:
        mid = os.path.splitext(os.path.basename(m))[0]
        if mid.endswith(".Designer"):
            continue
        e = entries.get(mid)
        if e is None:
            problems.append("migration %s has no entry in the migration manifest" % mid)
            continue
        if e.get("kind") not in MIGRATION_KINDS:
            problems.append("migration %s: kind must be one of %s" % (mid, sorted(MIGRATION_KINDS)))
        if not isinstance(e.get("reversible"), bool):
            problems.append("migration %s: say whether it is reversible" % mid)
        if not e.get("applies_to") or set(e["applies_to"]) - set(ENV_ORDER):
            problems.append("migration %s: applies_to must name environments from %s" % (mid, ENV_ORDER))
        if e.get("kind") == "contract" and not e.get("after"):
            problems.append("migration %s: a contract names the expand it follows (after)" % mid)
    return problems


# ---------- the guard-manifest comparator ----------

def guard_manifest_check(manifest, changed, results):
    """Compares the guards the runner executed, and their outcomes, with the approved manifest. Not applicable is derived from
    the diff, never from the PR. results: {guard name: outcome} with outcome passed, failed or skipped."""
    problems = []
    for g in manifest["guards"]:
        when = g.get("applies_when", "always")
        applicable = when == "always" or any(P.matches(f, when) for f in changed)
        outcome = results.get(g["name"])
        if not applicable:
            continue
        if outcome is None:
            problems.append("guard %s applies to this diff and did not run" % g["name"])
        elif outcome != "passed":
            problems.append("guard %s %s" % (g["name"], outcome))
    if "GuardManifestAgreement" not in results:
        problems.append("the comparator's own agreement test did not run")
    return problems


# ---------- deploy-gate ----------

def _sha(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def manifest_digest(manifest_path):
    return _sha(manifest_path)


def _receipts(receipts_dir):
    out = []
    if os.path.isdir(receipts_dir):
        for n in sorted(os.listdir(receipts_dir)):
            if n.endswith(".json"):
                with open(os.path.join(receipts_dir, n), encoding="utf-8") as f:
                    out.append(json.load(f))
    return out


def deploy_check(manifest_path, env, receipts_dir, artifacts_dir=None, mode="deploy", authorization=None, change_record=None):
    """Problems that refuse a deployment (or a rollback) of this manifest to env; empty means it may go."""
    with open(manifest_path, encoding="utf-8") as f:
        man = json.load(f)
    problems = ["manifest: " + e for e in evidence.schema_errors(man)]
    if env not in ENV_ORDER:
        return problems + ["unknown environment %s" % env]
    digest = manifest_digest(manifest_path)
    for a in man.get("artifacts", []):
        if artifacts_dir is not None:
            p = os.path.join(artifacts_dir, a.get("name", ""))
            if not os.path.exists(p):
                problems.append("artifact %s is missing" % a.get("name"))
            elif _sha(p) != a.get("sha256"):
                problems.append("artifact %s differs from the manifest's digest" % a.get("name"))
    rec = _receipts(receipts_dir)
    if mode == "deploy":
        if not man.get("full_suite_run"):
            problems.append("the candidate has no protected full-suite run")
        idx = ENV_ORDER.index(env)
        if idx > 0:
            prev = ENV_ORDER[idx - 1]
            if not any(r["env"] == prev and r["manifest_digest"] == digest and r["mode"] == "deploy" for r in rec):
                problems.append("no %s receipt for this manifest: promotion goes %s" % (prev, " -> ".join(ENV_ORDER)))
        if env == "prod" and not change_record:
            problems.append("production needs its change record")
    elif mode == "rollback":
        a = authorization or {}
        if a.get("role") not in ROLLBACK_ROLES or not a.get("by") or not a.get("reason"):
            problems.append("a rollback needs an authorization by the lead or the platform delegate, with the reason")
        if not any(r["env"] == env and r["manifest_digest"] == digest and r["mode"] == "deploy" for r in rec):
            problems.append("the rollback target was never deployed to %s: no receipt to return to" % env)
        if a.get("checkpoint") and not any(r.get("id") == a["checkpoint"] for r in rec):
            problems.append("the rollback checkpoint %s is not a receipt" % a["checkpoint"])
    else:
        problems.append("unknown mode %s" % mode)
    return problems


def write_receipt(manifest_path, env, receipts_dir, mode="deploy", change_record=None, run_id=None, now=None):
    """The receipt, written at cutover: what went where, from which manifest."""
    with open(manifest_path, encoding="utf-8") as f:
        man = json.load(f)
    os.makedirs(receipts_dir, exist_ok=True)
    rid = "DR-%s-%s-%d" % (env, man.get("version", "x"), len(_receipts(receipts_dir)) + 1)
    r = {"id": rid, "env": env, "mode": mode, "version": man.get("version"), "manifest_digest": manifest_digest(manifest_path),
         "commit": man.get("commit"), "change_record": change_record, "run_id": run_id,
         "at": now or time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())}
    with open(os.path.join(receipts_dir, rid + ".json"), "w", encoding="utf-8") as f:
        json.dump(r, f, indent=1)
    return r
