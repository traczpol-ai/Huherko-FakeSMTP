#!/usr/bin/env python3
"""Result history (stage 10, sections 8 and 9): one compact record per workflow run, kept on the `qa-history` branch.

  python3 history.py add-tests --history test-history.json --results merged.json --run-id 123 --sha abc --event push
  python3 history.py add-perf  --history performance-history.json --perf performance-results.json --run-id 123 --sha abc --runner "ubuntu-latest 4 vCPU"
  python3 history.py flips     --history test-history.json [--window 20]

`flips` lists tests whose status went PASS -> FAIL -> PASS (or the reverse) within the last N runs: a hint of flakiness
that survives between workflow runs. A change that stays (PASS -> FAIL -> FAIL) is a regression, not a flake.
Performance entries carry the environment, because numbers from different machines must not be compared (section 8).
"""
import argparse
import json
import sys
from datetime import datetime, timezone
from pathlib import Path

KEEP = 120


def load(p):
    f = Path(p)
    text = f.read_text() if f.exists() else ""     # the workflow leaves an empty file when the branch has no history yet
    return json.loads(text) if text.strip() else {"schema": 1, "runs": []}


def save(p, d):
    d["runs"] = d["runs"][-KEEP:]
    Path(p).write_text(json.dumps(d, indent=1))


def add_tests(a):
    h = load(a.history)
    res = json.load(open(a.results))
    tests = {}
    for t in res:
        tests[f"{t.get('source', '')}:{t['id']}"] = {"PASS": "P", "FAIL": "F"}.get(t["status"], "S")
    h["runs"].append({"run_id": a.run_id, "sha": a.sha, "event": a.event, "ts": datetime.now(timezone.utc).isoformat(timespec="seconds"),
                      "counts": {k: sum(1 for v in tests.values() if v == k) for k in "PFS"}, "tests": tests})
    save(a.history, h)
    print(f"history: {len(h['runs'])} runs, last has {len(tests)} tests")


def add_perf(a):
    h = load(a.history)
    perf = json.load(open(a.perf))
    if "phases" not in perf:
        print("no performance phases in this result; nothing recorded"); return 0
    entry = {"run_id": a.run_id, "sha": a.sha, "ts": datetime.now(timezone.utc).isoformat(timespec="seconds"), "runner": a.runner,
             "environment": perf.get("environment"), "phases": {}}
    for k, v in perf["phases"].items():
        keep = {kk: v[kk] for kk in ("rps", "ms", "http_failed_pct", "throughput_msg_per_s", "latency_ms", "acked", "stored", "lost", "duplicates",
                                       "restart_to_ready_s", "acked_but_missing", "after_spike_p95_ms", "smtp_sent", "smtp_stored", "smtp_lost") if kk in v}
        if "resources" in v:
            keep["resources"] = {kk: v["resources"].get(kk) for kk in ("cpu_avg_pct", "cpu_max_pct", "rss_max_mb", "rss_end_mb")}
        entry["phases"][k] = keep
    h["runs"].append(entry)
    save(a.history, h)
    print(f"performance history: {len(h['runs'])} runs")


def compare(a):
    """Compare a performance result with the latest history entry from a COMPARABLE environment (same cpus and ram_gb, same runner label).
    A different environment gives NOT COMPARABLE, never a verdict (section 8): hardware and load generator differences are not regressions."""
    h = load(a.history)["runs"]
    cur = json.load(open(a.perf))
    env = cur.get("environment") or {}
    base = next((r for r in reversed(h) if (r.get("environment") or {}).get("cpus") == env.get("cpus")
                 and (r.get("environment") or {}).get("ram_gb") == env.get("ram_gb") and r.get("runner") == a.runner), None)
    if not base:
        print(json.dumps({"verdict": "NOT COMPARABLE", "reason": f"no earlier run on {env} / {a.runner!r}", "regressions": []})); return 0
    regress = []
    for name, ph in cur.get("phases", {}).items():
        old = base["phases"].get(name)
        if not old:
            continue
        for label, path in (("p95 ms", ("ms", "p95")), ("p99 ms", ("ms", "p99"))):
            try:
                n, o = ph[path[0]][path[1]], old[path[0]][path[1]]
            except (KeyError, TypeError):
                continue
            if o and n > o * (1 + a.tolerance):
                regress.append({"phase": name, "metric": label, "was": o, "now": n, "change_pct": round(100 * (n / o - 1), 1)})
        for key in ("rps", "throughput_msg_per_s"):
            if key in ph and key in old and old[key] and ph[key] < old[key] * (1 - a.tolerance):
                regress.append({"phase": name, "metric": key, "was": old[key], "now": ph[key], "change_pct": round(100 * (ph[key] / old[key] - 1), 1)})
        for key in ("lost", "acked_but_missing", "smtp_lost", "duplicates"):
            if ph.get(key):
                regress.append({"phase": name, "metric": key, "was": old.get(key), "now": ph[key], "change_pct": None})
    print(json.dumps({"verdict": "REGRESSION" if regress else "NO REGRESSION", "baseline_run": base["run_id"], "tolerance_pct": a.tolerance * 100, "regressions": regress}, indent=1))
    return 1 if regress else 0


def flips(a):
    h = load(a.history)["runs"][-a.window:]
    seq = {}
    for r in h:
        for k, v in r["tests"].items():
            seq.setdefault(k, []).append(v)
    sus = {k: "".join(v) for k, v in seq.items() if any(v[i] != v[i + 1] and v[i + 1] != v[i + 2] and v[i] == v[i + 2] and "S" not in (v[i], v[i + 1], v[i + 2])
                                                          for i in range(len(v) - 2))}
    print(json.dumps({"runs_considered": len(h), "suspects": sus}, indent=1))
    return 0


if __name__ == "__main__":
    ap = argparse.ArgumentParser(); sub = ap.add_subparsers(dest="cmd", required=True)
    for name in ("add-tests", "add-perf", "flips", "compare"):
        s = sub.add_parser(name); s.add_argument("--history", required=True)
        if name == "add-tests": s.add_argument("--results", required=True)
        if name in ("add-perf", "compare"): s.add_argument("--perf", required=True); s.add_argument("--runner", default="")
        if name == "compare": s.add_argument("--tolerance", type=float, default=0.25)
        if name not in ("flips", "compare"): s.add_argument("--run-id", default=""); s.add_argument("--sha", default="")
        if name == "add-tests": s.add_argument("--event", default="")
        if name == "flips": s.add_argument("--window", type=int, default=20)
    a = ap.parse_args()
    sys.exit({"add-tests": add_tests, "add-perf": add_perf, "flips": flips, "compare": compare}[a.cmd](a) or 0)
