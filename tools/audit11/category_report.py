#!/usr/bin/env python3
"""Stage 11: the 12 test categories of the audit with the real results of the jobs that cover them.

    category_report.py collect --repo owner/name --sha SHA --event pull_request --self RUN_ID --out runs.json [--wait-minutes 90]
    category_report.py write --runs runs.json --matrix matrix.json --out out          (NEEDS = the `needs` context of the calling job)

A category is PASS only when every job listed for it exists, has finished and succeeded. A job that failed makes it FAIL; a job
that is missing, skipped, cancelled or unfinished makes it NOT PROVEN. Both end the report job with an error.
"""
import argparse
import json
import os
import re
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "qa"))
from quality_gate import collect  # noqa: E402

FUNCTIONAL, QUALITY, STAGE8, SECURITY = "QA - functional tests", "QA - quality tests", "security-stage8", "security"
WINDOWS, STAGE6, STAGE11 = "fork - Windows package (win-x64)", "audit-stage6", "audit-stage11"
# Category: (workflow, regular expression for the job names)
CATEGORIES = [
    ("Unit tests", [(WINDOWS, r"^unit-tests$"), (STAGE6, r"^unit-extra")]),
    ("Integration tests", [(FUNCTIONAL, r"^Integration tests"), (WINDOWS, r"^Build win-x64"), (WINDOWS, r"^Instalacja uslugi"), (WINDOWS, r"^Test MSI")]),
    ("Functional tests", [(FUNCTIONAL, r"^QA api$"), (FUNCTIONAL, r"^QA ui$"), (FUNCTIONAL, r"^Panel forms"), (STAGE6, r"^functional-ui"), (STAGE11, r"^desktop$")]),
    ("Security tests", [(STAGE8, r"^integrity-resilience$"), (STAGE8, r"^ui-security$"), (SECURITY, r"^dast"), (SECURITY, r"^container"), (STAGE11, r"^sanitizer$")]),
    ("SMTP protocol tests", [(FUNCTIONAL, r"^QA smtp$"), (QUALITY, r"^contract-conformance-idempotency$")]),
    ("SMTP and MIME fuzzing", [(STAGE8, r"^mime-fuzz$"), (QUALITY, r"^property-differential$")]),
    ("API security tests (with OWASP ZAP)", [(SECURITY, r"^dast"), (STAGE8, r"^authz-session$"), (FUNCTIONAL, r"^QA api$")]),
    ("ACL isolation tests", [(STAGE8, r"^authz-session$"), (WINDOWS, r"^unit-tests$")]),
    ("Dependency scanning (OSV-Scanner, npm, NuGet, Trivy)", [(SECURITY, r"^dependencies$"), (SECURITY, r"^trivy$")]),
    ("Secret scanning (Gitleaks)", [(SECURITY, r"^secrets$")]),
    ("Static code analysis (CodeQL, Semgrep)", [(SECURITY, r"^codeql \(csharp\)$"), (SECURITY, r"^codeql \(javascript-typescript\)$"), (SECURITY, r"^semgrep$"), (STAGE11, r"^policy$")]),
    ("Regression tests", [(FUNCTIONAL, r"^QA regression-recovery$"), (QUALITY, r"^configuration-observability$"), (STAGE6, r"^report$")]),
]


def wanted(runs):
    """Jobs of the other workflows that are listed above and have not finished."""
    waiting = []
    for _, jobs in CATEGORIES:
        for workflow, pattern in jobs:
            if workflow == STAGE11:
                continue
            run = runs.get(workflow)
            found = [j for j in run["jobs"] if re.search(pattern, j["name"])] if run else []
            if run is None or run["status"] != "completed" and not found or any(j["status"] != "completed" for j in found):
                waiting.append(f"{workflow} / {pattern}")
    return sorted(set(waiting))


def evaluate(runs):
    rows = []
    for name, jobs in CATEGORIES:
        results, verdict = [], "PASS"
        for workflow, pattern in jobs:
            run = runs.get(workflow)
            found = [j for j in run["jobs"] if re.search(pattern, j["name"])] if run else []
            if not found:
                results.append({"workflow": workflow, "job": pattern.strip("^$"), "result": "missing", "url": run and run["url"]})
                verdict = "NOT PROVEN" if verdict == "PASS" else verdict
            for j in found:
                result = j["conclusion"] or j["status"]
                results.append({"workflow": workflow, "job": j["name"], "result": result, "url": j.get("url") or run["url"]})
                if result in ("failure", "timed_out"):
                    verdict = "FAIL"
                elif result != "success" and verdict == "PASS":
                    verdict = "NOT PROVEN"
        rows.append({"category": name, "verdict": verdict, "jobs": results})
    return rows


def do_collect(a):
    deadline = time.time() + a.wait_minutes * 60
    runs, error = {}, None
    while True:
        try:
            runs, error = collect(a.repo, a.sha, a.self_run), None
        except Exception as ex:  # noqa: BLE001 (a short outage of the API must not end the wait)
            error = str(ex)
        waiting = wanted(runs)
        print(time.strftime("%H:%M:%S"), f"waiting for {len(waiting)} jobs", error or "", flush=True)
        if not waiting or time.time() > deadline:
            break
        time.sleep(60)
    Path(a.out).parent.mkdir(parents=True, exist_ok=True)
    Path(a.out).write_text(json.dumps({"sha": a.sha, "event": a.event, "error": error, "waiting": waiting, "runs": runs}, indent=1), encoding="utf-8")
    return 0


def do_write(a):
    path = Path(a.runs)
    data = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {"sha": None, "event": None, "runs": {}}
    needs = json.loads(os.environ.get("NEEDS", "{}"))
    data["runs"][STAGE11] = {"url": a.run_url, "status": "completed", "jobs": [{"name": n, "status": "completed", "conclusion": v["result"], "url": a.run_url} for n, v in needs.items()]}
    rows = evaluate(data["runs"])
    lines = ["# Stage 11 audit: results of the workflows", "", f"Commit `{data['sha']}`, event `{data['event']}`.", "",
             "| Category | Result | Jobs |", "|---|---|---|"]
    lines += [f"| {r['category']} | **{r['verdict']}** | {'<br>'.join(f'[{j['workflow']}: {j['job']}]({j['url']}) {j['result']}' for j in r['jobs'])} |" for r in rows]
    matrix = Path(a.matrix)
    if matrix.exists():
        features = json.loads(matrix.read_text(encoding="utf-8"))["features"]
        counts = ", ".join(f"{k} {sum(1 for f in features if f[k])}" for k in ("positive", "negative", "boundary", "regression"))
        lines += ["", f"Coverage matrix: {len(features)} features; features with a test of the kind: {counts}. The matrix says what the tests look at; the results are in the table above."]
    lines += ["", "A passing run shows that these tests found nothing in this commit. It does not prove that the application is free of vulnerabilities.", ""]
    out = Path(a.out)
    out.mkdir(parents=True, exist_ok=True)
    (out / "audit-stage11-results.md").write_text("\n".join(lines), encoding="utf-8")
    (out / "audit-stage11-results.json").write_text(json.dumps({"sha": data["sha"], "event": data["event"], "categories": rows}, indent=1), encoding="utf-8")
    return 0 if all(r["verdict"] == "PASS" for r in rows) else 1


def main():
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="command", required=True)
    c = sub.add_parser("collect")
    for name in ("--repo", "--sha", "--event", "--out"):
        c.add_argument(name, required=True)
    c.add_argument("--self", dest="self_run", required=True)
    c.add_argument("--wait-minutes", type=int, default=90)
    w = sub.add_parser("write")
    for name in ("--runs", "--matrix", "--run-url", "--out"):
        w.add_argument(name, required=True)
    a = ap.parse_args()
    return do_collect(a) if a.command == "collect" else do_write(a)


if __name__ == "__main__":
    sys.exit(main())
