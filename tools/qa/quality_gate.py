#!/usr/bin/env python3
"""Central quality gate (stage 10, section 7). One required status check ("Quality Gate") that reads the real conclusions.

For the commit under test it collects the workflow runs and their jobs through the GitHub REST API, applies
tools/qa/gate-policy.json and blocks (exit 1) when
  * a required workflow or job failed, was cancelled, skipped, or did not run at all ("required suite not executed"),
  * a required job is still unfinished when the wait time is over.
Heavy suites that the schedule runs separately (performance, mutation, weekly campaign, docker) never block a pull request;
their last result on the default branch is listed in the report so the status is visible. Nothing is waved through:
a missing result is a block, not a pass.

  python3 quality_gate.py --repo owner/name --sha <sha> --event pull_request --out out/gate [--wait-minutes 70]
  python3 quality_gate.py --fixture runs.json --event push --out out/gate        # offline (unit tests)
"""
import argparse
import json
import re
import subprocess
import sys
import time
from pathlib import Path

POLICY = Path(__file__).with_name("gate-policy.json")


def gh(path):
    r = subprocess.run(["gh", "api", path], capture_output=True, text=True)
    if r.returncode:
        raise RuntimeError(f"gh api {path}: {r.stderr.strip()[:300]}")
    return json.loads(r.stdout)


def collect(repo, sha, self_run):
    """-> {workflow name: {"run_id", "status", "conclusion", "url", "jobs": [{"name", "status", "conclusion"}]}} (latest run per workflow)."""
    runs = gh(f"repos/{repo}/actions/runs?head_sha={sha}&per_page=100").get("workflow_runs", [])
    latest = {}
    for r in runs:
        if str(r["id"]) == str(self_run):
            continue
        cur = latest.get(r["name"])
        if cur is None or r["run_number"] > cur["run_number"]:
            latest[r["name"]] = r
    out = {}
    for name, r in latest.items():
        jobs, page = [], 1
        while True:
            d = gh(f"repos/{repo}/actions/runs/{r['id']}/jobs?per_page=100&page={page}")
            jobs += [{"name": j["name"], "status": j["status"], "conclusion": j["conclusion"], "url": j["html_url"]} for j in d["jobs"]]
            if len(d["jobs"]) < 100:
                break
            page += 1
        out[name] = {"run_id": r["id"], "status": r["status"], "conclusion": r["conclusion"], "url": r["html_url"], "jobs": jobs}
    return out


def evaluate(policy, tier, runs):
    """Pure function: returns (verdict, findings, pending). verdict is PASS, BLOCK or PENDING (something is still running)."""
    spec = policy["tiers"][tier]
    findings, pending = [], False
    for wf, req in spec["workflows"].items():
        run = runs.get(wf)
        if run is None:
            findings.append({"workflow": wf, "job": "*", "result": "MISSING", "why": f"required suite did not run ({req['reason']})"})
            continue
        for pat in req["jobs"]:
            matches = [j for j in run["jobs"] if re.search(pat, j["name"])]
            if not matches:
                if run["status"] != "completed":
                    pending = True
                    findings.append({"workflow": wf, "job": pat, "result": "PENDING", "why": "job not started yet"})
                else:
                    findings.append({"workflow": wf, "job": pat, "result": "MISSING", "why": "required job did not exist in the finished run"})
                continue
            for j in matches:
                if j["status"] != "completed":
                    pending = True
                    findings.append({"workflow": wf, "job": j["name"], "result": "PENDING", "why": j["status"], "url": j.get("url")})
                elif j["conclusion"] != "success":
                    findings.append({"workflow": wf, "job": j["name"], "result": "BLOCK", "why": f"conclusion {j['conclusion']}", "url": j.get("url")})
                else:
                    findings.append({"workflow": wf, "job": j["name"], "result": "PASS", "why": req["reason"], "url": j.get("url")})
    for wf in spec.get("optional_workflows", []):
        run = runs.get(wf)
        if run is None:
            findings.append({"workflow": wf, "job": "*", "result": "NOT_TRIGGERED", "why": "optional for this event (path filter); not blocking"})
        elif run["status"] == "completed" and run["conclusion"] != "success":
            findings.append({"workflow": wf, "job": "*", "result": "BLOCK", "why": f"run concluded {run['conclusion']}", "url": run["url"]})
        elif run["status"] != "completed":
            pending = True
            findings.append({"workflow": wf, "job": "*", "result": "PENDING", "why": run["status"]})
    blocked = any(f["result"] in ("BLOCK", "MISSING") for f in findings)
    verdict = "BLOCK" if blocked else ("PENDING" if pending else "PASS")
    return verdict, findings, pending


def scheduled_status(repo, policy):
    rows = []
    for wf, what in policy.get("scheduled_not_blocking", {}).items():
        try:
            runs = gh(f"repos/{repo}/actions/runs?per_page=100&branch=master").get("workflow_runs", [])
            mine = [r for r in runs if r["name"] == wf and r["status"] == "completed"]
            r = max(mine, key=lambda x: x["run_number"]) if mine else None
        except Exception:  # noqa: BLE001
            r = None
        rows.append({"workflow": wf, "what": what, "last_run": r["id"] if r else None, "conclusion": r["conclusion"] if r else "NEVER RUN",
                     "date": r["updated_at"] if r else None, "url": r["html_url"] if r else None})
    return rows


def render(verdict, findings, tier, sha, sched, waited):
    L = [f"# Quality Gate: {verdict}", "", f"Commit `{sha}`, tier `{tier}`, waited {waited} min.", "",
         "| Result | Workflow | Job | Why |", "|---|---|---|---|"]
    order = {"BLOCK": 0, "MISSING": 1, "PENDING": 2, "NOT_TRIGGERED": 3, "PASS": 4}
    for f in sorted(findings, key=lambda f: order[f["result"]]):
        L.append(f"| {f['result']} | {f['workflow']} | {f['job']} | {f['why']} |")
    if sched:
        L += ["", "## Scheduled suites (do not block a pull request, status shown for visibility)", "", "| Workflow | What | Last run on master | Conclusion |", "|---|---|---|---|"]
        for s in sched:
            L.append(f"| {s['workflow']} | {s['what']} | {s['last_run'] or '-'} {s['date'] or ''} | {s['conclusion']} |")
    return "\n".join(L) + "\n"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo"); ap.add_argument("--sha"); ap.add_argument("--self-run", default="")
    ap.add_argument("--event", default="pull_request"); ap.add_argument("--out", required=True)
    ap.add_argument("--wait-minutes", type=int, default=70); ap.add_argument("--fixture")
    a = ap.parse_args()
    policy = json.loads(POLICY.read_text())
    tier = "pull_request" if a.event == "pull_request" else "push"
    start = time.time()
    while True:
        runs = json.loads(Path(a.fixture).read_text()) if a.fixture else collect(a.repo, a.sha, a.self_run)
        verdict, findings, pending = evaluate(policy, tier, runs)
        # early exit: a definite block does not need to wait for the rest, but we wait until nothing is running so the report is complete
        if verdict != "PENDING" or time.time() - start > a.wait_minutes * 60 or a.fixture:
            break
        time.sleep(45)
    if verdict == "PENDING":                      # wait time over and still unfinished = the required suite did not finish = BLOCK
        for f in findings:
            if f["result"] == "PENDING":
                f["result"] = "BLOCK"; f["why"] = "did not finish within the wait time"
        verdict = "BLOCK"
    sched = [] if a.fixture else scheduled_status(a.repo, policy)
    out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
    md = render(verdict, findings, tier, a.sha or "fixture", sched, round((time.time() - start) / 60, 1))
    (out / "quality-gate.md").write_text(md)
    (out / "quality-gate.json").write_text(json.dumps({"verdict": verdict, "tier": tier, "sha": a.sha, "findings": findings, "scheduled": sched}, indent=1))
    print(md)
    return 0 if verdict == "PASS" else 1


if __name__ == "__main__":
    sys.exit(main())
