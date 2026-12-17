#!/usr/bin/env python3
"""Builds docs/security/security-audit-stage5.{md,html,json} (single source of truth: the data below plus tools/security/audit-findings.json).

Usage: python3 tools/security/build_audit05_report.py docs/security
Every number was read from the logs of the GitHub Actions runs named in RUNS; nothing is invented.
Status vocabulary: PASSED / FAILED / NOT TESTED / INCOMPLETE.
"""
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from build_audit04_report import to_html  # noqa: E402

TITLE = "security-audit-stage5"
HERE = os.path.dirname(os.path.abspath(__file__))
RUNS = {
    "date": "2026-12-17",
    "audited_base": "claude/project-thread-fsur1h (round 4, PR #3, not merged) at a00f999",
    "audit_branch": "claude/project-thread-3hinnj (PR #4, base = round 4 branch; NOT merged to master)",
    "baseline_demo": "runs 50044184808 (round 5), 50044184830 (security), 50044184914 (round 3) at commit 2b38ca5 = round 4 application code with the new tests; the commit was reverted afterwards (history: eb2d6a0, 2b38ca5, reverted by e2a955e and 03c9a25)",
    "fixed_runs": "round 5 50035521829, round 3 50036826744, security 50038409540 (earlier commits with the same fixes) and the final run set at f858d85: round 5 50046993850 and 50046999786, security 50046993768 and 50046999794, round 3 50046993814 and 50046999730, package (unit tests, MSI) 50046993825: all green",
}

VERDICT_TEXT = ("PASS WITH WARNINGS. No Critical finding. One High finding (R5-007, unauthenticated memory exhaustion over SMTP, confirmed RA-005) and four Medium/Low findings were "
                "confirmed by tests that FAILED on the round 4 code and PASSED after the fix, in GitHub Actions. All nine findings of this round are fixed and re-tested. "
                "The verdict is not plain PASS because some items could not be tested in CI (real Entra tenant, Outlook, a real browser, distributed slow-client attacks), "
                "two potential Lows from round 4 remain open (R4-P01, R4-P02), the administrator can switch the new default of refusing clear-text IMAP/POP3 login off (accepted risk), "
                "two HIGH CVEs in the base image (CVE-2026-150246 in the Ubuntu packages login.defs and passwd) have no fix upstream, and the CSP is still Report-Only (owner decision RA-009).")

SCANNERS = [
    ("CodeQL (csharp, javascript-typescript)", "SAST", "RAN, PASSED"),
    ("Semgrep", "SAST", "RAN, PASSED"),
    ("OSV-Scanner, npm audit, dotnet list package --vulnerable", "SCA", "RAN, PASSED"),
    ("Gitleaks (history)", "Secrets", "RAN, PASSED"),
    ("Trivy config (Dockerfiles)", "Container", "RAN, PASSED"),
    ("Trivy image scan (built Linux image, OS and library CVEs) [new]", "Container", "RAN, PASSED (gate: no fixable HIGH/CRITICAL)"),
    ("OWASP ZAP baseline + API active scan (plain user)", "DAST", "RAN, PASSED (known startup flake needs rerun-failed-jobs)"),
    ("tools/security/pentest.py (219 checks, 11 new round 5 checks)", "API/SMTP/IMAP/POP3/SignalR", "RAN, PASSED 219/219"),
    ("tools/security/tls_mail_checks.py [new]: IMAP and POP3, implicit TLS and STARTTLS/STLS, two instances", "TLS", "RAN, PASSED 30 checks, 0 failed"),
    ("tools/security/smtp_load.py [new]: 100 x 30 MB and 100 slow connections, container 768 MiB / 1.5 CPU", "Load", "RAN, PASSED"),
    ("fuzz_smtp.py, Schemathesis, CycloneDX SBOM (round 3 workflow)", "Fuzzing", "RAN, PASSED"),
    ("Unit tests (unit-tests job), PowerShell/Pester, WiX, MSI install test", "Regression", "RAN, PASSED (MSI test has a known flaky 'database.db-shm locked'; rerun-failed-jobs)"),
]

BASELINE = [
    ("R5-001-HUB-R5ADMLOGOUT, -R5ADMDEMOTE, -R5DISABLED, -TOKEN, -PWCHANGE", "FAIL (5)", "PASS", "connection stays open after the right was withdrawn"),
    ("R5-002-HUB-ORIGIN", "FAIL", "PASS", "same-site and cross-site WebSocket upgrade returned 101"),
    ("TLS-IMAP-STARTTLS-PLAINTEXT-LOGIN", "FAIL", "PASS (default after the owner decision)", "clear-text LOGIN before STARTTLS accepted"),
    ("smtp_load big (100 x 30 MB, 768 MiB container)", "FAIL: OOMKilled=true, peak 728 MiB, server dead", "PASS: OOMKilled=false, peak 463 MiB, outcomes 250:2, 452:1, error:97, legit delivery OK", "RA-005 confirmed"),
    ("smtp_load slow (100 slow-drip connections)", "FAIL: legit sender got 421", "PASS: 25 held, 75 refused, legit delivery OK, peak 191 MiB", "RA-006 confirmed"),
    ("Trivy image", "10 HIGH, 8 fixable (pebble)", "2 HIGH, 0 fixable, 0 CRITICAL", "R5-008"),
]

COVERAGE = [
    ("Earlier audits (SA, RA, R3, R4)", "Every earlier regression check of pentest.py (208 checks) ran again and passed; R4-002 fix was merged from PR #3 and no longer reproduces (Schemathesis clean)."),
    ("Authentication, sessions, cookies", "R5-004 cookie replay after logout, R5-005 session fixation, hub revalidation after logout/revocation/demotion/disable/password change/token revocation."),
    ("Authorization, user isolation (Admin, User A, User B)", "Existing 200+ checks (IDOR/BOLA on messages, exports, rules, folders, tokens, shares) re-run on the new code; no regression."),
    ("Web / WebSocket", "R5-002 origin check on /hubs, R5-003 oversized SignalR frame closes the connection, 40 parallel connections accepted without harm."),
    ("SMTP / MIME", "Fuzzer, smuggling, size limits, per-address and global connection limits, memory budget under load."),
    ("IMAP / POP3 TLS", "Certificate and host name, TLS 1.2/1.3 only, no weak ciphers, plaintext port gives no greeting, STARTTLS/STLS advertised, plaintext login refused when required, STARTTLS command injection, second STARTTLS."),
    ("Container", "Trivy image scan with gate on fixable HIGH/CRITICAL; non-root smoke test."),
    ("Resilience", "Memory and slow-client load in an isolated container (768 MiB, 1.5 CPU, 1024 pids, host network, own port 2525)."),
]

NOT_TESTED = [
    "Microsoft Entra ID sign-in against a real tenant (R4-P01, R4-P02 stay open potential Lows). Not testable in CI.",
    "Opening exported .msg/.pst files in Outlook.",
    "Browser-level DOM XSS with a real browser against hostile mail.",
    "Distributed slow-client or memory attacks from many source addresses (the per-address limit does not stop them).",
    "Windows-specific behaviour beyond the CI MSI install test.",
    "Authenticated ZAP active scan as administrator (deliberately avoided, destructive).",
    "TLS tests used a throw-away self-signed certificate; certificate chains of a real CA were not tested.",
]

RESIDUAL = [
    "IMAP and POP3 now refuse clear-text login by default on listeners with a TLS mode (owner decision). An administrator can switch it off (accepted risk); listeners with TLS mode None cannot upgrade and stay clear-text with a diagnostics warning.",
    "MaxConnectionsPerClient does not stop a distributed attacker; the memory budget protects the process but the legitimate sender may get 452 during an attack.",
    "SignalR connections are re-checked every 20 s; a withdrawn right still works for up to 20 s.",
    "Two HIGH findings in the base image (CVE-2026-150246, Ubuntu login.defs/passwd) have no fix upstream; the image scan gate only fails for fixable ones. Rebuild regularly.",
    "CSP is Report-Only (RA-009). R4-P01/R4-P02 (Entra) and R4-CI-004 (cache in release jobs) remain open/accepted.",
]

RECOMMENDATIONS = [
    "Merge PR #3 then PR #4 after review; release 1.0.20 only after the owner approves (tag is pushed by the owner).",
    "Keep the new default (clear-text IMAP/POP3 login refused when TLS is configured); document the switch for the administrators that accept the risk.",
    "Put the SMTP port behind a firewall or a front proxy when exposed beyond a trusted network (distributed clients).",
    "Run security-audit-round-5.yml weekly or before each release.",
    "Switch CSP to Enforce after one clean release; test Entra once on a real tenant.",
]


def findings():
    d = json.load(open(os.path.join(HERE, "audit-findings.json"), encoding="utf-8"))["findings"]
    return [f for f in d if f["id"].startswith("R5-")]


def md():
    F = findings()
    L = [f"# {TITLE} (Huherko FakeSMTP, security audit stage 5)", "",
         f"Date: {RUNS['date']} · Base: {RUNS['audited_base']} · Branch: {RUNS['audit_branch']}", "",
         "All dynamic tests ran in GitHub Actions on loopback instances with temporary databases and synthetic users (and a memory-limited container). Nothing touched production or external services.", "",
         "## 1. Executive Summary", "", f"**Final verdict: {VERDICT_TEXT}**", "",
         "| Severity | Count | IDs |", "|---|---|---|"]
    for s in ("Critical", "High", "Medium", "Low"):
        ids = [f["id"] for f in F if f["severity"] == s]
        L.append(f"| {s} | {len(ids)} | {', '.join(ids) or '-'} |")
    L += ["", "## 2. Findings", ""]
    for s in ("Critical", "High", "Medium", "Low"):
        for f in [x for x in F if x["severity"] == s]:
            L += [f"### {f['id']} [{s.upper()}] {f['title']}", f"- Class: {f['classification']} ({f['cwe']}, {f['owasp']})", f"- Location: {f['location']}",
                  f"- Description and fix: {f['description']}", f"- Re-test: {f['retest']}", f"- Status: **{f['status']}**", ""]
    L += ["## 3. Evidence: tests on the round 4 code against the fixed code", "", "| Check | Round 4 code | Fixed code | Meaning |", "|---|---|---|---|"]
    for r in BASELINE:
        L.append("| " + " | ".join(r) + " |")
    L += ["", f"Run IDs: {RUNS['baseline_demo']}. Fixed code: {RUNS['fixed_runs']}.", "",
          "## 4. Previous Audit Regression", "",
          "| Audit | Result |", "|---|---|",
          "| Round 1 SA-001..012 | all re-exercised by pentest.py: PASSED |",
          "| Round 2 RA-001..RA-009 | RA-001..004, 008 re-exercised: PASSED. RA-005 and RA-006 are now load-tested: both confirmed and fixed (R5-007, R5-009). RA-009 (CSP Report-Only) accepted by owner |",
          "| Round 3 R3-001, R3-002 | re-exercised: PASSED |",
          "| Round 4 R4-001, R4-002, CI/CD | R4-001 and R4-002 re-exercised: PASSED; R4-P01, R4-P02 still open (NOT TESTED), R4-CI-004 accepted |", "",
          "## 5. Security Test Coverage", ""]
    for a, b in COVERAGE:
        L.append(f"- **{a}**: {b}")
    L += ["", "### Tools that ran", "", "| Tool | Kind | Result |", "|---|---|---|"]
    for t in SCANNERS:
        L.append("| " + " | ".join(t) + " |")
    L += ["", "### NOT TESTED", ""] + [f"- NOT TESTED: {n}" for n in NOT_TESTED]
    L += ["", "## 6. Remediation", ""]
    for f in F:
        L.append(f"- {f['id']}: {f['status']}")
    L += ["", "No feature was removed and no security mechanism was disabled. New settings: `ImapSecureConnectionRequired` (default true, like `Pop3SecureConnectionRequired`), `MaxConnectionsPerClient` (default 25); the SMTP in-flight budget is automatic.", "",
          "## 7. Residual Risk", ""] + [f"- {r}" for r in RESIDUAL]
    L += ["", "## 8. GitHub Actions Results", "", f"- Baseline (round 4 code + new tests): {RUNS['baseline_demo']}", f"- Fixed code: {RUNS['fixed_runs']}",
          "- Known flakes seen: ZAP startup (exit 3), MSI test 'database.db-shm locked', image pull; all cleared by `rerun-failed-jobs`, no code change.", "",
          "## 9. Recommendations", ""] + [f"- {r}" for r in RECOMMENDATIONS]
    L += ["", "## 10. Final Verdict", "", f"**PASS WITH WARNINGS.** {VERDICT_TEXT.split('. ', 1)[1]}", "",
          "This statement covers only the tests that ran on the stated commits; it is not a guarantee of security."]
    return "\n".join(L) + "\n"


def main():
    dest = sys.argv[1] if len(sys.argv) > 1 else "docs/security"
    os.makedirs(dest, exist_ok=True)
    text = md()
    open(os.path.join(dest, TITLE + ".md"), "w", encoding="utf-8").write(text)
    open(os.path.join(dest, TITLE + ".html"), "w", encoding="utf-8").write(to_html(text))
    json.dump({"report": TITLE, "verdict": "PASS WITH WARNINGS", "verdict_text": VERDICT_TEXT, "runs": RUNS, "findings": findings(),
               "baseline_vs_fixed": [dict(zip(("check", "round4_code", "fixed_code", "meaning"), r)) for r in BASELINE],
               "tools": [dict(zip(("tool", "kind", "status"), t)) for t in SCANNERS], "coverage": [dict(zip(("area", "result"), c)) for c in COVERAGE],
               "not_tested": NOT_TESTED, "residual_risk": RESIDUAL, "recommendations": RECOMMENDATIONS},
              open(os.path.join(dest, TITLE + ".json"), "w", encoding="utf-8"), indent=2, ensure_ascii=False)
    print("written", dest)


if __name__ == "__main__":
    main()
