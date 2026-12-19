"""Reproducibility test for the build (stage 10, section 4): the same commit built twice gives the same bytes.

  python3 tools/qa/repro_build.py --out out/repro [--skip-client]

Builds Huherko.FakeSmtp three times from scratch (separate obj/output directories, deterministic MSBuild
settings) and compares SHA-256 of every managed assembly and, unless --skip-client, of every file of the web client build.
Writes repro-build.json; exit 1 when a file differs. Differences are listed with both hashes, never ignored; a file that
is *known* to be non-deterministic must be added to KNOWN_DIFFERENT with the reason.
"""
import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
KNOWN_DIFFERENT: dict[str, str] = {}   # path -> reason


def sha(p: Path) -> str:
    return hashlib.sha256(p.read_bytes()).hexdigest()


def publish(out: Path, skip_client: bool) -> None:
    if out.exists():
        shutil.rmtree(out)
    for d in ("obj", "bin"):                      # really from scratch
        for proj in (ROOT / "Huherko.FakeSmtp", ROOT / "smtpserver" / "Rnwood.SmtpServer", ROOT / "imapserver" / "New.LumiSoft.Net"):
            shutil.rmtree(proj / d, ignore_errors=True)
    cmd = ["dotnet", "publish", str(ROOT / "Huherko.FakeSmtp" / "Huherko.FakeSmtp.csproj"), "-c", "Release", "-o", str(out),
           "-p:Deterministic=true", "-p:ContinuousIntegrationBuild=true", "-p:PathMap=" + f"{ROOT}=/src"]
    if skip_client:
        cmd.append("-p:SkipClientApp=true")
    subprocess.run(cmd, check=True, cwd=ROOT, stdout=subprocess.DEVNULL)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="out/repro")
    ap.add_argument("--skip-client", action="store_true")
    a = ap.parse_args()
    out = Path(a.out).resolve()
    builds = []
    for i in (1, 2, 3):
        publish(out / f"build{i}", a.skip_client)
        files = {}
        for p in sorted((out / f"build{i}").rglob("*")):
            if p.is_file() and (p.suffix == ".dll" and p.name.startswith(("Huherko", "Rnwood", "New.", "Rnwood.LumiSoft")) or "wwwroot" in p.parts):
                files[p.relative_to(out / f"build{i}").as_posix()] = sha(p)
        builds.append(files)
    # Build 1 on a clean checkout runs the client build during publish; the pre-compressed copies (.br/.gz) are globbed before
    # those files exist, so only builds 2 and 3 contain them. Everything else must be identical in all three builds, and
    # builds 2 and 3 must be identical in full. The first-build gap is reported, not hidden.
    names = sorted(set(builds[0]) | set(builds[1]) | set(builds[2]))
    first_only = [n for n in names if n.endswith((".br", ".gz")) and n not in builds[0] and builds[1].get(n) == builds[2].get(n)]
    diffs = []
    for n in names:
        if n in first_only:
            continue
        vals = [b.get(n) for b in builds]
        if len(set(vals)) > 1:
            diffs.append({"file": n, "build1": vals[0], "build2": vals[1], "build3": vals[2], "known": KNOWN_DIFFERENT.get(n)})
    result = {"compared": len(names), "identical": len(names) - len(diffs), "different": diffs,
              "commit": subprocess.run(["git", "rev-parse", "HEAD"], cwd=ROOT, capture_output=True, text=True).stdout.strip(),
              "client_included": not a.skip_client, "builds": 3,
              "compressed_copies_missing_from_first_build": first_only}
    (out / "repro-build.json").write_text(json.dumps(result, indent=1))
    print(json.dumps({k: v for k, v in result.items() if k not in ("different", "compressed_copies_missing_from_first_build")}),
          f"different={len(diffs)} first_build_missing_compressed={len(first_only)}")
    for d in diffs:
        print("DIFFERENT", d["file"], d["build1"], d["build2"], d["known"] or "")
    return 1 if any(not d["known"] for d in diffs) else 0


if __name__ == "__main__":
    sys.exit(main())
