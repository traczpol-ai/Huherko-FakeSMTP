# Huherko FakeSMTP - Security Audit Round 3

Date: 2026-12-17 · Scope: whole repository at `master` c76999ed plus the round 3 branch (`claude/project-thread-nyyvsm`, PR #2) · Method: source review, live attacks on a throw-away instance in GitHub Actions, fuzzing, supply-chain scanners.
All dynamic tests ran against a loopback instance with a temporary database and synthetic users. Nothing touched production.

## Executive Summary

**Result of the final run (commit 4f0c101f): PASSED, with the residual risks listed below.** The `security` workflow and the new `security-audit-round-3` workflow are green; `pentest.py` ran 185 checks with 0 failures and 0 errors; the fuzzer found no crash; Schemathesis generated 3,490 cases with no server error; unit tests are green.

Round 3 found **two confirmed vulnerabilities that the two earlier audits and the scanners missed**, both fixed and regression-tested:

| ID | Severity | Title | Status |
|---|---|---|---|
| R3-001 | High (CVSS 3.1 6.5, `AV:N/AC:L/PR:L/UI:N/S:U/C:H/I:N/A:N`, my estimate) | Finished export stays downloadable after the owner's `EXPORT_*` permission was withdrawn or the account was disabled | Fixed |
| R3-002 | Medium (CVSS 3.1 4.3, `AV:N/AC:L/PR:L/UI:N/S:U/C:N/I:N/A:L`, my estimate) | Message detail returns HTTP 500 for deeply nested MIME | Fixed |

Nothing Critical was found. No open Critical or High remains. "PASSED" means the automated gate passed and the manual review found nothing further; it is not a proof of absence of vulnerabilities (see Residual Risk).

## Attack Surface

- **Listeners**: SMTP (DATA, AUTH, SIZE, pipelining, 8BITMIME), IMAP, POP3 (LumiSoft-derived, vendored), all with connection / line / recipient limits (SA-004, SA-011).
- **Panel and REST API** (`/api/*`, SignalR hub): cookie sessions (same-site guard ADR-083, antiforgery), API tokens (`Authorization: Bearer fakesmtp_...`, also XOAUTH2 on the mail protocols), passkeys, Entra ID OIDC (code + PKCE).
- **Data paths**: message store (SQLite), attachments served by the API, HTML sanitizer, exports (CSV/XLSX/EML/MSG/PDF/PST, background jobs, file store), import (.eml/.msg), branding upload (PNG/JPEG/SVG), TLS certificate upload, relay rules (outbound SMTP), mail rules, JS scripting (Jint, administrator-defined).
- **Trust boundaries**: anonymous / user / administrator; SMTP sender (fully untrusted content) / panel user; panel / file system (data directory); panel / outbound relay and Entra.
- **Delivery**: GitHub Actions (CI, security, release), Dockerfiles (non-root Linux image), MSI / Windows service scripts, npm and NuGet dependencies.

## Confirmed Vulnerabilities

### R3-001 [HIGH] Export download not re-authorized (CWE-613 / CWE-285, OWASP A01:2021)
- **Location**: `Huherko.FakeSmtp/Server/Export/ExportJobService.cs`, `OpenDownloadAsync`.
- **Cause**: the download checked job ownership and expiry only. The permission is evaluated when a job is created and again when it runs, but not when the finished file is handed out.
- **Impact**: a user whose export right was removed (or whose account was disabled) could keep downloading previously generated exports for the retention period (`ExportRetentionHours`), including exports of other users' mailboxes created with `EXPORT_OTHER_USERS`. This defeats an administrator's response to a compromised or departing account.
- **Evidence**: baseline run [49993154919] (same tests, unfixed server): `FAIL R3-001-EXPORT-REVOKE ... download before=200, after revocation=200 (2020 bytes)`. With the fix the same checks PASS (`R3-001-EXPORT-REVOKE`, `R3-001-EXPORT-DISABLED`).
- **Fix**: the download re-reads the owner's current effective rights (`ExportPermissions.LoadAsync`: enabled account, format flag, `EXPORT_OTHER_USERS` for a foreign scope) and answers 404 plus an `export.denied` audit entry when they are gone.
- **Regression tests**: `ExportTests.Download_IsRefused_AfterTheOwnerLosesThePermissionOrIsDisabled_R3_001`, pentest `R3-001-EXPORT-REVOKE`, `R3-001-EXPORT-DISABLED`.

### R3-002 [MEDIUM] HTTP 500 on messages with deeply nested MIME (CWE-674, OWASP A04:2021)
- **Location**: `Huherko.FakeSmtp/ApiModel/Message.cs` (`HandleMimeEntity`), `ApiModel/MimeEntityVisitor.cs`.
- **Cause**: the MIME part tree was serialized without a depth limit; MVC's `System.Text.Json` allows 32 levels and each part uses two. The server log shows `JsonException: A possible object cycle was detected ... maximum allowed depth of 32 ... Path: $.Parts.ChildParts.ChildParts...`.
- **Impact**: any sender can store a message that can never be opened in the panel or through `GET /api/messages/{id}` (availability and integrity of the user's mail view; the message cannot be inspected, only deleted). Not remotely exploitable beyond the mailbox of the recipient.
- **Evidence**: pentest `R3-MIME-NO-5XX` failed on the first live run: `500 / subject='R3 nested'` and `500 / subject='deep'` (the latter is the 300-level message the first audit already sent but only checked via the list endpoint).
- **Fix**: at most 12 levels are summarized (`MimeEntityVisitor.MaxSummaryDepth`), a message warning tells the user that deeper parts are not listed; the raw message stays downloadable.
- **Regression tests**: `MimeParsingRegressionTests.DeeplyNestedMime_R3_002_IsSummarizedWithinTheJsonDepthLimit` (40 and 300 levels, serialized with `MaxDepth = 32`), pentest `R3-MIME-NO-5XX` (PASS after the fix).

## Potential Vulnerabilities (need a decision or further verification)

| ID | Severity | Observation | Recommendation |
|---|---|---|---|
| R3-P1 | Low | Any authenticated user can import an `.eml` with arbitrary headers/From into the inbox of other users (`POST api/messages/import` with `userIds`). It is by design (ADR-061) but allows spoofed mail between users of one instance. | Decide whether import-to-others needs its own permission; at minimum mark imported messages in the UI and audit (audit entry exists). |
| R3-P2 | Low | When `Entra.RedirectUri` is empty the redirect URI is built from the request `Host` header; the HTTP-to-HTTPS redirect also reuses it. Entra rejects unregistered redirect URIs and the redirect answer is `no-store`, so no exploit was found. | Set `RedirectUri` explicitly (docs) or configure host filtering (`AllowedHosts`). |
| R3-P3 | Low | `MimeEntity.ToString().Length` is computed for every part (`Size`), which is quadratic for deep or very wide messages. The 3,000-part and 12-level cases ran within limits. | Compute sizes from stream lengths. |
| RA-009 | Medium | CSP is still `Report-Only` by default (owner has not decided). | Switch `ContentSecurityPolicyMode` to `Enforce` after one clean release. |
| RA-005 / RA-006 | Medium / Low | Aggregate SMTP memory and slow-drip session lifetime were fixed in round 2 by code, but were not load-tested on the shared runner in either round. | Test on a dedicated runner or with container memory limits. |

## Previous Audit Verification

Every fixed finding of the first audit (SA-001..SA-012) and the re-audit (RA-001..RA-008) was re-tested on the live instance in this run. A fix counts as verified only where a check actually exercised it:

| Finding | Live evidence in this run | Verdict |
|---|---|---|
| SA-001, SA-003 (stack traces, paths) | `ERR-DISCLOSURE*`, `MALFORMED-JSON`, `ID-TAMPER`, plus new `R3-PARSER-ABUSE`, `R3-QUERY-ABUSE`, `R3-MIME-NO-5XX` | Holds. R3-002 showed one remaining 500 (generic body, no stack trace leaked). |
| SA-002, SA-005 (headers, HSTS) | `HDR-*` checks, container job | Holds |
| SA-004, SA-010, SA-011 (limits, SIZE, POP3) | `SMTP-CONN-LIMIT`, `SMTP-RCPT-LIMIT`, `SMTP-SIZE-*`, `POP3-*`, `IMAP-CONN-LIMIT`, fuzzer liveness | Holds |
| SA-006 (css-what) | `npm audit` in the dependency job, no findings | Holds |
| SA-007 (attachment names) | `ATTACH-DISPOSITION` and the new 20 hostile attachment-name variants (CR/LF, NUL, traversal, RFC 2231, RTL) in `R3-MIME-HEADER-INJECTION` / `R3-MIME-ACTIVE-ATTACHMENT` | Holds |
| SA-008 (CSP) | header present, Report-Only | Partial (RA-009 open) |
| SA-009 (root container) | `container` job | Holds |
| SA-012 (export entry names) | `EXPORT-EML`, `EXPORT-MSG` | Holds |
| RA-001..RA-003 (BCC visibility) | `BCC-VIEW`, `BCC-SEARCH`, `BCC-RULE-DRAFT`, `BCC-RULE-ORACLE`, `BCC-IMAP-SEARCH` | Holds |
| RA-004 (SMTP smuggling) | `SMTP-SMUGGLING` | Holds |
| RA-007 (lockout) | `BRUTE-FORCE`, new `R3-RACE-LOCKOUT` (40 parallel guesses: the lock still engages, the counter is atomic) | Holds (accepted risk per owner) |
| RA-008 (passkey / OAuth2 on mail protocols) | was only unit-tested; new live check `R3-RA008-IMAP-PASSKEY`: password refused, XOAUTH2 with the API token accepted, forged token refused | Verified live for IMAP; POP3 and SMTP AUTH remain covered by unit tests only |
| RA-005, RA-006 | not load-tested | Unverified (see above) |

New variants tried and found safe: revocation paths for sessions, tokens and IMAP (`R3-DISABLED-ACCESS`), role demotion (`R3-DEMOTION`), ACL withdrawal across all read endpoints (`R3-ACL-WITHDRAW`).

## Automated Security Tests

Workflow `security-audit-round-3.yml` (manual or pull request; read-only token, actions pinned to commit SHAs, 40-minute limits, loopback-only instance, no secrets, no deployment) calls `security.yml` and adds fuzzing and SBOM jobs.

| Tool | Result (commit 4f0c101f) |
|---|---|
| CodeQL (C#, JS/TS, `security-extended`), Semgrep 1.189 | no untriaged finding |
| OSV-Scanner, `npm audit`, `dotnet list package --vulnerable` | no untriaged finding |
| Gitleaks (full history), Trivy config | clean |
| OWASP ZAP baseline + authenticated active API scan | no untriaged High; one non-reproducing "PII Disclosure" (Luhn match on random ids) on `/api/messages/export` was triaged as a false positive with reasoning, and the report now prints ZAP's evidence string so a recurrence can be judged |
| `tools/security/pentest.py` | 185 checks, 0 FAIL, 0 ERROR (20 are new round 3 checks) |
| `tools/security/fuzz_smtp.py` (mutational, seed 20261217, 240 s) | 348 SMTP command sequences and 307 MIME messages (302 accepted), 0 crashes, server alive at the end |
| Schemathesis 4.36.2, `not_a_server_error`, 25 examples per operation, plain-user API token | 3,490 cases, 0 failures (admin-only operations answered 401/403 and were not fuzzed) |
| CycloneDX SBOM | `sbom-dotnet.json` and `sbom-npm.json` (artifact `round3-sbom`, 90 days) |
| Unit tests (about 1,560 plus the new ones) | green |

Fuzzing note: the fuzzer is black-box and Python-based because the project is .NET and no coverage-guided .NET fuzzer (SharpFuzz/libFuzzer) could be built or run in this environment. Crash inputs are written to `out/fuzz-crashes/` and replayable with `fuzz_smtp.py --replay DIR`; none were produced, so no crash corpus was added to the repository. A coverage-guided run against `MimeKit`/`MessageConverter` would be a worthwhile next step.

## Penetration Testing Results

| Scenario | What was attempted | Result |
|---|---|---|
| A. User without privileges | read/download/export other users' messages by id, admin APIs, mass assignment (`role`, `userId`, `exportFormats` etc.), self-promotion, demotion races | Refused everywhere (`IDOR-*`, `PRIV-ESC`, `R3-MASS-ASSIGN`, `R3-DEMOTION`) |
| B. Hostile SMTP message | 29 XSS / MIME / header / encoding / size-lie / nested / many-part / 60 KB header messages; every read path and every attachment requested afterwards | One real defect (R3-002); no script execution, no header injection, no inline active attachments |
| C. API attack | no / invalid / revoked token, parameter and id tampering, depth-bomb and truncated JSON, wrong content types, route and verb tampering, CORS, cross-site cookie use | Safe; no 5xx, no stack traces |
| D. Logic attacks | export after revocation, access after ACL withdrawal, disabled account with live session/token/IMAP, 40-way parallel login guessing, 60-way parallel delete/read/export of the same messages | R3-001 confirmed and fixed; everything else holds |

## Remediation

| ID | Fix | Test | Status |
|---|---|---|---|
| R3-001 | `OpenDownloadAsync` re-checks current rights | unit + 2 pentest checks | Fixed, verified on CI |
| R3-002 | depth cap 12 plus warning | unit (2 cases) + pentest | Fixed, verified on CI |
| Tooling | 20 round 3 pentest checks, fuzzer, Schemathesis, SBOM, round 3 workflow, ZAP evidence in the report, server-exception diagnostics in the DAST job | CI | Done |

Test-suite problems found and fixed during the run (not product defects): a subject of `None` crashed a check, and a regex-based XSS check flagged inert markup inside `<textarea>` and attribute values; it is now an HTML-parser-based, context-aware check.

## Residual Risk

- CSP is not enforced (RA-009), so an XSS bug elsewhere would not be contained by the browser; the HTML sanitizer and the sandboxed preview are the only barriers.
- R3-P1 (import-to-others), R3-P2 (Host header use) and R3-P3 (quadratic size computation) are open and low.
- RA-005 and RA-006 resource-exhaustion fixes are unverified under load.
- Entra ID with a real tenant, Outlook opening PST/MSG files, the Windows MSI/service paths and passkey ceremonies were not attacked here (they need real counterparts); POP3/SMTP AUTH passkey enforcement is unit-tested only.
- Coverage-guided fuzzing was not possible; black-box fuzzing ran 4 minutes.
- Findings were produced by one auditor with automated tooling; scanners and the check suite only cover what they were written to cover.

## Final Security Assessment

**PASSED** for the scope that was actually tested: no open Critical or High finding; all regression tests, the security gate, the new workflow and the unit tests passed on commit 4f0c101f; authorization and per-user isolation held under direct, revoked, raced and mass-assignment attacks; the SMTP/IMAP/POP3 servers survived every malformed input tried. The residual items above are not verified and should be read as open risk, not as passed.
