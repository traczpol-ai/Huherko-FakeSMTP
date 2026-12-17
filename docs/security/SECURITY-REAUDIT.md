# SECURITY-REAUDIT: independent security re-audit of Huherko FakeSMTP

**Final status: FAIL**  
Date: 2026-12-16  
Audited code: cd9d90f6df4e5deb04d89ba9f614298a233fe46c (master, 'Export: platform-independent safe archive entry names (SA-012)')  
Tests/report added on: claude/project-thread-pp7aka (adds tests/report only; application code is unchanged)

PASS would not mean a guarantee of no vulnerabilities; FAIL means at least one unacceptable vulnerability was found; INCOMPLETE would mean verification could not be completed.

## 1. Executive summary

Three Medium vulnerabilities in the per-user visibility of envelope-only (BCC) recipients were confirmed dynamically on a running instance, and one Low SMTP framing weakness (SMTP smuggling). Nothing Critical or High was found. 2026-12-17: RA-001..RA-006 are fixed on branch claude/project-thread-pp7aka; the security workflow is green there (165/165). RA-007 was accepted by the owner (5 min lock); RA-008 (passkey part) is fixed with OAuth2/XOAUTH2 API tokens for mail clients; RA-009 remains open. Everything the first audit (SA-001..SA-012) reported as fixed was re-tested and holds, except that SA-008 (CSP) is only a Report-Only header, which is the same exposure ZAP still flags. The workflow really executed every scanner; a deliberately observed infrastructure failure (npm ECONNRESET) turned the report job red instead of being skipped silently.

| Severity | Count | IDs |
|---|---|---|
| CRITICAL | 0 | - |
| HIGH | 0 | - |
| MEDIUM | 5 | RA-001, RA-002, RA-003, RA-005, RA-009 |
| LOW | 4 | RA-004, RA-006, RA-007, RA-008 |
| INFORMATIONAL | 2 | RA-010, RA-011 |

## 2. Scope

Whole repository at the audited commit: backend (ASP.NET Core controllers, identity, ACL, export, mail rules, branding, TLS, Entra), the vendored SMTP server, the IMAP/POP3 servers, the Vue client and wiki, Dockerfiles, GitHub Actions. Previous reports and the project's own security notes were read only after forming independent observations and were not trusted. No application code was modified; only tools/security/pentest.py was extended and this report added.

## 3. Version and commit

- cd9d90f6df4e5deb04d89ba9f614298a233fe46c (master, 'Export: platform-independent safe archive entry names (SA-012)')
- Baseline run: 49917076992 (master cd9d90f6: all jobs green, 145/145 checks - before the re-audit checks were added)
- Workflow: security (GitHub Actions, ubuntu-latest, synthetic data, read-only GITHUB_TOKEN)

## 4. Tools

| Tool | Kind | Result |
|---|---|---|
| CodeQL (csharp, javascript-typescript), security-extended | SAST | 13 results, all reviewed (see Potential findings / false positives) |
| Semgrep 1.189.0 (p/security-audit, p/csharp, p/typescript) | SAST | 12 results, 0 scanner errors |
| OSV-Scanner 2.7.1 | SCA | 3 advisories, all in vendored WiX test data under third_party/ (not shipped) |
| npm audit (ClientApp and root) | SCA | 0 vulnerable packages |
| dotnet list package --vulnerable --include-transitive | SCA | 0 vulnerable packages |
| Gitleaks 8.30.1 (full history) | Secrets | 0 findings |
| Trivy config scan (Dockerfiles) | Container | 3 misconfigurations (HEALTHCHECK; dev container root, triaged). The image itself is NOT scanned for OS package CVEs |
| OWASP ZAP baseline (passive) and API scan (active, authenticated as a plain user with an API token) | DAST | 10 + 12 alerts, none High |
| tools/security/pentest.py (black box, local instance) | API/SMTP/IMAP/POP3/export tests | 145 checks of the first audit + 20 added by this re-audit |
| Manual secure code review (auth, ACL, API, export, mail rules, IMAP/POP3, SMTP server, SSO, uploads) | Review | see Scope |

## 5. Scan results

All scanners ran (verified per job: no skipped steps except the C# build step in the JavaScript CodeQL matrix leg, which is by design). Semgrep/CodeQL potential findings were reviewed: log forging (F-001/002, Low), NTLM DES in dead vendored code (triaged), open-redirect and 'user-controlled-bypass' hits are false positives (see RA-011). No secret was found by Gitleaks.

## 6. Penetration test results

- Before: 145/145 passed (master cd9d90f6)
- After adding the re-audit checks: 165 checks: 161 passed, 4 failed (exactly RA-001, RA-002, RA-003, RA-004), 0 errors (run 49923675858)
- The sanitiser check initially flagged vectors 0 and 14. Reading the output showed vector 0 produced <p title="</noscript><img src=x onerror=alert(1)>"> (the payload is inside a quoted attribute value, inert) and vector 14 only carries text inside textarea/title. The check was a false positive (it did not decode the JSON string and did not ignore attribute values and RCDATA text) and was corrected; no sanitiser bypass was found among the 18 vectors.
- New checks that passed: XSS-SANITIZER-VECTORS, BCC-VIEW, BCC-SEARCH, IDOR-RULES, IDOR-FOLDERS, TOKEN-SCOPE, TOKEN-IDOR, TOKEN-REVOKE, SETUP-CLOSED, SETUP-POST-CLOSED, SWAGGER-ANON, HOST-HEADER, RELAY-DEFAULT-OFF, SMTP-OPEN-RELAY-PROBE, ERR-DISCLOSURE-AUTH

## 7. Confirmed vulnerabilities and 8. Potential vulnerabilities

### RA-001 [MEDIUM] Mail-rule draft discloses envelope-only (BCC) recipients to users who may not see them

- **Classification:** Confirmed (dynamic test BCC-RULE-DRAFT failed on CI); FIXED 2026-12-17, regression run green)
- **Location:** `Huherko.FakeSmtp/Server/MailRules/UserMailRuleService.cs DraftFromMessageAsync (+ MailRuleFacts.From in MailRuleModel.cs); route GET /api/mail/rules/from-message/{id}`
- **CWE:** CWE-200  **CVSS:** 4.3 (AV:N/AC:L/PR:L/UI:N/S:U/C:L/I:N/A:N)
- **Description:** The ACL design (ADR-037) hides recipients that appear only in the SMTP envelope (BCC, delivered to other people) from a user without the 'view all recipients' permission; list, view, search and export apply RecipientVisibility. The mail-rule service does not: MailRuleFacts.From() builds the recipient list from Message.To, which is the full envelope RCPT list (MessageConverter: toAddress = string.Join(", ", message.Recipients)), and DraftFromMessageAsync returns it verbatim as MailRuleDraft.Recipients.
- **Conditions:** Signed-in ordinary user (PR:L) who can see a message that has at least one envelope-only recipient. No special permission needed.
- **Impact:** A user learns the hidden BCC addresses of any message in their own scope, defeating the visibility rule the product advertises.
- **Evidence / test result:** CI pentest check BCC-RULE-DRAFT: HTTP 200, draft recipients: ["alice@test.local", "hidden-bcc-...@elsewhere.example"] while the same user's message view (BCC-VIEW) correctly hid the address.
- **Recommendation:** Build MailRuleFacts for user-facing output from header recipients plus the user's own addresses only (apply RecipientVisibility.Filter with the principal); keep the unfiltered envelope only for server-side matching if that is intended.

### RA-002 [MEDIUM] Mail-rule test/run is an oracle for envelope-only recipients (character-by-character extraction possible)

- **Classification:** Confirmed (dynamic test BCC-RULE-ORACLE failed on CI); FIXED 2026-12-17, regression run green)
- **Location:** `UserMailRuleService.TestAsync / RunAsync / LoadCandidatesAsync and MailRuleMatcher.Matches (field Recipient); route POST /api/mail/rules/test`
- **CWE:** CWE-203 (observable discrepancy), CWE-200  **CVSS:** 4.3 (AV:N/AC:L/PR:L/UI:N/S:U/C:L/I:N/A:N)
- **Description:** The Recipient condition is evaluated against the unfiltered envelope list. A user can post a dry-run rule with operator equals/startsWith/endsWith/contains and read matched/samples for their own messages. With startsWith the hidden address can be recovered one character at a time; there is no rate limit on the endpoint. Saved rules also act on hidden recipients (move, copy, mark read) for new mail.
- **Conditions:** As RA-001.
- **Impact:** Full recovery of hidden BCC addresses without needing RA-001.
- **Evidence / test result:** CI pentest check BCC-RULE-ORACLE: HTTP 200, matched=1 for a rule 'recipient equals <hidden address>' run by a user who cannot see that address.
- **Recommendation:** Evaluate the Recipient field only against recipients the principal may see (RecipientVisibility.IsVisible), in test, run and ApplyToNewMessage alike.

### RA-003 [MEDIUM] IMAP SEARCH TO matches envelope-only recipients (oracle) for users without the visibility permission

- **Classification:** Confirmed (dynamic test BCC-IMAP-SEARCH failed on CI); FIXED 2026-12-17, regression run green)
- **Location:** `Huherko.FakeSmtp/Server/Imap/ImapSearchTranslator.cs HandleTo (Contains(m => m.To, ...))`
- **CWE:** CWE-203, CWE-200  **CVSS:** 4.3 (AV:N/AC:L/PR:L/UI:N/S:U/C:L/I:N/A:N)
- **Description:** The web search path uses RecipientVisibility.VisibleRecipientContains for non-privileged principals (the pentest control BCC-SEARCH passes), but the IMAP translator does a SQL LIKE on Message.To, which contains the envelope recipients including BCC. Substring search allows binary/character extraction.
- **Conditions:** Valid IMAP login of an ordinary user; IMAP listener enabled.
- **Impact:** Same as RA-002 through a second protocol.
- **Evidence / test result:** CI pentest check BCC-IMAP-SEARCH: SEARCH TO "hidden-bcc-...@elsewhere.example" returned a hit for user alicex (control search for the visible address also hit).
- **Recommendation:** Translate TO through the same visibility predicate as the panel search (or search the header-recipient column for principals without CanViewAllRecipients).

### RA-004 [LOW] SMTP smuggling: a bare LF followed by '.' CR LF ends DATA

- **Classification:** Confirmed (dynamic test SMTP-SMUGGLING failed on CI); FIXED 2026-12-17, regression run green)
- **Location:** `smtpserver/Rnwood.SmtpServer/SmtpStreamReader.cs ReadLineBytesAsync (a lone LF terminates a line) + Verbs/DataVerb.cs (line equal to '.' ends the message)`
- **CWE:** CWE-444  **CVSS:** 3.7 (AV:N/AC:H/PR:N/UI:N/S:U/C:N/I:L/A:N)
- **Description:** Lines are split on LF alone, so 'text<LF>.<CR><LF>' is treated as the end-of-data marker although RFC 5321 requires <CR><LF>.<CR><LF>. Everything after it is parsed as new SMTP commands. A strict upstream MTA/filter that forwards such a message sees one message; this server sees two.
- **Conditions:** Anonymous SMTP client. Practical impact exists only where a stricter component sits in front of this server or where messages are relayed onward (relay is off by default).
- **Impact:** Envelope/command injection in the framing sense; bypass of upstream per-message checks.
- **Evidence / test result:** CI pentest check SMTP-SMUGGLING: a single DATA transaction containing '\n.\r\nMAIL FROM:...' produced two stored messages (SMUG-xxxx-A and SMUG-xxxx-B).
- **Recommendation:** In DATA, accept only CRLF.CRLF as terminator (treat bare LF/CR inside DATA as data or reject the message), keep HasBareLineFeed as an indicator.

### RA-005 [MEDIUM] Aggregate memory for in-flight SMTP messages is not bounded (100 connections x 50 MB, buffered in RAM)

- **Classification:** Potential (code review); FIXED 2026-12-17 with a global in-flight budget, not load-tested
- **Location:** `smtpserver/Rnwood.SmtpServer/Verbs/DataVerb.cs + MemoryMessageBuilder.cs; Huherko.FakeSmtp/appsettings.json MaxMessageSize 52428800, MaxConnections 100`
- **CWE:** CWE-770  **CVSS:** 5.3 (AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:L), unverified
- **Description:** Each DATA transaction is accumulated in memory up to MaxMessageSize (default 50 MB) before it is stored; MimeKit parsing and storage create further copies. The per-listener cap of 100 connections therefore allows roughly 5 GB of buffers from anonymous clients. Both caps were introduced by SA-004/SA-010; their product is not limited.
- **Conditions:** SMTP listener reachable by the attacker; no SMTP AUTH required for delivery.
- **Impact:** Process OOM / unresponsive service.
- **Evidence / test result:** Code reading only. The single-message size limit and the connection cap were verified dynamically (SMTP-SIZE-ENFORCED, SMTP-CONN-LIMIT).
- **Recommendation:** Spool DATA to a temporary file beyond a small threshold or add a global in-flight byte budget; document sizing guidance.

### RA-006 [LOW] No absolute SMTP session lifetime: slow-drip clients can hold the connection cap indefinitely

- **Classification:** Potential (code review); FIXED 2026-12-17 with a 15 min session cap, not load-tested
- **Location:** `smtpserver/Rnwood.SmtpServer/TcpClientConnectionChannel.cs ReadLine (30 s per line, no total limit); Verbs/DataVerb.cs`
- **CWE:** CWE-400  **CVSS:** 3.7, unverified
- **Description:** Every line must arrive within 30 s but a client may send one line every 29 s forever (also inside DATA). 100 such connections exhaust MaxConnections and refuse legitimate senders (421).
- **Conditions:** Anonymous SMTP client.
- **Impact:** SMTP intake denial of service.
- **Evidence / test result:** Code reading only (needs minutes of wall time to demonstrate).
- **Recommendation:** Add a maximum session duration and a maximum DATA duration; consider per-IP connection limits.

### RA-007 [LOW] Unauthenticated account lockout (denial of service against a known login, including administrators)

- **Classification:** Confirmed behaviour (BRUTE-FORCE, IMAP/POP3-LOCKOUT pass) - ACCEPTED by the owner 2026-12-17: lock kept for all accounts, shortened from 15 to 5 minutes, no per-IP limit
- **Location:** `Server/Identity/AccountService.cs RegisterFailureAsync; shared by web, IMAP, POP3 and SMTP AUTH`
- **CWE:** CWE-645  **CVSS:** 5.3 by the book (AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:L); rated Low because the lock is temporary (15 min at the audited commit, since changed to 5 min by owner decision; the account counter itself is unchanged, so the trade-off is accepted), audited, and the CLI recovery exists
- **Description:** The failure counter is per account only. Anyone who knows or guesses a login can keep that account (the administrator included) locked by sending bad passwords on any channel; there is no per-source throttling or exemption.
- **Conditions:** Knowledge of a login name.
- **Impact:** Availability of one account; the locked-out admin cannot sign in to the panel.
- **Evidence / test result:** pentest BRUTE-FORCE / IMAP-LOCKOUT / POP3 lockout checks show the correct password is refused while locked.
- **Recommendation:** Add per-source-IP and global throttling before the account counter, or progressive delay instead of a hard lock; keep audit entries.

### RA-008 [LOW] IMAP, POP3 and SMTP AUTH ignore the 'password sign-in disabled (SSO only)' policy and the passkey requirement

- **Classification:** Confirmed by code review; passkey part FIXED 2026-12-17 (password refused on IMAP/POP3/SMTP, OAuth2 XOAUTH2 with API tokens instead; unit tests only, SSO-only switch still not applied to mail protocols)
- **Location:** `Server/MailAccess/MailAccess.cs MailAuthenticator; Server/SmtpAuth/SmtpPasswordAuthenticator.cs; policy enforced only in Controllers/AccountController.cs Login (IsLocalLoginAllowedAsync, passkey step)`
- **CWE:** CWE-308 / CWE-287  **CVSS:** 3.1 (AV:N/AC:H/PR:L/UI:N/S:U/C:L/I:N/A:N)
- **Description:** docs/passkeys.md and docs/entra-id.md say these protocols use local passwords only. An administrator who enables SSO-only or mandatory passkeys can still be bypassed with the old password over IMAP/POP3 (read access to the user's mail) and SMTP AUTH.
- **Conditions:** Account has a local password; protocol listener reachable.
- **Impact:** Weaker second factor / SSO guarantee than an operator may assume.
- **Evidence / test result:** Code reading; the docs state the behaviour.
- **Recommendation:** Offer a setting to disable password login on mail protocols for SSO-only/passkey-enforced accounts (app passwords or API tokens instead).

### RA-009 [MEDIUM] Panel Content-Security-Policy is Report-Only by default, so it blocks nothing

- **Classification:** Confirmed (carried over from SA-008, status corrected)
- **Location:** `Huherko.FakeSmtp/Server/Html/PanelContentSecurityPolicy.cs, appsettings.json ContentSecurityPolicyMode = ReportOnly`
- **CWE:** CWE-693  **CVSS:** n/a (defence in depth)
- **Description:** The previous audit lists SA-008 as 'fixed (report-only)'. In that mode the browser enforces nothing, ZAP still reports 'CSP Header Not Set' (F-029/F-039). No exploitable XSS was found, so the severity is kept at the original Medium rather than lowered.
- **Conditions:** A future XSS bug.
- **Impact:** Missing second layer against XSS.
- **Evidence / test result:** ZAP baseline alerts F-029/F-039; header name in code.
- **Recommendation:** Switch the default to Enforce once the log is clean (the mode switch already exists).

### RA-010 [INFORMATIONAL] Process weaknesses in the security tooling itself

- **Classification:** Observation
- **Location:** `tools/security/triage.json, tools/security/report.py, tools/security/pentest.py, .github/workflows/security.yml`
- **CWE:** n/a  **CVSS:** n/a
- **Description:** (1) The triage rule that hides Semgrep/CodeQL 'missing-or-broken-authorization' matches covers every file under Controllers/, so a future unauthenticated controller would be hidden from the report; the real guard is the endpoint-map architecture test. (2) The first audit's ERR-DISCLOSURE probe requested an unknown URL anonymously and always stopped at 401, so SA-001/SA-003 error handling was never exercised dynamically; ERR-DISCLOSURE-AUTH was added. (3) The gate fails only on Critical/High: master was 'PASSED' with two open Medium ZAP alerts. (4) The scanner table printed 'PASSED' for the pentest row with failing checks in an earlier run; failures are still counted in the severity table and fail the gate when High. (5) Trivy scans Dockerfiles only; no image or OS-package CVE scan exists. (6) A transient npm ECONNRESET in the DAST job (run 49918789836) correctly turned the report job red (job result 'failure' => INCOMPLETE), i.e. the gate does not accept a skipped scanner.
- **Conditions:** n/a
- **Impact:** False sense of coverage.
- **Evidence / test result:** CI logs of the runs named in this report.
- **Recommendation:** Narrow the triage rule to the three controllers that are intentionally anonymous; add Trivy image/fs scanning; treat open Medium findings older than a release as a warning.

### RA-011 [INFORMATIONAL] Other low-value observations

- **Classification:** Observation
- **Location:** `various`
- **CWE:** n/a  **CVSS:** n/a
- **Description:** COOP/COEP/CORP headers missing (ZAP F-030..F-032, F-041..F-043). The XSRF-TOKEN cookie is intentionally readable by script (ZAP F-040 'Cookie No HttpOnly'). The auth cookie uses Secure=SameAsRequest, so with HTTPS enabled but no redirect it would also be set over HTTP (SameSite=Strict, HSTS sent on HTTPS). DELETE /api/messages/* and single/bulk delete with the delete permission remove the physical message, which other users with overlapping ACL scope also lose (by owner decision, documented in ADR-058). CodeQL open-redirect hits (Startup.cs:579/586) build the target from the configured BasePath only; EntraAuthController:140 redirects to the Microsoft authorization URL built from the validated tenant GUID - false positives.
- **Conditions:** n/a
- **Impact:** Hardening only.
- **Evidence / test result:** Code reading, ZAP and CodeQL output.
- **Recommendation:** Optional hardening.

## 9. Verification of the previous audit

| ID | Title | Verdict | Evidence |
|---|---|---|---|
| SA-001 | Developer exception page in every environment | VERIFIED FIXED | Startup.cs registers UseDeveloperExceptionPage only when env.IsDevelopment() and a generic error writer otherwise; dynamic: ERR-DISCLOSURE-AUTH (8 error probes as a signed-in user: no stack trace, path or 5xx) PASS. |
| SA-002 | Anti-clickjacking / referrer headers | VERIFIED FIXED | HDR-FRAME (X-Frame-Options SAMEORIGIN), HDR-REFERRER (no-referrer), HDR-NOSNIFF pass. |
| SA-003 | Missing-file exception text in response | VERIFIED FIXED | ERR-DISCLOSURE-AUTH requested a non-existent part and an unknown message as a signed-in user: no internals leaked. |
| SA-004 | No cap on connections/recipients | FIXED, residual risk RA-005/RA-006 | SMTP-CONN-LIMIT (15 of 115 refused) and SMTP-RCPT-LIMIT (100 accepted, refused after) pass; aggregate memory and slow-drip remain open. |
| SA-005 | HSTS not sent | FIXED (code reviewed, not dynamically retested) | BaselineResponsePolicy.ApplyHsts sends it only on HTTPS requests; the CI instance runs over HTTP so the header cannot be observed there. |
| SA-006 | css-what advisories | VERIFIED FIXED | npm audit (ClientApp and root): 0 vulnerable packages; OSV findings are only vendored WiX test data. |
| SA-007 | Attachment file name in Content-Disposition | VERIFIED FIXED | ATTACH-DISPOSITION: 'attachment; filename=passwd' for '../../etc/passwd'; nosniff present; sandbox CSP on HTML parts. |
| SA-008 | No CSP on the panel | PARTIAL: header exists but Report-Only by default | See RA-009. |
| SA-009 | Linux container runs as root | VERIFIED FIXED | container job: uid != 0, banner, data directory writable (job green in every run). |
| SA-010 | Declared SIZE above limit accepted | VERIFIED FIXED | SMTP-SIZE-DECLARED and SMTP-SIZE-ENFORCED pass. |
| SA-011 | POP3 unbounded line/idle/conn cap; IMAP conn cap | VERIFIED FIXED (idle timeout not dynamically tested) | POP3 20 KB line refused and connection closed; IMAP/POP3 130 connections: 30 refused; lockout works on both. |
| SA-012 | Export archive entry names | VERIFIED FIXED | EML, MSG, PST, PDF and XLSX export checks: names_ok=True, no foreign content. |

## 10. Not tested

- Real Microsoft Entra tenant (sign-in flow reviewed in code: PKCE, state, nonce, issuer, audience, tid and signature validation look correct, but no live test).
- Windows service, MSI installer and desktop/TUI front ends; HTTPS panel with a real certificate (HSTS/Secure cookie behaviour over TLS).
- Structured fuzzing of the SMTP/MIME parser, the PST/PDF writers, MSG/EML import (MsgReader, MimeKit) and the ACL/relay expression parsers: only targeted malformed inputs were sent. A coverage-guided fuzz run is still outstanding.
- Memory exhaustion (RA-005) and slow-drip connection holding (RA-006) were not run on the shared runner.
- Authenticated ZAP scan covers the OpenAPI operations as a plain user only; admin-only operations were exercised by the pentest checks, not by ZAP.
- Container image OS-package vulnerabilities (no image scan exists).
- SignalR hub (cross-site WebSocket) was checked only for anonymous negotiate refusal.
- Concurrency/race conditions (double-spend of tokens, parallel lockout counters) beyond the atomic SQL update that was read in code.
- HTML sanitiser coverage is 18 evasion vectors plus the first audit's XSS checks; the sanitiser is an allowlist behind a sandboxed iframe with CSP, but it is custom code on HtmlAgilityPack and deserves a differential test against a browser.

## 11. Recommendations

- Fix RA-001..RA-003 together: one shared 'visible recipients' abstraction used by the panel, export, mail rules and IMAP/POP3 search; add the new pentest checks to the regression set (they already are in tools/security/pentest.py).
- Fix RA-004 (strict CRLF.CRLF terminator) in the vendored SMTP server and add a unit test next to ParameterProcessorMapTests.
- Bound SMTP resources globally (RA-005, RA-006) before exposing the listener beyond a trusted network.
- Switch ContentSecurityPolicyMode to Enforce by default after one release of clean reports (RA-009).
- Narrow triage.json and add image scanning (RA-010).
- Run this workflow before every release; the gate now also fails on the new checks.

## 12. Final status: FAIL

Three Medium vulnerabilities in the per-user visibility of envelope-only (BCC) recipients were confirmed dynamically on a running instance, and one Low SMTP framing weakness (SMTP smuggling). Nothing Critical or High was found. 2026-12-17: RA-001..RA-006 are fixed on branch claude/project-thread-pp7aka; the security workflow is green there (165/165). RA-007 was accepted by the owner (5 min lock); RA-008 (passkey part) is fixed with OAuth2/XOAUTH2 API tokens for mail clients; RA-009 remains open.
