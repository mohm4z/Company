"""The evidence-report shape every hand-off to people uses, and the versioned schemas of machine artifacts."""
import json
import re

SECTIONS = ["RESULT", "SCOPE", "REUSE", "CLEANUP", "TESTS", "MODELS", "UNVERIFIED", "RISKS"]

ARTIFACT_SCHEMAS = {
    ("verify", 1): {"tree": str, "base": str, "factory_release": str, "commands": list, "counts": dict, "selection": dict},
    ("review-findings", 1): {"item": int, "revision": str, "findings": list},
    ("hunt-journal", 1): {"item": int, "revision": str, "hunters": list, "findings": list, "digest": str},
    ("publication-record", 1): {"item": int, "generation": int, "branch": str, "head": str, "tree": str, "verify_digest": str},
    ("build-manifest", 1): {"version": str, "commit": str, "tree": str, "artifacts": list, "full_suite_run": str},
    # the qa-verifier's verdict on a coder's report (verify-report): exactly these keys, nothing more
    ("verify-verdict", 1): {"item": int, "claimsChecked": int, "discrepancies": list, "missingFromReport": list, "verdict": str},
    # the refute of a hunt: one verdict per finding, indexes 1..n
    ("refute-verdicts", 1): {"item": int, "findings": int, "verdicts": list},
    # what a task's run did, written by the factory from its journal and evidence, never by a model
    ("task-run-result", 1): {"item": int, "merged": bool, "fix_rounds": int, "seats": list, "tests": dict, "unverified": list,
                             "minors_left": list, "left_for_register": list, "stop_record": str},
}
EXACT = {("verify-verdict", 1), ("refute-verdicts", 1), ("task-run-result", 1)}   # an extra key is refused
VERDICTS = {"matches", "matches-with-minor-gaps", "does-not-match"}
DISCREPANCY_KEYS = {"claim", "found", "file", "severity"}
REFUTE_KINDS = {"confirmed", "refuted", "unsure"}


def missing_sections(text):
    """The report sections absent from the text (each section is a line starting with its name)."""
    found = set()
    for line in text.splitlines():
        m = re.match(r"^\s*(?:#+\s*|\*\*)?([A-Z]+)\b", line)
        if m and m.group(1) in SECTIONS:
            found.add(m.group(1))
    return [s for s in SECTIONS if s not in found]


def find_artifact(text):
    """The last JSON object in the text that has an artifact_type, or None: a model that drafts and then corrects itself
    leaves its answer last."""
    found = None
    for m in re.finditer(r"\{", text):
        depth = 0
        for j in range(m.start(), len(text)):
            if text[j] == "{":
                depth += 1
            elif text[j] == "}":
                depth -= 1
                if depth == 0:
                    try:
                        obj = json.loads(text[m.start():j + 1])
                    except ValueError:
                        break
                    if isinstance(obj, dict) and "artifact_type" in obj:
                        found = obj
                    break
    return found


def schema_errors(obj):
    key = (obj.get("artifact_type"), obj.get("schema_version", 1))
    schema = ARTIFACT_SCHEMAS.get(key)
    if schema is None:
        return ["unknown artifact type %s version %s" % key]
    errs = []
    for field, typ in schema.items():
        if field not in obj:
            errs.append("missing %s" % field)
        elif not isinstance(obj[field], typ) or (typ is int and isinstance(obj[field], bool)):
            errs.append("%s is not %s" % (field, typ.__name__))
    if key in EXACT:
        extra = sorted(set(obj) - set(schema) - {"artifact_type", "schema_version"})
        if extra:
            errs.append("keys not in the schema: %s" % ", ".join(extra))
    if errs:
        return errs
    if key == ("verify-verdict", 1):
        if obj["verdict"] not in VERDICTS:
            errs.append("verdict is not one of %s" % ", ".join(sorted(VERDICTS)))
        for i, d in enumerate(obj["discrepancies"], 1):
            if not isinstance(d, dict) or set(d) != DISCREPANCY_KEYS:
                errs.append("discrepancy %d does not have exactly %s" % (i, ", ".join(sorted(DISCREPANCY_KEYS))))
        if obj["verdict"] == "matches" and (obj["discrepancies"] or obj["missingFromReport"]):
            errs.append("verdict matches with discrepancies or missing items")
    if key == ("refute-verdicts", 1):
        idx = [v.get("index") if isinstance(v, dict) else None for v in obj["verdicts"]]
        if any(not isinstance(i, int) or isinstance(i, bool) for i in idx) or sorted(idx) != list(range(1, obj["findings"] + 1)):
            errs.append("verdicts must cover the findings 1..%d exactly once, got %s" % (obj["findings"], idx))
        for v in obj["verdicts"]:
            if isinstance(v, dict) and v.get("verdict") not in REFUTE_KINDS:
                errs.append("verdict %s is not one of %s" % (v.get("index"), ", ".join(sorted(REFUTE_KINDS))))
    return errs


def task_run_result(item, journal_state, ev, merged=False, unverified=(), minors_left=(), left_for_register=(), stop_record=""):
    """The run's own result, made from the journal and the verify evidence: no model writes it."""
    obj = {"artifact_type": "task-run-result", "schema_version": 1, "item": int(item), "merged": bool(merged),
           "fix_rounds": len(journal_state.get("fix_rounds", [])), "seats": list(journal_state.get("seats", [])),
           "tests": dict((ev or {}).get("counts") or {}), "unverified": list(unverified), "minors_left": list(minors_left),
           "left_for_register": list(left_for_register), "stop_record": str(stop_record)}
    errs = schema_errors(obj)
    if errs:
        raise ValueError("; ".join(errs))
    return obj
