"""Merge the pytest result files of a workflow run and decide whether the run may pass (stage 9, section 13).

  python3 gate.py --out merged.json --require api:10 smtp:10 ui:10 regression:3 recovery:3 --results out/*/qa-*.json

Fails (exit 1) when
  * a required layer produced fewer executed tests than its minimum (the suite did not run),
  * any test FAILED,
  * a test marked SKIPPED/INCOMPLETE is the reason a required layer fell below its minimum (skips never count as PASS).
SKIPPED and INCOMPLETE tests are listed, never reported as PASS.
"""
import argparse
import collections
import glob
import json
import sys


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--results", nargs="+", required=True)
    ap.add_argument("--require", nargs="*", default=[], help="layer:minimum executed (PASS+FAIL) tests")
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    files = sorted({f for pat in a.results for f in glob.glob(pat, recursive=True)})
    merged, seen = [], set()
    import os
    for f in files:
        source = os.path.basename(f).removeprefix("qa-").removesuffix(".json")   # api, ui-firefox, compat-windows-latest ...
        for t in json.load(open(f)):
            key = (t["id"], source)           # the same test run in Firefox, WebKit or on another OS is a different execution
            if key in seen:
                continue
            seen.add(key); t["source"] = source; merged.append(t)
    json.dump(merged, open(a.out, "w"), indent=1, ensure_ascii=False)
    executed = collections.Counter(t["layer"] for t in merged if t["status"] in ("PASS", "FAIL"))
    status = collections.Counter(t["status"] for t in merged)
    problems = []
    for req in a.require:
        layer, minimum = req.split(":")
        if executed[layer] < int(minimum):
            problems.append(f"required layer '{layer}' executed {executed[layer]} tests, minimum {minimum}")
    fails = [t["id"] for t in merged if t["status"] == "FAIL"]
    problems += [f"FAILED: {i}" for i in fails]
    print(f"files={len(files)} tests={len(merged)} status={dict(status)} executed_by_layer={dict(executed)}")
    for t in merged:
        if t["status"] in ("SKIPPED", "INCOMPLETE"):
            print(f"::notice::{t['status']} {t['id']}: {t['detail'][:120]}")
    for p in problems:
        print(f"::error::{p}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
