"""Mutation testing by targeted source mutants (stage 10, section 4).

Why not Stryker.NET: the stage 9 run (Stryker 5.2 on .NET 11) reported every one of 218 mutants as surviving, also obviously
fatal ones, so its score was meaningless. This runner is the honest alternative: a reviewed list of mutants (mutants.json),
each a small realistic defect in security- or protocol-critical code. For each mutant the source is changed, the application is
rebuilt, the tests named in the mutant run, and the mutant counts as
    KILLED     at least one of those tests failed
    SURVIVED   all of them passed: the suite does not notice that defect (reported, never hidden)
    INVALID    the text to replace was not found exactly once (the mutant list is out of date) or the build failed
A control run of the same tests on the unmutated build must pass first, otherwise nothing is concluded (a failing control would
make every mutant look killed).

  python3 tools/qa/mutation/run_mutants.py --out out/mutation [--only M01,M02]
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
CSPROJ = ROOT / "Huherko.FakeSmtp" / "Huherko.FakeSmtp.csproj"


def build(out: Path) -> bool:
    r = subprocess.run(["dotnet", "publish", str(CSPROJ), "-c", "Release", "-o", str(out), "-p:SkipClientApp=true", "-nologo", "-v:q"],
                       cwd=ROOT, capture_output=True, text=True)
    if r.returncode != 0:
        print(r.stdout[-1500:], r.stderr[-500:])
    # The panel is left out of these builds, but the program does not start without the folder.
    (out / "wwwroot").mkdir(parents=True, exist_ok=True)
    return r.returncode == 0


def runs_of(m: dict) -> list[dict]:
    """A mutant may name several test runs (each {suite, tests}); it is killed when any of them fails."""
    return m.get("runs") or [{"suite": m["suite"], "tests": m["tests"]}]


def run_tests(m: dict, app: Path, results: Path) -> tuple[int, str]:
    worst = (0, "")
    for i, r in enumerate(runs_of(m)):
        rc, tail = run_one(r, app, results.with_name(f"{results.stem}-{i}.json"))
        if rc != 0:
            return rc, tail
        worst = (rc, tail)
    return worst


def run_one(m: dict, app: Path, results: Path) -> tuple[int, str]:
    if m["suite"] == "qa":
        cwd, cmd = ROOT / "tools" / "qa", [sys.executable, "-m", "pytest", "-q", "-p", "no:cacheprovider", "-x", "--timeout=400"] + m["tests"]
    else:
        cwd, cmd = ROOT / "tools" / "stage8", [sys.executable, "-m", "pytest", "-q", "-p", "no:cacheprovider", "-x", "--timeout=400"] + m["tests"]
    env = dict(os.environ, FAKESMTP_APP=str(app / "Huherko.FakeSmtp.dll"), QA_RESULTS=str(results), QA_PROPERTY_EXAMPLES="10")
    r = subprocess.run(cmd, cwd=cwd, env=env, capture_output=True, text=True)
    return r.returncode, (r.stdout + r.stderr)[-1200:]


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="out/mutation")
    ap.add_argument("--only", default="")
    ap.add_argument("--min-score", type=float, default=0.0, help="exit 1 when the share of killed mutants (percent) is lower")
    ap.add_argument("--mutants", default=str(Path(__file__).with_name("mutants.json")))
    a = ap.parse_args()
    out = Path(a.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    mutants = json.loads(Path(a.mutants).read_text())
    if a.only:
        wanted = a.only.split(",")
        mutants = [m for m in mutants if any(m["id"].startswith(w) for w in wanted)]
    report, control_ok = [], {}
    # control: unmutated build
    base = out / "control"
    if not build(base):
        print("control build failed"); return 2
    for m in mutants:
        key = json.dumps(runs_of(m))
        if key not in control_ok:
            rc, tail = run_tests(m, base, out / "control.json")
            control_ok[key] = rc == 0
            if rc != 0:
                print(f"CONTROL FAILED for {m['id']}: {tail}")
    for m in mutants:
        t0 = time.time()
        entry = {"id": m["id"], "why": m["why"], "file": m["file"], "tests": " ".join(m["tests"]), "suite": m["suite"]}
        src = ROOT / m["file"]
        raw = src.read_bytes()
        text = raw.decode("utf-8-sig")
        crlf = "\r\n" in text
        find, rep = m["find"], m["replace"]
        if crlf:
            find, rep = find.replace("\n", "\r\n"), rep.replace("\n", "\r\n")
        if not control_ok[json.dumps(runs_of(m))]:
            entry["status"] = "INVALID"; entry["detail"] = "control run of the unmutated build failed"
        elif text.count(find) != 1:
            entry["status"] = "INVALID"; entry["detail"] = f"pattern found {text.count(find)} times"
        else:
            bom = raw[:3] == b"\xef\xbb\xbf"
            try:
                src.write_bytes((b"\xef\xbb\xbf" if bom else b"") + text.replace(find, rep).encode("utf-8"))
                app = out / m["id"]
                if not build(app):
                    entry["status"] = "INVALID"; entry["detail"] = "mutant does not compile"
                else:
                    rc, tail = run_tests(m, app, out / f"{m['id']}.json")
                    entry["status"] = "SURVIVED" if rc == 0 else "KILLED"
                    entry["detail"] = "" if rc == 0 else tail[-300:]
                    shutil.rmtree(app, ignore_errors=True)
            finally:
                src.write_bytes(raw)                       # always restore the original source
        entry["seconds"] = round(time.time() - t0, 1)
        report.append(entry)
        print(f"{entry['status']:9} {m['id']}  ({entry['seconds']} s)  {m['why']}", flush=True)
    killed = sum(1 for e in report if e["status"] == "KILLED")
    valid = sum(1 for e in report if e["status"] != "INVALID")
    summary = {"mutants": len(report), "killed": killed, "survived": sum(1 for e in report if e["status"] == "SURVIVED"),
               "invalid": sum(1 for e in report if e["status"] == "INVALID"),
               "score_percent": round(100 * killed / valid, 1) if valid else None, "results": report,
               "commit": subprocess.run(["git", "rev-parse", "HEAD"], cwd=ROOT, capture_output=True, text=True).stdout.strip()}
    (out / "mutation-results.json").write_text(json.dumps(summary, indent=1))
    print(f"killed {killed}/{valid} valid mutants, score {summary['score_percent']}%")
    if summary["invalid"]:
        return 1                                  # the mutant list is out of date: nothing can be concluded from it
    if summary["score_percent"] is not None and summary["score_percent"] < a.min_score:
        print(f"::error::mutation score {summary['score_percent']}% is below the minimum {a.min_score}%")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
