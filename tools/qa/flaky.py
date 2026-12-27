#!/usr/bin/env python3
"""Flaky-test and order-dependence detection (stage 10, section 9). Nothing is retried until it passes.

The same suite is executed several times with the result files kept apart:
    default order, run 1..N          (QA_RESULTS=out/flaky/default-1.json ...)
    shuffled order with seed S1..Sk  (QA_SHUFFLE_SEED=S, QA_RESULTS=out/flaky/seed-S.json)
and `analyze` classifies every test:

  STABLE_PASS / STABLE_FAIL   the same in every run (a stable failure is a real failure, not flakiness)
  FLAKY                       mixed PASS and FAIL between runs that used the SAME order
  ORDER_DEPENDENT             passes in the default order, fails in a shuffled order (or the other way round)
  TIME_UNSTABLE               slowest run more than 5x the fastest and over 5 s (candidate for time-dependent assertions)

  python3 flaky.py run --suite "tests/test_idempotency.py tests/test_contract.py" --repeat 3 --seeds 11,22 --out out/flaky
  python3 flaky.py analyze --dir out/flaky --out out/flaky/flaky-report
Exit code 1 when a FLAKY or ORDER_DEPENDENT test exists, so a scheduled workflow shows it red instead of hiding it.
"""
import argparse
import collections
import glob
import json
import os
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent


def run(a):
    out = Path(a.out).resolve(); out.mkdir(parents=True, exist_ok=True)      # the tests run in another folder
    plans = [(f"default-{i}", {}) for i in range(1, a.repeat + 1)] + [(f"seed-{s}", {"QA_SHUFFLE_SEED": s}) for s in a.seeds.split(",") if s]
    rc_all = 0
    for name, extra in plans:
        env = dict(os.environ, QA_RESULTS=str(out / f"{name}.json"), **extra)
        r = subprocess.run([sys.executable, "-m", "pytest", "-q", "-p", "no:cacheprovider", "--timeout=600"] + a.suite.split(), cwd=HERE, env=env)
        print(f"run {name}: pytest exit {r.returncode}", flush=True)
        rc_all |= r.returncode
    return 0


def analyze(a):
    runs = {}
    for f in sorted(glob.glob(str(Path(a.dir) / "*.json"))):
        if Path(f).name.startswith("flaky-report"):
            continue
        try:
            data = json.load(open(f))
        except ValueError:
            continue
        if isinstance(data, list):
            runs[Path(f).stem] = {t["id"]: t for t in data}
    if len(runs) < 2:
        print("need at least two runs to judge stability"); return 2
    ids = sorted({i for r in runs.values() for i in r})
    default = {k: v for k, v in runs.items() if k.startswith("default")}
    shuffled = {k: v for k, v in runs.items() if k.startswith("seed")}
    rows = []
    for i in ids:
        st = {k: r[i]["status"] for k, r in runs.items() if i in r}
        d = [st[k] for k in default if k in st]
        s = [st[k] for k in shuffled if k in st]
        durs = [r[i]["duration"] for r in runs.values() if i in r and r[i]["status"] in ("PASS", "FAIL")]
        if "FAIL" in d and "PASS" in d:
            cls = "FLAKY"
        elif d and all(x == "PASS" for x in d) and "FAIL" in s:
            cls = "ORDER_DEPENDENT"
        elif d and all(x == "FAIL" for x in d) and "PASS" in s:
            cls = "ORDER_DEPENDENT"
        elif set(st.values()) == {"FAIL"}:
            cls = "STABLE_FAIL"
        elif "FAIL" in st.values() and "PASS" in st.values():
            cls = "FLAKY"
        elif durs and len(durs) > 1 and max(durs) > 5 and max(durs) > 5 * max(min(durs), 0.05):
            cls = "TIME_UNSTABLE"
        elif set(st.values()) <= {"SKIPPED", "INCOMPLETE"}:
            cls = "NOT_EXECUTED"
        else:
            cls = "STABLE_PASS"
        rows.append({"id": i, "class": cls, "statuses": st, "seconds_min": round(min(durs), 2) if durs else None, "seconds_max": round(max(durs), 2) if durs else None})
    count = collections.Counter(r["class"] for r in rows)
    result = {"runs": sorted(runs), "tests": len(rows), "summary": dict(count), "problems": [r for r in rows if r["class"] in ("FLAKY", "ORDER_DEPENDENT", "TIME_UNSTABLE", "STABLE_FAIL")]}
    Path(a.out + ".json").write_text(json.dumps(result, indent=1))
    md = ["# Flaky test analysis", "", f"Runs compared: {', '.join(result['runs'])}", "", "| Class | Tests |", "|---|---|"] + [f"| {k} | {v} |" for k, v in sorted(count.items())]
    if result["problems"]:
        md += ["", "| Test | Class | Statuses | Seconds min/max |", "|---|---|---|---|"]
        md += [f"| {r['id']} | {r['class']} | {json.dumps(r['statuses'])} | {r['seconds_min']}/{r['seconds_max']} |" for r in result["problems"]]
    else:
        md += ["", "No flaky, order-dependent, time-unstable or failing test in these runs."]
    Path(a.out + ".md").write_text("\n".join(md) + "\n")
    print("\n".join(md))
    return 1 if any(r["class"] in ("FLAKY", "ORDER_DEPENDENT") for r in rows) else 0


if __name__ == "__main__":
    ap = argparse.ArgumentParser(); sub = ap.add_subparsers(dest="cmd", required=True)
    r = sub.add_parser("run"); r.add_argument("--suite", required=True); r.add_argument("--repeat", type=int, default=3); r.add_argument("--seeds", default="11,22"); r.add_argument("--out", required=True)
    n = sub.add_parser("analyze"); n.add_argument("--dir", required=True); n.add_argument("--out", required=True)
    args = ap.parse_args()
    sys.exit(run(args) if args.cmd == "run" else analyze(args))
