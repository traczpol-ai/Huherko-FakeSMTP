#!/usr/bin/env python3
"""Results of the test workflows, read from the GitHub API without waiting for anything.

The workflow `CI` starts the other workflows as called workflows, so all their jobs are in one run and are named
"<workflow> / <job>". Here they are put back under the name of their workflow. A job that needs the results of other
workflows runs after them (`needs` in ci.yml), so no runner is held only to wait.

    python3 tools/ci/runs.py --out out/runs.json       # in a job; the current run, or the latest runs of the same commit outside `CI`
"""
import argparse
import json
import os
import subprocess
import sys
import time
from pathlib import Path

ORCHESTRATOR = "CI"


def gh(path):
    for attempt in range(4):
        r = subprocess.run(["gh", "api", path], capture_output=True, text=True)
        if r.returncode == 0:
            return json.loads(r.stdout)
        time.sleep(3 * attempt)
    raise RuntimeError(f"gh api {path}: {r.stderr.strip()[:300]}")


def jobs_of(repo, run_id):
    jobs, page = [], 1
    while True:
        batch = gh(f"repos/{repo}/actions/runs/{run_id}/jobs?per_page=100&page={page}")["jobs"]
        jobs += [{"id": j["id"], "name": j["name"], "status": j["status"], "conclusion": j["conclusion"], "url": j["html_url"]} for j in batch]
        if len(batch) < 100:
            return jobs
        page += 1


def summary(jobs):
    """Status and conclusion of a group of jobs, by the rules that GitHub uses for a run."""
    if any(j["status"] != "completed" for j in jobs):
        return "in_progress", None
    results = {j["conclusion"] for j in jobs}
    for bad in ("failure", "timed_out", "cancelled"):
        if bad in results:
            return "completed", bad
    return "completed", "success" if "success" in results else "skipped"


def split(run, jobs):
    """One run -> {workflow: {"run_id", "event", "status", "conclusion", "url", "jobs"}}."""
    base = {"run_id": run["id"], "event": run["event"], "url": run["html_url"]}
    if run["name"] != ORCHESTRATOR:
        return {run["name"]: base | {"status": run["status"], "conclusion": run["conclusion"], "jobs": jobs}}
    groups = {}
    for j in jobs:
        workflow, called, name = j["name"].partition(" / ")
        groups.setdefault(workflow if called else ORCHESTRATOR, []).append(j | {"name": name if called else workflow})
    return {name: base | dict(zip(("status", "conclusion"), summary(group))) | {"jobs": group} for name, group in groups.items()}


def collect(repo, sha=None, run_id=None):
    """Results per workflow. Inside a run of `CI` only that run counts; otherwise the latest run of each workflow for the commit."""
    if run_id:
        own = gh(f"repos/{repo}/actions/runs/{run_id}")
        if own["name"] == ORCHESTRATOR:
            for _ in range(6):   # the jobs before this one have ended; the API may show it some seconds later
                out = split(own, jobs_of(repo, run_id))
                if all(r["status"] == "completed" for name, r in out.items() if name != ORCHESTRATOR):
                    break
                time.sleep(10)
            return out
        sha = sha or own["head_sha"]
    latest = {}
    for r in sorted(gh(f"repos/{repo}/actions/runs?head_sha={sha}&per_page=100")["workflow_runs"], key=lambda r: r["created_at"]):
        latest[r["name"]] = r
    out = {}
    for r in sorted(latest.values(), key=lambda r: (str(r["id"]) == str(run_id), r["created_at"])):
        out.update(split(r, jobs_of(repo, r["id"])))
    return out


def siblings(data, names):
    """The rows "other workflows for the same commit" of the audit reports."""
    rows = []
    for name in names:
        r = data["runs"].get(name)
        rows.append({"workflow": name} | ({k: r[k] for k in ("run_id", "url", "event", "status", "conclusion")} if r else
                                          {"run_id": None, "url": None, "event": None, "status": "not found", "conclusion": None}))
    return {"sha": data["sha"], "error": data.get("error"), "workflows": rows}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    env = os.environ
    data = {"sha": env.get("SHA") or env["GITHUB_SHA"], "event": env["GITHUB_EVENT_NAME"], "run_id": env["GITHUB_RUN_ID"],
            "runs": collect(env["GITHUB_REPOSITORY"], env.get("SHA") or env["GITHUB_SHA"], env["GITHUB_RUN_ID"])}
    Path(a.out).parent.mkdir(parents=True, exist_ok=True)
    Path(a.out).write_text(json.dumps(data, indent=1), encoding="utf-8")
    for name, r in sorted(data["runs"].items()):
        print(f"{name}: {r['status']} {r['conclusion'] or ''} ({len(r['jobs'])} jobs)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
