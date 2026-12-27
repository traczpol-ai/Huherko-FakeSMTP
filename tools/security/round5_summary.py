#!/usr/bin/env python3
"""Round 5 summary: base security report + TLS tests for IMAP/POP3 + container image CVE scan + SMTP memory/slow-client load test.
Exit 0 = PASSED, 1 = FAILED (finding), 2 = INCOMPLETE (something did not run). Warnings do not change the exit code but are listed."""
import argparse
import glob
import json
import os
import re
import sys


def load(pattern):
    hits = sorted(glob.glob(pattern, recursive=True))
    out = []
    for h in hits:
        try:
            with open(h, encoding="utf-8") as f:
                out.append(json.load(f))
        except (OSError, ValueError):
            pass
    return out


def mib(text):
    m = re.match(r"\s*([\d.]+)\s*([KMG]i?B)", text)
    if not m:
        return None
    v, u = float(m.group(1)), m.group(2).lower()
    return v * {"kb": 1 / 1024, "kib": 1 / 1024, "mb": 1, "mib": 1, "gb": 1024, "gib": 1024}[u]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--artifacts", required=True)
    ap.add_argument("--jobs", required=True)
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    jobs = json.loads(a.jobs)
    lines, failed, incomplete, warnings = ["# Security audit round 5 - run summary", ""], [], [], []

    base = load(os.path.join(a.artifacts, "**", "security-report.json"))
    if jobs.get("base") == "skipped":   # called by ci.yml, which runs and requires the workflow `security` itself
        lines.append("- Base scanners and penetration tests: workflow `security` of the same run")
    elif not base:
        incomplete.append("base security report missing (job result: %s)" % jobs.get("base"))
        lines.append("- Base scanners and penetration tests: **INCOMPLETE**")
    else:
        st = base[0].get("status") or base[0].get("summary", {}).get("status") or "UNKNOWN"
        lines.append("- Base scanners and penetration tests (CodeQL, Semgrep, OSV, Gitleaks, Trivy config, ZAP, pentest.py incl. R5 checks): **%s**" % st)
        if st == "FAILED":
            failed.append("base report FAILED")
        elif st != "PASSED":
            incomplete.append("base report status %s" % st)
    pen = load(os.path.join(a.artifacts, "**", "pentest.json"))
    if pen:
        res = pen[0].get("results", [])
        r5 = [r for r in res if r["id"].startswith("R5-")]
        lines.append("- pentest.py: %d checks, %d FAIL, %d ERROR; round 5 checks: %d (%d FAIL)" % (
            len(res), sum(r["status"] == "FAIL" for r in res), sum(r["status"] == "ERROR" for r in res), len(r5), sum(r["status"] == "FAIL" for r in r5)))

    # TLS
    tls = load(os.path.join(a.artifacts, "**", "tls-mail-*.json"))
    if jobs.get("tls-mail") != "success" or len(tls) < 2:
        incomplete.append("tls-mail job: %s, result files: %d" % (jobs.get("tls-mail"), len(tls)))
        lines.append("- TLS for IMAP and POP3: **INCOMPLETE**")
    else:
        allr = [r for t in tls for r in t["results"]]
        bad = [r for r in allr if r["status"] == "FAIL"]
        err = [r for r in allr if r["status"] == "ERROR"]
        lines.append("- TLS for IMAP and POP3 (implicit TLS and STARTTLS/STLS, 2 instances): %d checks, %d FAIL, %d not executable" % (len(allr), len(bad), len(err)))
        for r in bad:
            lines.append("  - FAIL %s: %s (%s)" % (r["id"], r["name"], r["evidence"]))
            failed.append("TLS check %s" % r["id"])
        for r in err:
            incomplete.append("TLS check %s: %s" % (r["id"], r["evidence"]))

    # Image CVEs
    img = load(os.path.join(a.artifacts, "**", "trivy-image.json"))
    if jobs.get("image-scan") != "success" or not img:
        incomplete.append("image-scan job: %s" % jobs.get("image-scan"))
        lines.append("- Container image CVE scan: **INCOMPLETE**")
    else:
        vulns = []
        for r in img[0].get("Results", []):
            for v in (r.get("Vulnerabilities") or []):
                v["_target"] = "%s [%s]" % (r.get("Target", "?"), r.get("Type", "?"))
                vulns.append(v)
        by = {}
        for v in vulns:
            by.setdefault(v.get("Severity", "UNKNOWN"), []).append(v)
        fixable = lambda sev: [v for v in by.get(sev, []) if v.get("FixedVersion")]  # noqa: E731
        lines.append("- Container image CVE scan (Trivy on the built Linux image, OS packages + .NET dependencies): CRITICAL %d (fixable %d), HIGH %d (fixable %d), MEDIUM %d, LOW %d" % (
            len(by.get("CRITICAL", [])), len(fixable("CRITICAL")), len(by.get("HIGH", [])), len(fixable("HIGH")), len(by.get("MEDIUM", [])), len(by.get("LOW", []))))
        for sev in ("CRITICAL", "HIGH"):
            for v in fixable(sev)[:25]:
                lines.append("  - %s %s %s %s -> fixed in %s (in %s)" % (sev, v.get("VulnerabilityID"), v.get("PkgName"), v.get("InstalledVersion"), v.get("FixedVersion"), v["_target"]))
        unfixed = [v for v in by.get("CRITICAL", []) + by.get("HIGH", []) if not v.get("FixedVersion")]
        for v in unfixed[:15]:
            lines.append("  - no fix available yet: %s %s %s %s (in %s)" % (v.get("Severity"), v.get("VulnerabilityID"), v.get("PkgName"), v.get("InstalledVersion"), v["_target"]))
        if fixable("CRITICAL"):
            failed.append("fixable CRITICAL CVE in the image: %s" % ", ".join(sorted({v["VulnerabilityID"] for v in fixable("CRITICAL")})[:10]))
        if fixable("HIGH"):
            warnings.append("fixable HIGH CVE in the image (base image / package update): %d" % len(fixable("HIGH")))

    # Load
    big = load(os.path.join(a.artifacts, "**", "smtp-load-big.json"))
    slow = load(os.path.join(a.artifacts, "**", "smtp-load-slow.json"))
    if jobs.get("memory-load") != "success" or not big or not slow or "error" in big[0] or "error" in slow[0]:
        incomplete.append("memory-load job: %s" % jobs.get("memory-load"))
        lines.append("- SMTP memory / slow-client load test: **INCOMPLETE**")
    else:
        def peak_of(name):
            files = glob.glob(os.path.join(a.artifacts, "**", "mem-%s.txt" % name), recursive=True)
            vals = [mib(l.split("/")[0]) for f in files[:1] for l in open(f).read().splitlines() if "/" in l]
            vals = [v for v in vals if v is not None]
            return max(vals) if vals else None

        def oom_of(name):
            files = glob.glob(os.path.join(a.artifacts, "**", "oom-%s.txt" % name), recursive=True)
            return open(files[0]).read().strip() if files else "unknown"

        rb, rs = big[0], slow[0]
        pb, ps = peak_of("big"), peak_of("slow")
        ob, os_ = oom_of("big"), oom_of("slow")
        lines.append("- SMTP memory load (RA-005): %d connections x %d MB; outcomes %s in %s s; peak container memory %s MiB (limit 768 MiB); OOMKilled=%s; server alive afterwards: %s; legitimate delivery afterwards: %s" % (
            rb["big"]["connections"], rb["big"]["size_mb"], rb["big"]["outcomes"], rb["big"]["seconds"], "%.0f" % pb if pb else "unknown", ob, rb["alive_after_big"], rb["legit_after_big"]["ok"]))
        lines.append("- SMTP slow clients (RA-006): %d connections sending one line every 5 s for %d s; outcomes %s; peak memory %s MiB; OOMKilled=%s; legitimate delivery during the attack: %s (%s); after: %s" % (
            rs["slow"]["connections"], rs["slow"]["seconds"], rs["slow"]["outcomes"], "%.0f" % ps if ps else "unknown", os_, rs["slow"]["legit_during"]["ok"], rs["slow"]["legit_during"]["info"], rs["legit_after_slow"]["ok"]))
        if ob.lower() == "true" or os_.lower() == "true":
            failed.append("the container was OOM-killed by the SMTP load (big messages: %s, slow clients: %s)" % (ob, os_))
        if pb is None or ps is None or "unknown" in (ob, os_):
            incomplete.append("memory measurement missing")
        if not rb["alive_after_big"] or not rb["legit_after_big"]["ok"]:
            failed.append("SMTP did not recover after the large-message load")
        if not rs["alive_after_slow"] or not rs["legit_after_slow"]["ok"]:
            failed.append("SMTP did not recover after the slow-client load")
        if not rs["slow"]["legit_during"]["ok"]:
            warnings.append("slow-client attack starves legitimate senders while it lasts (RA-006 confirmed as availability weakness)")

    status = "FAILED" if failed else "INCOMPLETE" if incomplete else "PASSED"
    lines += ["", "**Result: %s%s**" % (status, " WITH WARNINGS" if status == "PASSED" and warnings else "")]
    for x in failed + incomplete:
        lines.append("- " + x)
    for x in warnings:
        lines.append("- warning: " + x)
    os.makedirs(a.out, exist_ok=True)
    with open(os.path.join(a.out, "round5-summary.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    return 1 if failed else 2 if incomplete else 0


if __name__ == "__main__":
    sys.exit(main())
