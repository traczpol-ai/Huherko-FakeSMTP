#!/usr/bin/env python3
"""Waits (bounded) for the other workflows that run on the same commit and records their conclusions. Uses the `gh` CLI with the read-only job token."""
import argparse, json, subprocess, sys, time

WANT = {"security": "security", "security-audit-round-5": "security-audit-round-5", "QA - functional tests": "qa-functional", "audit-stage6": "audit-stage6", "fork - Windows package (win-x64)": "fork-windows-package"}


def gh(path):
    r = subprocess.run(["gh", "api", path], capture_output=True, text=True)
    if r.returncode:
        raise RuntimeError(r.stderr.strip()[:300])
    return json.loads(r.stdout)


ap = argparse.ArgumentParser()
ap.add_argument("--repo", required=True)
ap.add_argument("--sha", required=True)
ap.add_argument("--self", dest="self_run", required=True)
ap.add_argument("--wait-minutes", type=int, default=60)
ap.add_argument("--out", required=True)
a = ap.parse_args()
deadline = time.time() + a.wait_minutes * 60
found = {}
err = None
while True:
    try:
        runs = gh(f"repos/{a.repo}/actions/runs?head_sha={a.sha}&per_page=100").get("workflow_runs", [])
        found = {}
        for r in runs:
            if str(r["id"]) == a.self_run or r["name"] not in WANT:
                continue
            cur = found.get(r["name"])
            if cur is None or r["run_number"] > cur["run_number"]:
                found[r["name"]] = r
        err = None
    except Exception as ex:  # noqa: BLE001
        err = str(ex)
    pending = [n for n in WANT if n in found and found[n]["status"] != "completed"]
    if (not pending and (len(found) == len(WANT) or time.time() > deadline - 1500)) or time.time() > deadline:
        break
    time.sleep(60)
out = []
for n in WANT:
    r = found.get(n)
    out.append({"workflow": n, "run_id": r["id"] if r else None, "url": r["html_url"] if r else None, "event": r["event"] if r else None,
                "status": r["status"] if r else "not found", "conclusion": r["conclusion"] if r else None})
json.dump({"sha": a.sha, "error": err, "workflows": out}, open(a.out, "w"), indent=1)
print(json.dumps(out, indent=1))
