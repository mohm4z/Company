#!/usr/bin/env python3
"""PR 9 review R4: proves that CI really executed the Oracle-backed test projects.

Every Oracle test in these projects is gated by a fact attribute that *skips* when COMPANY_ORACLE_TEST_CONNECTION (or
COMPANY_ORACLE_TEST_CONNECTION_2) is missing, so a run without a database would still be green. This script reads the
TRX file of each expected project and fails when a project has no TRX file, executed no test, or skipped any test.
It prints a table per project and appends it to $GITHUB_STEP_SUMMARY when that is set.

Usage: oracle-test-report.py <results directory> <project name>...
The TRX file of a project is <results directory>/<project name>.trx (dotnet test --logger "trx;LogFileName=...").
"""

import os
import sys
import xml.etree.ElementTree as ET

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
SKIPPED = {"NotExecuted", "Inconclusive", "Pending", "Disconnected", "Warning", "NotRunnable"}


def read(path):
    root = ET.parse(path).getroot()
    names = {}
    for test in root.findall("t:TestDefinitions/t:UnitTest", NS):
        method = test.find("t:TestMethod", NS)
        names[test.get("id")] = f"{method.get('className')}.{method.get('name')}" if method is not None else test.get("name")
    counts = {"passed": 0, "failed": 0, "skipped": 0}
    skipped, failed = [], []
    for result in root.findall("t:Results/t:UnitTestResult", NS):
        outcome = result.get("outcome")
        name = names.get(result.get("testId"), result.get("testName"))
        if outcome == "Passed":
            counts["passed"] += 1
        elif outcome in SKIPPED:
            counts["skipped"] += 1
            skipped.append(name)
        else:
            counts["failed"] += 1
            failed.append(name)
    return counts, skipped, failed


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return 2
    directory, projects = sys.argv[1], sys.argv[2:]
    problems = []
    lines = [
        "### Oracle-backed tests",
        "",
        "| Project | Executed | Passed | Failed | Skipped |",
        "|---|---:|---:|---:|---:|",
    ]
    for project in projects:
        path = os.path.join(directory, f"{project}.trx")
        if not os.path.isfile(path):
            lines.append(f"| {project} | n/a | n/a | n/a | n/a |")
            problems.append(f"{project}: no TRX file at {path} (the test run did not finish)")
            continue
        counts, skipped, failed = read(path)
        executed = counts["passed"] + counts["failed"]
        lines.append(f"| {project} | {executed} | {counts['passed']} | {counts['failed']} | {counts['skipped']} |")
        if executed == 0:
            problems.append(f"{project}: no test executed")
        if skipped:
            problems.append(f"{project}: {len(skipped)} skipped (Oracle not configured?): " + ", ".join(skipped[:10])
                            + (" ..." if len(skipped) > 10 else ""))
        if failed:
            problems.append(f"{project}: {len(failed)} failed: " + ", ".join(failed[:10]) + (" ..." if len(failed) > 10 else ""))

    lines.append("")
    if problems:
        lines.append("**Failed:**")
        lines.append("")
        lines.extend(f"- {problem}" for problem in problems)
    else:
        lines.append("Every Oracle-backed project executed its tests; none skipped, none failed.")
    report = "\n".join(lines) + "\n"
    print(report)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as handle:
            handle.write(report)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
