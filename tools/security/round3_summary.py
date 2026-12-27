#!/usr/bin/env python3
"""Round 3 summary: combines the base security report with the fuzzing and SBOM results. Gate: PASSED only when every part ran and is clean.
Exit 0 = PASSED, 1 = FAILED (finding / crash), 2 = INCOMPLETE (something did not run)."""
import argparse
import glob
import json
import os
import sys


def load(pattern):
    hits = sorted(glob.glob(pattern, recursive=True))
    if not hits:
        return None
    try:
        with open(hits[0], encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--artifacts", required=True)
    ap.add_argument("--jobs", required=True)
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    jobs = json.loads(a.jobs)
    lines, failed, incomplete = ["# Security audit round 3 - run summary", ""], [], []

    base = load(os.path.join(a.artifacts, "**", "security-report.json"))
    if jobs.get("base") == "skipped":   # called by ci.yml, which runs and requires the workflow `security` itself
        lines.append("- Base scanners and penetration tests: workflow `security` of the same run")
    elif base is None:
        incomplete.append("base security report missing (job result: %s)" % jobs.get("base"))
        lines.append("- Base scanners and penetration tests: **INCOMPLETE** (security-report.json not found)")
    else:
        st = base.get("status") or base.get("summary", {}).get("status") or "UNKNOWN"
        lines.append("- Base scanners and penetration tests (CodeQL, Semgrep, OSV, Gitleaks, Trivy, ZAP, pentest.py incl. round 3 checks): **%s**" % st)
        if st == "FAILED":
            failed.append("base report FAILED")
        elif st != "PASSED":
            incomplete.append("base report status %s" % st)
    pen = load(os.path.join(a.artifacts, "**", "pentest.json"))
    if pen:
        res = pen.get("results", [])
        r3 = [r for r in res if r["id"].startswith("R3-")]
        lines.append("- pentest.py: %d checks, %d FAIL, %d ERROR; round 3 checks: %d (%d FAIL)" % (
            len(res), sum(r["status"] == "FAIL" for r in res), sum(r["status"] == "ERROR" for r in res), len(r3), sum(r["status"] == "FAIL" for r in r3)))

    fz = load(os.path.join(a.artifacts, "**", "fuzz.json"))
    if fz is None or jobs.get("fuzz") != "success":
        incomplete.append("fuzz job: %s" % jobs.get("fuzz"))
        lines.append("- Fuzzing: **INCOMPLETE** (job result: %s)" % jobs.get("fuzz"))
    else:
        lines.append("- SMTP/MIME fuzzer: %d SMTP sequences, %d MIME messages (%d accepted), %d s, seed %s, crashes: %d, server alive at end: %s" % (
            fz["smtp_cases"], fz["mime_cases"], fz["mime_accepted"], fz["seconds"], fz["seed"], len(fz["crashes"]), fz["alive_at_end"]))
        if fz["crashes"] or not fz["alive_at_end"]:
            failed.append("fuzzer crashes: %s" % json.dumps(fz["crashes"])[:300])
    rc_path = glob.glob(os.path.join(a.artifacts, "**", "schemathesis.rc"), recursive=True)
    if rc_path:
        rc = open(rc_path[0]).read().strip()
        lines.append("- Schemathesis (not_a_server_error): exit code %s" % rc)
        if rc != "0":
            failed.append("schemathesis exit code %s" % rc)
    else:
        incomplete.append("schemathesis result missing")
        lines.append("- Schemathesis: **INCOMPLETE**")

    sboms = glob.glob(os.path.join(a.artifacts, "**", "sbom-*.json"), recursive=True)
    if jobs.get("sbom") == "success" and len(sboms) >= 2:
        lines.append("- SBOM (CycloneDX): %s" % ", ".join(os.path.basename(s) for s in sboms))
    else:
        incomplete.append("sbom job: %s" % jobs.get("sbom"))
        lines.append("- SBOM: **INCOMPLETE**")

    status = "FAILED" if failed else "INCOMPLETE" if incomplete else "PASSED"
    lines += ["", "**Result: %s**" % status]
    for x in failed + incomplete:
        lines.append("- " + x)
    os.makedirs(a.out, exist_ok=True)
    with open(os.path.join(a.out, "round3-summary.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    return 1 if failed else 2 if incomplete else 0


if __name__ == "__main__":
    sys.exit(main())
