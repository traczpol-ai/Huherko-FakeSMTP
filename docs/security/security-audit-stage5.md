# security-audit-stage5 (Huherko FakeSMTP, security audit stage 5)

Date: 2026-12-17 · Base: claude/project-thread-fsur1h (round 4, PR #3, not merged) at a00f999 · Branch: claude/project-thread-3hinnj (PR #4, base = round 4 branch; NOT merged to master)

All dynamic tests ran in GitHub Actions on loopback instances with temporary databases and synthetic users (and a memory-limited container). Nothing touched production or external services.

## 1. Executive Summary

**Final verdict: PASS WITH WARNINGS. No Critical finding. One High finding (R5-007, unauthenticated memory exhaustion over SMTP, confirmed RA-005) and four Medium/Low findings were confirmed by tests that FAILED on the round 4 code and PASSED after the fix, in GitHub Actions. All nine findings of this round are fixed and re-tested. The verdict is not plain PASS because some items could not be tested in CI (real Entra tenant, Outlook, a real browser, distributed slow-client attacks), two potential Lows from round 4 remain open (R4-P01, R4-P02), the administrator can switch the new default of refusing clear-text IMAP/POP3 login off (accepted risk), two HIGH CVEs in the base image (CVE-2026-150246 in the Ubuntu packages login.defs and passwd) have no fix upstream, and the CSP is still Report-Only (owner decision RA-009).**

| Severity | Count | IDs |
|---|---|---|
| Critical | 0 | - |
| High | 1 | R5-007 |
| Medium | 3 | R5-001, R5-002, R5-009 |
| Low | 2 | R5-006, R5-008 |

## 2. Findings

### R5-007 [HIGH] One unauthenticated client could exhaust the memory of the process and get the container OOM-killed with 100 concurrent large SMTP messages (RA-005 confirmed)
- Class: confirmed (CWE-770, A04:2021 Insecure Design)
- Location: smtpserver/Rnwood.SmtpServer/Verbs/DataVerb.cs (in-flight budget of 512 MB raw bytes, released before the message was parsed and stored)
- Description and fix: A message in memory occupies about three times its size and the reservation was released as soon as the data was read, while parsing and storing still held the copies. 100 connections x 30 MB killed a container limited to 768 MiB (peak 728 MiB, OOMKilled=true, no recovery). The budget is now one eighth of the memory the process may use (64-512 MB) and is held until the message is stored; excess senders get 452.
- Re-test: smtp_load.py scenario big: OOMKilled=true on the round 4 code (run 50044184808), OOMKilled=false, peak 463 MiB, server alive and delivering after the fix (run 50035521829)
- Status: **fixed**

### R5-001 [MEDIUM] An open SignalR connection survived logout, session revocation, demotion, account disabling, password change and token revocation
- Class: confirmed (CWE-613, A07:2021 Identification and Authentication Failures)
- Location: Huherko.FakeSmtp/Hubs/NotificationsHub.cs (authentication only at connect), fix: Hubs/HubConnectionRevalidator.cs
- Description and fix: SignalR validates the sign-in once when the WebSocket opens. A connection of an administrator stayed in the administrators group after logout, demotion or disabling and kept receiving the live server log and SMTP session events; a stolen cookie whose session the victim revoked kept its stream.
- Re-test: pentest R5-001-HUB-* (5 checks FAIL on the round 4 code in run 50044184830, PASS after the fix) + R5-001-HUB-VALID-STAYS (valid connections are not closed)
- Status: **fixed**

### R5-002 [MEDIUM] The notifications hub accepted WebSocket connections with the session cookie from another origin of the same site
- Class: confirmed (CWE-1385, A01:2021 Broken Access Control)
- Location: Huherko.FakeSmtp/Startup.cs (no Sec-Fetch-Site/Origin check outside /api), fix: Hubs/HubOriginPolicy.cs
- Description and fix: ADR-083 only covered /api. WebSockets are not subject to CORS and SameSite=Strict does not separate ports or sibling sub-domains, so a page of another application on the same host could open the hub with the victim's cookie and read live events (mailbox names, for administrators the server log and SMTP sessions).
- Re-test: pentest R5-002-HUB-ORIGIN: FAIL on the round 4 code (status 101 for same-site and cross-site origins), PASS after the fix (403, same-origin still works)
- Status: **fixed**

### R5-009 [MEDIUM] Slow-drip clients starved legitimate SMTP senders (RA-006 confirmed)
- Class: confirmed (CWE-400, A04:2021 Insecure Design)
- Location: smtpserver/Rnwood.SmtpServer/SmtpServer.cs (only a global connection limit)
- Description and fix: 100 connections from one address that send one line every 5 seconds held all 100 slots for 90 seconds; a legitimate sender from another address got 421. New MaxConnectionsPerClient (default 25, 0 = off) limits one address.
- Re-test: smtp_load.py scenario slow: legitimate delivery during the attack False on the round 4 code, True after the fix (25 held, 75 refused); unit test ConnectionsFromOneClientAboveThePerClientLimit_AreRefusedWith421
- Status: **fixed**

### R5-006 [LOW] IMAP accepted a clear-text password before STARTTLS when STARTTLS was the configured TLS mode
- Class: confirmed (CWE-319, A02:2021 Cryptographic Failures)
- Location: Huherko.FakeSmtp/Server/Imap/SessionHandler.cs (LOGIN, AUTHENTICATE PLAIN/XOAUTH2)
- Description and fix: Found by the new TLS tests: with ImapTlsMode=StartTls, LOGIN worked in clear text and LOGINDISABLED was not offered. POP3 already had Pop3SecureConnectionRequired. The new ImapSecureConnectionRequired (now default true for IMAP and POP3 by owner decision, switchable off by the administrator) refuses LOGIN/AUTHENTICATE until the connection is encrypted; the diagnostics warning for plaintext listeners now also covers the default IMAP listener with STARTTLS.
- Re-test: tls_mail_checks.py TLS-IMAP-STARTTLS-PLAINTEXT-LOGIN: FAIL without the setting (run 50044184808), PASS with it (run 50038409539); unit test DefaultImapWithStartTls_IsPlaintextCapableUnlessSecureConnectionIsRequired
- Status: **fixed (default on since owner decision; administrator can switch it off to accept the risk)**

### R5-008 [LOW] The Linux image contained an unused Go binary (/usr/bin/pebble) with 8 fixable HIGH CVEs
- Class: confirmed (CWE-1104, A06:2021 Vulnerable and Outdated Components)
- Location: Dockerfile.linux (base image mcr.microsoft.com/dotnet/aspnet:11.0)
- Description and fix: Trivy on the built image reported 8 HIGH CVEs with a fix (Go standard library and golang.org/x/net) in /usr/bin/pebble, which this image never starts (the entrypoint is dotnet). The binary is removed in the image.
- Re-test: Trivy image scan: HIGH 10 (fixable 8) before, HIGH 2 (fixable 0) after (runs 50044184808 and 50035521829)
- Status: **fixed**

## 3. Evidence: tests on the round 4 code against the fixed code

| Check | Round 4 code | Fixed code | Meaning |
|---|---|---|---|
| R5-001-HUB-R5ADMLOGOUT, -R5ADMDEMOTE, -R5DISABLED, -TOKEN, -PWCHANGE | FAIL (5) | PASS | connection stays open after the right was withdrawn |
| R5-002-HUB-ORIGIN | FAIL | PASS | same-site and cross-site WebSocket upgrade returned 101 |
| TLS-IMAP-STARTTLS-PLAINTEXT-LOGIN | FAIL | PASS (default after the owner decision) | clear-text LOGIN before STARTTLS accepted |
| smtp_load big (100 x 30 MB, 768 MiB container) | FAIL: OOMKilled=true, peak 728 MiB, server dead | PASS: OOMKilled=false, peak 463 MiB, outcomes 250:2, 452:1, error:97, legit delivery OK | RA-005 confirmed |
| smtp_load slow (100 slow-drip connections) | FAIL: legit sender got 421 | PASS: 25 held, 75 refused, legit delivery OK, peak 191 MiB | RA-006 confirmed |
| Trivy image | 10 HIGH, 8 fixable (pebble) | 2 HIGH, 0 fixable, 0 CRITICAL | R5-008 |

Run IDs: runs 50044184808 (round 5), 50044184830 (security), 50044184914 (round 3) at commit 2b38ca5 = round 4 application code with the new tests; the commit was reverted afterwards (history: eb2d6a0, 2b38ca5, reverted by e2a955e and 03c9a25). Fixed code: round 5 50035521829, round 3 50036826744, security 50038409540 (earlier commits with the same fixes) and the final run set at f858d85: round 5 50046993850 and 50046999786, security 50046993768 and 50046999794, round 3 50046993814 and 50046999730, package (unit tests, MSI) 50046993825: all green.

## 4. Previous Audit Regression

| Audit | Result |
|---|---|
| Round 1 SA-001..012 | all re-exercised by pentest.py: PASSED |
| Round 2 RA-001..RA-009 | RA-001..004, 008 re-exercised: PASSED. RA-005 and RA-006 are now load-tested: both confirmed and fixed (R5-007, R5-009). RA-009 (CSP Report-Only) accepted by owner |
| Round 3 R3-001, R3-002 | re-exercised: PASSED |
| Round 4 R4-001, R4-002, CI/CD | R4-001 and R4-002 re-exercised: PASSED; R4-P01, R4-P02 still open (NOT TESTED), R4-CI-004 accepted |

## 5. Security Test Coverage

- **Earlier audits (SA, RA, R3, R4)**: Every earlier regression check of pentest.py (208 checks) ran again and passed; R4-002 fix was merged from PR #3 and no longer reproduces (Schemathesis clean).
- **Authentication, sessions, cookies**: R5-004 cookie replay after logout, R5-005 session fixation, hub revalidation after logout/revocation/demotion/disable/password change/token revocation.
- **Authorization, user isolation (Admin, User A, User B)**: Existing 200+ checks (IDOR/BOLA on messages, exports, rules, folders, tokens, shares) re-run on the new code; no regression.
- **Web / WebSocket**: R5-002 origin check on /hubs, R5-003 oversized SignalR frame closes the connection, 40 parallel connections accepted without harm.
- **SMTP / MIME**: Fuzzer, smuggling, size limits, per-address and global connection limits, memory budget under load.
- **IMAP / POP3 TLS**: Certificate and host name, TLS 1.2/1.3 only, no weak ciphers, plaintext port gives no greeting, STARTTLS/STLS advertised, plaintext login refused when required, STARTTLS command injection, second STARTTLS.
- **Container**: Trivy image scan with gate on fixable HIGH/CRITICAL; non-root smoke test.
- **Resilience**: Memory and slow-client load in an isolated container (768 MiB, 1.5 CPU, 1024 pids, host network, own port 2525).

### Tools that ran

| Tool | Kind | Result |
|---|---|---|
| CodeQL (csharp, javascript-typescript) | SAST | RAN, PASSED |
| Semgrep | SAST | RAN, PASSED |
| OSV-Scanner, npm audit, dotnet list package --vulnerable | SCA | RAN, PASSED |
| Gitleaks (history) | Secrets | RAN, PASSED |
| Trivy config (Dockerfiles) | Container | RAN, PASSED |
| Trivy image scan (built Linux image, OS and library CVEs) [new] | Container | RAN, PASSED (gate: no fixable HIGH/CRITICAL) |
| OWASP ZAP baseline + API active scan (plain user) | DAST | RAN, PASSED (known startup flake needs rerun-failed-jobs) |
| tools/security/pentest.py (219 checks, 11 new round 5 checks) | API/SMTP/IMAP/POP3/SignalR | RAN, PASSED 219/219 |
| tools/security/tls_mail_checks.py [new]: IMAP and POP3, implicit TLS and STARTTLS/STLS, two instances | TLS | RAN, PASSED 30 checks, 0 failed |
| tools/security/smtp_load.py [new]: 100 x 30 MB and 100 slow connections, container 768 MiB / 1.5 CPU | Load | RAN, PASSED |
| fuzz_smtp.py, Schemathesis, CycloneDX SBOM (round 3 workflow) | Fuzzing | RAN, PASSED |
| Unit tests (unit-tests job), PowerShell/Pester, WiX, MSI install test | Regression | RAN, PASSED (MSI test has a known flaky 'database.db-shm locked'; rerun-failed-jobs) |

### NOT TESTED

- NOT TESTED: Microsoft Entra ID sign-in against a real tenant (R4-P01, R4-P02 stay open potential Lows). Not testable in CI.
- NOT TESTED: Opening exported .msg/.pst files in Outlook.
- NOT TESTED: Browser-level DOM XSS with a real browser against hostile mail.
- NOT TESTED: Distributed slow-client or memory attacks from many source addresses (the per-address limit does not stop them).
- NOT TESTED: Windows-specific behaviour beyond the CI MSI install test.
- NOT TESTED: Authenticated ZAP active scan as administrator (deliberately avoided, destructive).
- NOT TESTED: TLS tests used a throw-away self-signed certificate; certificate chains of a real CA were not tested.

## 6. Remediation

- R5-001: fixed
- R5-002: fixed
- R5-006: fixed (default on since owner decision; administrator can switch it off to accept the risk)
- R5-007: fixed
- R5-008: fixed
- R5-009: fixed

No feature was removed and no security mechanism was disabled. New settings: `ImapSecureConnectionRequired` (default true, like `Pop3SecureConnectionRequired`), `MaxConnectionsPerClient` (default 25); the SMTP in-flight budget is automatic.

## 7. Residual Risk

- IMAP and POP3 now refuse clear-text login by default on listeners with a TLS mode (owner decision). An administrator can switch it off (accepted risk); listeners with TLS mode None cannot upgrade and stay clear-text with a diagnostics warning.
- MaxConnectionsPerClient does not stop a distributed attacker; the memory budget protects the process but the legitimate sender may get 452 during an attack.
- SignalR connections are re-checked every 20 s; a withdrawn right still works for up to 20 s.
- Two HIGH findings in the base image (CVE-2026-150246, Ubuntu login.defs/passwd) have no fix upstream; the image scan gate only fails for fixable ones. Rebuild regularly.
- CSP is Report-Only (RA-009). R4-P01/R4-P02 (Entra) and R4-CI-004 (cache in release jobs) remain open/accepted.

## 8. GitHub Actions Results

- Baseline (round 4 code + new tests): runs 50044184808 (round 5), 50044184830 (security), 50044184914 (round 3) at commit 2b38ca5 = round 4 application code with the new tests; the commit was reverted afterwards (history: eb2d6a0, 2b38ca5, reverted by e2a955e and 03c9a25)
- Fixed code: round 5 50035521829, round 3 50036826744, security 50038409540 (earlier commits with the same fixes) and the final run set at f858d85: round 5 50046993850 and 50046999786, security 50046993768 and 50046999794, round 3 50046993814 and 50046999730, package (unit tests, MSI) 50046993825: all green
- Known flakes seen: ZAP startup (exit 3), MSI test 'database.db-shm locked', image pull; all cleared by `rerun-failed-jobs`, no code change.

## 9. Recommendations

- Merge PR #3 then PR #4 after review; release 1.0.20 only after the owner approves (tag is pushed by the owner).
- Keep the new default (clear-text IMAP/POP3 login refused when TLS is configured); document the switch for the administrators that accept the risk.
- Put the SMTP port behind a firewall or a front proxy when exposed beyond a trusted network (distributed clients).
- Run security-audit-round-5.yml weekly or before each release.
- Switch CSP to Enforce after one clean release; test Entra once on a real tenant.

## 10. Final Verdict

**PASS WITH WARNINGS.** No Critical finding. One High finding (R5-007, unauthenticated memory exhaustion over SMTP, confirmed RA-005) and four Medium/Low findings were confirmed by tests that FAILED on the round 4 code and PASSED after the fix, in GitHub Actions. All nine findings of this round are fixed and re-tested. The verdict is not plain PASS because some items could not be tested in CI (real Entra tenant, Outlook, a real browser, distributed slow-client attacks), two potential Lows from round 4 remain open (R4-P01, R4-P02), the administrator can switch the new default of refusing clear-text IMAP/POP3 login off (accepted risk), two HIGH CVEs in the base image (CVE-2026-150246 in the Ubuntu packages login.defs and passwd) have no fix upstream, and the CSP is still Report-Only (owner decision RA-009).

This statement covers only the tests that ran on the stated commits; it is not a guarantee of security.
