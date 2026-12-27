#!/usr/bin/env python3
"""Central quality gate (stage 10, section 7). One required status check ("Quality Gate") that reads the real conclusions.

It is the last job of ci.yml and starts when everything else has ended. It reads the jobs of the run through the GitHub REST
API, applies tools/qa/gate-policy.json and blocks (exit 1) when
  * a required job failed, was cancelled, skipped, did not finish, or did not run at all ("required suite not executed"),
  * any other job of the run failed or was cancelled.
Heavy suites that the schedule runs separately (performance, mutation, weekly campaign, docker) never block a pull request;
their last result on the default branch is listed in the report so the status is visible. Nothing is waved through:
a missing result is a block, not a pass.

  python3 quality_gate.py --repo owner/name --sha <sha> --run <run id> --out out/gate
"""
import argparse
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ci"))
from runs import collect, gh  # noqa: E402

POLICY = Path(__file__).with_name("gate-policy.json")


def evaluate(policy, runs):
    """Pure function: returns (verdict, findings). verdict is PASS or BLOCK."""
    findings, listed = [], set()
    for wf, req in policy["required"].items():
        run = runs.get(wf)
        if run is None:
            findings.append({"workflow": wf, "job": "*", "result": "MISSING", "why": f"required suite did not run ({req['reason']})"})
            continue
        for pat in req["jobs"]:
            matches = [j for j in run["jobs"] if re.search(pat, j["name"])]
            if not matches:
                findings.append({"workflow": wf, "job": pat, "result": "MISSING", "why": "required job did not exist in the run"})
            for j in matches:
                listed.add((wf, j["name"]))
                ok = j["conclusion"] == "success"
                findings.append({"workflow": wf, "job": j["name"], "result": "PASS" if ok else "BLOCK",
                                 "why": req["reason"] if ok else f"conclusion {j['conclusion'] or j['status']}", "url": j.get("url")})
    for wf, run in runs.items():
        for j in run["jobs"]:
            if (wf, j["name"]) not in listed and j["conclusion"] not in (None, "success", "skipped", "neutral"):
                findings.append({"workflow": wf, "job": j["name"], "result": "BLOCK", "why": f"conclusion {j['conclusion']}", "url": j.get("url")})
    return "PASS" if all(f["result"] == "PASS" for f in findings) else "BLOCK", findings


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


def render(verdict, findings, sha, sched):
    L = [f"# Quality Gate: {verdict}", "", f"Commit `{sha}`.", "",
         "| Result | Workflow | Job | Why |", "|---|---|---|---|"]
    order = {"BLOCK": 0, "MISSING": 1, "PASS": 2}
    for f in sorted(findings, key=lambda f: order[f["result"]]):
        L.append(f"| {f['result']} | {f['workflow']} | {f['job']} | {f['why']} |")
    if sched:
        L += ["", "## Scheduled suites (do not block a pull request, status shown for visibility)", "", "| Workflow | What | Last run on master | Conclusion |", "|---|---|---|---|"]
        for s in sched:
            L.append(f"| {s['workflow']} | {s['what']} | {s['last_run'] or '-'} {s['date'] or ''} | {s['conclusion']} |")
    return "\n".join(L) + "\n"


def main():
    ap = argparse.ArgumentParser()
    for name in ("--repo", "--sha", "--run", "--out"):
        ap.add_argument(name, required=True)
    a = ap.parse_args()
    policy = json.loads(POLICY.read_text())
    verdict, findings = evaluate(policy, collect(a.repo, a.sha, a.run))
    sched = scheduled_status(a.repo, policy)
    out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
    md = render(verdict, findings, a.sha, sched)
    (out / "quality-gate.md").write_text(md)
    (out / "quality-gate.json").write_text(json.dumps({"verdict": verdict, "sha": a.sha, "findings": findings, "scheduled": sched}, indent=1))
    print(md)
    return 0 if verdict == "PASS" else 1


if __name__ == "__main__":
    sys.exit(main())
