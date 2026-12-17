#!/usr/bin/env python3
"""Builds docs/security/SECURITY-REAUDIT.{md,html,json} from the data below (single source of truth for the re-audit report).

Usage: python3 tools/security/build_reaudit_report.py docs/security
The data records what was observed on the CI run named in RUN; nothing here is generated from guesses about scanner output.
"""
import html
import json
import os
import sys

RUN = {
    "audited_commit": "cd9d90f6df4e5deb04d89ba9f614298a233fe46c (master, 'Export: platform-independent safe archive entry names (SA-012)')",
    "audit_branch": "claude/project-thread-pp7aka (adds tests/report only; application code is unchanged)",
    "date": "2026-12-16",
    "workflow": "security (GitHub Actions, ubuntu-latest, synthetic data, read-only GITHUB_TOKEN)",
    "baseline_run": "49917076992 (master cd9d90f6: all jobs green, 145/145 checks - before the re-audit checks were added)",
    "final_run": "see RESULTS below; every number was read from the job logs of the report job",
}

STATUS = "FAIL"  # status of the audited commit cd9d90f6; see FIXED_NOTE for the state of the fix branch
FIXED_NOTE = "2026-12-17: RA-001..RA-006 are fixed on branch claude/project-thread-pp7aka; the security workflow is green there (165/165). RA-007 was accepted by the owner (5 min lock); RA-008 (passkey part) is fixed with OAuth2/XOAUTH2 API tokens for mail clients; RA-009 remains open."
STATUS_REASON = ("Three Medium vulnerabilities in the per-user visibility of envelope-only (BCC) recipients were confirmed dynamically on a running instance, "
                 "and one Low SMTP framing weakness (SMTP smuggling). Nothing Critical or High was found.")

STATUS_REASON += " " + FIXED_NOTE

TOOLS = [
    ("CodeQL (csharp, javascript-typescript), security-extended", "SAST", "13 results, all reviewed (see Potential findings / false positives)"),
    ("Semgrep 1.189.0 (p/security-audit, p/csharp, p/typescript)", "SAST", "12 results, 0 scanner errors"),
    ("OSV-Scanner 2.7.1", "SCA", "3 advisories, all in vendored WiX test data under third_party/ (not shipped)"),
    ("npm audit (ClientApp and root)", "SCA", "0 vulnerable packages"),
    ("dotnet list package --vulnerable --include-transitive", "SCA", "0 vulnerable packages"),
    ("Gitleaks 8.30.1 (full history)", "Secrets", "0 findings"),
    ("Trivy config scan (Dockerfiles)", "Container", "3 misconfigurations (HEALTHCHECK; dev container root, triaged). The image itself is NOT scanned for OS package CVEs"),
    ("OWASP ZAP baseline (passive) and API scan (active, authenticated as a plain user with an API token)", "DAST", "10 + 12 alerts, none High"),
    ("tools/security/pentest.py (black box, local instance)", "API/SMTP/IMAP/POP3/export tests",
     "145 checks of the first audit + 20 added by this re-audit"),
    ("Manual secure code review (auth, ACL, API, export, mail rules, IMAP/POP3, SMTP server, SSO, uploads)", "Review", "see Scope"),
]

FINDINGS = [
    {
        "id": "RA-001", "severity": "MEDIUM", "classification": "Confirmed (dynamic test BCC-RULE-DRAFT failed on CI); FIXED 2026-12-17, regression run green)",
        "title": "Mail-rule draft discloses envelope-only (BCC) recipients to users who may not see them",
        "location": "Huherko.FakeSmtp/Server/MailRules/UserMailRuleService.cs DraftFromMessageAsync (+ MailRuleFacts.From in MailRuleModel.cs); route GET /api/mail/rules/from-message/{id}",
        "cwe": "CWE-200", "cvss": "4.3 (AV:N/AC:L/PR:L/UI:N/S:U/C:L/I:N/A:N)",
        "description": ("The ACL design (ADR-037) hides recipients that appear only in the SMTP envelope (BCC, delivered to other people) from a user without the "
                        "'view all recipients' permission; list, view, search and export apply RecipientVisibility. The mail-rule service does not: MailRuleFacts.From() builds "
                        "the recipient list from Message.To, which is the full envelope RCPT list (MessageConverter: toAddress = string.Join(\", \", message.Recipients)), and "
                        "DraftFromMessageAsync returns it verbatim as MailRuleDraft.Recipients."),
        "conditions": "Signed-in ordinary user (PR:L) who can see a message that has at least one envelope-only recipient. No special permission needed.",
        "impact": "A user learns the hidden BCC addresses of any message in their own scope, defeating the visibility rule the product advertises.",
        "evidence": "CI pentest check BCC-RULE-DRAFT: HTTP 200, draft recipients: [\"alice@test.local\", \"hidden-bcc-...@elsewhere.example\"] while the same user's message view (BCC-VIEW) correctly hid the address.",
        "recommendation": "Build MailRuleFacts for user-facing output from header recipients plus the user's own addresses only (apply RecipientVisibility.Filter with the principal); keep the unfiltered envelope only for server-side matching if that is intended.",
    },
    {
        "id": "RA-002", "severity": "MEDIUM", "classification": "Confirmed (dynamic test BCC-RULE-ORACLE failed on CI); FIXED 2026-12-17, regression run green)",
        "title": "Mail-rule test/run is an oracle for envelope-only recipients (character-by-character extraction possible)",
        "location": "UserMailRuleService.TestAsync / RunAsync / LoadCandidatesAsync and MailRuleMatcher.Matches (field Recipient); route POST /api/mail/rules/test",
        "cwe": "CWE-203 (observable discrepancy), CWE-200", "cvss": "4.3 (AV:N/AC:L/PR:L/UI:N/S:U/C:L/I:N/A:N)",
        "description": ("The Recipient condition is evaluated against the unfiltered envelope list. A user can post a dry-run rule with operator equals/startsWith/endsWith/contains and read "
                        "matched/samples for their own messages. With startsWith the hidden address can be recovered one character at a time; there is no rate limit on the endpoint. "
                        "Saved rules also act on hidden recipients (move, copy, mark read) for new mail."),
        "conditions": "As RA-001.",
        "impact": "Full recovery of hidden BCC addresses without needing RA-001.",
        "evidence": "CI pentest check BCC-RULE-ORACLE: HTTP 200, matched=1 for a rule 'recipient equals <hidden address>' run by a user who cannot see that address.",
        "recommendation": "Evaluate the Recipient field only against recipients the principal may see (RecipientVisibility.IsVisible), in test, run and ApplyToNewMessage alike.",
    },
    {
        "id": "RA-003", "severity": "MEDIUM", "classification": "Confirmed (dynamic test BCC-IMAP-SEARCH failed on CI); FIXED 2026-12-17, regression run green)",
        "title": "IMAP SEARCH TO matches envelope-only recipients (oracle) for users without the visibility permission",
        "location": "Huherko.FakeSmtp/Server/Imap/ImapSearchTranslator.cs HandleTo (Contains(m => m.To, ...))",
        "cwe": "CWE-203, CWE-200", "cvss": "4.3 (AV:N/AC:L/PR:L/UI:N/S:U/C:L/I:N/A:N)",
        "description": ("The web search path uses RecipientVisibility.VisibleRecipientContains for non-privileged principals (the pentest control BCC-SEARCH passes), but the IMAP translator "
                        "does a SQL LIKE on Message.To, which contains the envelope recipients including BCC. Substring search allows binary/character extraction."),
        "conditions": "Valid IMAP login of an ordinary user; IMAP listener enabled.",
        "impact": "Same as RA-002 through a second protocol.",
        "evidence": "CI pentest check BCC-IMAP-SEARCH: SEARCH TO \"hidden-bcc-...@elsewhere.example\" returned a hit for user alicex (control search for the visible address also hit).",
        "recommendation": "Translate TO through the same visibility predicate as the panel search (or search the header-recipient column for principals without CanViewAllRecipients).",
    },
    {
        "id": "RA-004", "severity": "LOW", "classification": "Confirmed (dynamic test SMTP-SMUGGLING failed on CI); FIXED 2026-12-17, regression run green)",
        "title": "SMTP smuggling: a bare LF followed by '.' CR LF ends DATA",
        "location": "smtpserver/Rnwood.SmtpServer/SmtpStreamReader.cs ReadLineBytesAsync (a lone LF terminates a line) + Verbs/DataVerb.cs (line equal to '.' ends the message)",
        "cwe": "CWE-444", "cvss": "3.7 (AV:N/AC:H/PR:N/UI:N/S:U/C:N/I:L/A:N)",
        "description": ("Lines are split on LF alone, so 'text<LF>.<CR><LF>' is treated as the end-of-data marker although RFC 5321 requires <CR><LF>.<CR><LF>. Everything after it is parsed as new SMTP commands. "
                        "A strict upstream MTA/filter that forwards such a message sees one message; this server sees two."),
        "conditions": "Anonymous SMTP client. Practical impact exists only where a stricter component sits in front of this server or where messages are relayed onward (relay is off by default).",
        "impact": "Envelope/command injection in the framing sense; bypass of upstream per-message checks.",
        "evidence": "CI pentest check SMTP-SMUGGLING: a single DATA transaction containing '\\n.\\r\\nMAIL FROM:...' produced two stored messages (SMUG-xxxx-A and SMUG-xxxx-B).",
        "recommendation": "In DATA, accept only CRLF.CRLF as terminator (treat bare LF/CR inside DATA as data or reject the message), keep HasBareLineFeed as an indicator.",
    },
    {
        "id": "RA-005", "severity": "MEDIUM", "classification": "Potential (code review); FIXED 2026-12-17 with a global in-flight budget, not load-tested",
        "title": "Aggregate memory for in-flight SMTP messages is not bounded (100 connections x 50 MB, buffered in RAM)",
        "location": "smtpserver/Rnwood.SmtpServer/Verbs/DataVerb.cs + MemoryMessageBuilder.cs; Huherko.FakeSmtp/appsettings.json MaxMessageSize 52428800, MaxConnections 100",
        "cwe": "CWE-770", "cvss": "5.3 (AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:L), unverified",
        "description": ("Each DATA transaction is accumulated in memory up to MaxMessageSize (default 50 MB) before it is stored; MimeKit parsing and storage create further copies. "
                        "The per-listener cap of 100 connections therefore allows roughly 5 GB of buffers from anonymous clients. Both caps were introduced by SA-004/SA-010; their product is not limited."),
        "conditions": "SMTP listener reachable by the attacker; no SMTP AUTH required for delivery.",
        "impact": "Process OOM / unresponsive service.",
        "evidence": "Code reading only. The single-message size limit and the connection cap were verified dynamically (SMTP-SIZE-ENFORCED, SMTP-CONN-LIMIT).",
        "recommendation": "Spool DATA to a temporary file beyond a small threshold or add a global in-flight byte budget; document sizing guidance.",
    },
    {
        "id": "RA-006", "severity": "LOW", "classification": "Potential (code review); FIXED 2026-12-17 with a 15 min session cap, not load-tested",
        "title": "No absolute SMTP session lifetime: slow-drip clients can hold the connection cap indefinitely",
        "location": "smtpserver/Rnwood.SmtpServer/TcpClientConnectionChannel.cs ReadLine (30 s per line, no total limit); Verbs/DataVerb.cs",
        "cwe": "CWE-400", "cvss": "3.7, unverified",
        "description": "Every line must arrive within 30 s but a client may send one line every 29 s forever (also inside DATA). 100 such connections exhaust MaxConnections and refuse legitimate senders (421).",
        "conditions": "Anonymous SMTP client.", "impact": "SMTP intake denial of service.",
        "evidence": "Code reading only (needs minutes of wall time to demonstrate).",
        "recommendation": "Add a maximum session duration and a maximum DATA duration; consider per-IP connection limits.",
    },
    {
        "id": "RA-007", "severity": "LOW", "classification": "Confirmed behaviour (BRUTE-FORCE, IMAP/POP3-LOCKOUT pass) - ACCEPTED by the owner 2026-12-17: lock kept for all accounts, shortened from 15 to 5 minutes, no per-IP limit",
        "title": "Unauthenticated account lockout (denial of service against a known login, including administrators)",
        "location": "Server/Identity/AccountService.cs RegisterFailureAsync; shared by web, IMAP, POP3 and SMTP AUTH",
        "cwe": "CWE-645", "cvss": "5.3 by the book (AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:L); rated Low because the lock is temporary (15 min at the audited commit, since changed to 5 min by owner decision; the account counter itself is unchanged, so the trade-off is accepted), audited, and the CLI recovery exists",
        "description": "The failure counter is per account only. Anyone who knows or guesses a login can keep that account (the administrator included) locked by sending bad passwords on any channel; there is no per-source throttling or exemption.",
        "conditions": "Knowledge of a login name.", "impact": "Availability of one account; the locked-out admin cannot sign in to the panel.",
        "evidence": "pentest BRUTE-FORCE / IMAP-LOCKOUT / POP3 lockout checks show the correct password is refused while locked.",
        "recommendation": "Add per-source-IP and global throttling before the account counter, or progressive delay instead of a hard lock; keep audit entries.",
    },
    {
        "id": "RA-008", "severity": "LOW", "classification": "Confirmed by code review; passkey part FIXED 2026-12-17 (password refused on IMAP/POP3/SMTP, OAuth2 XOAUTH2 with API tokens instead; unit tests only, SSO-only switch still not applied to mail protocols)",
        "title": "IMAP, POP3 and SMTP AUTH ignore the 'password sign-in disabled (SSO only)' policy and the passkey requirement",
        "location": "Server/MailAccess/MailAccess.cs MailAuthenticator; Server/SmtpAuth/SmtpPasswordAuthenticator.cs; policy enforced only in Controllers/AccountController.cs Login (IsLocalLoginAllowedAsync, passkey step)",
        "cwe": "CWE-308 / CWE-287", "cvss": "3.1 (AV:N/AC:H/PR:L/UI:N/S:U/C:L/I:N/A:N)",
        "description": "docs/passkeys.md and docs/entra-id.md say these protocols use local passwords only. An administrator who enables SSO-only or mandatory passkeys can still be bypassed with the old password over IMAP/POP3 (read access to the user's mail) and SMTP AUTH.",
        "conditions": "Account has a local password; protocol listener reachable.", "impact": "Weaker second factor / SSO guarantee than an operator may assume.",
        "evidence": "Code reading; the docs state the behaviour.",
        "recommendation": "Offer a setting to disable password login on mail protocols for SSO-only/passkey-enforced accounts (app passwords or API tokens instead).",
    },
    {
        "id": "RA-009", "severity": "MEDIUM", "classification": "Confirmed (carried over from SA-008, status corrected)",
        "title": "Panel Content-Security-Policy is Report-Only by default, so it blocks nothing",
        "location": "Huherko.FakeSmtp/Server/Html/PanelContentSecurityPolicy.cs, appsettings.json ContentSecurityPolicyMode = ReportOnly",
        "cwe": "CWE-693", "cvss": "n/a (defence in depth)",
        "description": "The previous audit lists SA-008 as 'fixed (report-only)'. In that mode the browser enforces nothing, ZAP still reports 'CSP Header Not Set' (F-029/F-039). No exploitable XSS was found, so the severity is kept at the original Medium rather than lowered.",
        "conditions": "A future XSS bug.", "impact": "Missing second layer against XSS.",
        "evidence": "ZAP baseline alerts F-029/F-039; header name in code.",
        "recommendation": "Switch the default to Enforce once the log is clean (the mode switch already exists).",
    },
    {
        "id": "RA-010", "severity": "INFORMATIONAL", "classification": "Observation",
        "title": "Process weaknesses in the security tooling itself",
        "location": "tools/security/triage.json, tools/security/report.py, tools/security/pentest.py, .github/workflows/security.yml",
        "cwe": "n/a", "cvss": "n/a",
        "description": ("(1) The triage rule that hides Semgrep/CodeQL 'missing-or-broken-authorization' matches covers every file under Controllers/, so a future unauthenticated controller would be hidden from the report; the real guard is the endpoint-map architecture test. "
                        "(2) The first audit's ERR-DISCLOSURE probe requested an unknown URL anonymously and always stopped at 401, so SA-001/SA-003 error handling was never exercised dynamically; ERR-DISCLOSURE-AUTH was added. "
                        "(3) The gate fails only on Critical/High: master was 'PASSED' with two open Medium ZAP alerts. "
                        "(4) The scanner table printed 'PASSED' for the pentest row with failing checks in an earlier run; failures are still counted in the severity table and fail the gate when High. "
                        "(5) Trivy scans Dockerfiles only; no image or OS-package CVE scan exists. "
                        "(6) A transient npm ECONNRESET in the DAST job (run 49918789836) correctly turned the report job red (job result 'failure' => INCOMPLETE), i.e. the gate does not accept a skipped scanner."),
        "conditions": "n/a", "impact": "False sense of coverage.", "evidence": "CI logs of the runs named in this report.",
        "recommendation": "Narrow the triage rule to the three controllers that are intentionally anonymous; add Trivy image/fs scanning; treat open Medium findings older than a release as a warning.",
    },
    {
        "id": "RA-011", "severity": "INFORMATIONAL", "classification": "Observation",
        "title": "Other low-value observations",
        "location": "various", "cwe": "n/a", "cvss": "n/a",
        "description": ("COOP/COEP/CORP headers missing (ZAP F-030..F-032, F-041..F-043). The XSRF-TOKEN cookie is intentionally readable by script (ZAP F-040 'Cookie No HttpOnly'). "
                        "The auth cookie uses Secure=SameAsRequest, so with HTTPS enabled but no redirect it would also be set over HTTP (SameSite=Strict, HSTS sent on HTTPS). "
                        "DELETE /api/messages/* and single/bulk delete with the delete permission remove the physical message, which other users with overlapping ACL scope also lose (by owner decision, documented in ADR-058). "
                        "CodeQL open-redirect hits (Startup.cs:579/586) build the target from the configured BasePath only; EntraAuthController:140 redirects to the Microsoft authorization URL built from the validated tenant GUID - false positives."),
        "conditions": "n/a", "impact": "Hardening only.", "evidence": "Code reading, ZAP and CodeQL output.", "recommendation": "Optional hardening.",
    },
]

# verification of the first audit (SA-001..012): independent retest
PREVIOUS = [
    ("SA-001", "Developer exception page in every environment", "VERIFIED FIXED", "Startup.cs registers UseDeveloperExceptionPage only when env.IsDevelopment() and a generic error writer otherwise; dynamic: ERR-DISCLOSURE-AUTH (8 error probes as a signed-in user: no stack trace, path or 5xx) PASS."),
    ("SA-002", "Anti-clickjacking / referrer headers", "VERIFIED FIXED", "HDR-FRAME (X-Frame-Options SAMEORIGIN), HDR-REFERRER (no-referrer), HDR-NOSNIFF pass."),
    ("SA-003", "Missing-file exception text in response", "VERIFIED FIXED", "ERR-DISCLOSURE-AUTH requested a non-existent part and an unknown message as a signed-in user: no internals leaked."),
    ("SA-004", "No cap on connections/recipients", "FIXED, residual risk RA-005/RA-006", "SMTP-CONN-LIMIT (15 of 115 refused) and SMTP-RCPT-LIMIT (100 accepted, refused after) pass; aggregate memory and slow-drip remain open."),
    ("SA-005", "HSTS not sent", "FIXED (code reviewed, not dynamically retested)", "BaselineResponsePolicy.ApplyHsts sends it only on HTTPS requests; the CI instance runs over HTTP so the header cannot be observed there."),
    ("SA-006", "css-what advisories", "VERIFIED FIXED", "npm audit (ClientApp and root): 0 vulnerable packages; OSV findings are only vendored WiX test data."),
    ("SA-007", "Attachment file name in Content-Disposition", "VERIFIED FIXED", "ATTACH-DISPOSITION: 'attachment; filename=passwd' for '../../etc/passwd'; nosniff present; sandbox CSP on HTML parts."),
    ("SA-008", "No CSP on the panel", "PARTIAL: header exists but Report-Only by default", "See RA-009."),
    ("SA-009", "Linux container runs as root", "VERIFIED FIXED", "container job: uid != 0, banner, data directory writable (job green in every run)."),
    ("SA-010", "Declared SIZE above limit accepted", "VERIFIED FIXED", "SMTP-SIZE-DECLARED and SMTP-SIZE-ENFORCED pass."),
    ("SA-011", "POP3 unbounded line/idle/conn cap; IMAP conn cap", "VERIFIED FIXED (idle timeout not dynamically tested)", "POP3 20 KB line refused and connection closed; IMAP/POP3 130 connections: 30 refused; lockout works on both."),
    ("SA-012", "Export archive entry names", "VERIFIED FIXED", "EML, MSG, PST, PDF and XLSX export checks: names_ok=True, no foreign content."),
]

NOT_TESTED = [
    "Real Microsoft Entra tenant (sign-in flow reviewed in code: PKCE, state, nonce, issuer, audience, tid and signature validation look correct, but no live test).",
    "Windows service, MSI installer and desktop/TUI front ends; HTTPS panel with a real certificate (HSTS/Secure cookie behaviour over TLS).",
    "Structured fuzzing of the SMTP/MIME parser, the PST/PDF writers, MSG/EML import (MsgReader, MimeKit) and the ACL/relay expression parsers: only targeted malformed inputs were sent. A coverage-guided fuzz run is still outstanding.",
    "Memory exhaustion (RA-005) and slow-drip connection holding (RA-006) were not run on the shared runner.",
    "Authenticated ZAP scan covers the OpenAPI operations as a plain user only; admin-only operations were exercised by the pentest checks, not by ZAP.",
    "Container image OS-package vulnerabilities (no image scan exists).",
    "SignalR hub (cross-site WebSocket) was checked only for anonymous negotiate refusal.",
    "Concurrency/race conditions (double-spend of tokens, parallel lockout counters) beyond the atomic SQL update that was read in code.",
    "HTML sanitiser coverage is 18 evasion vectors plus the first audit's XSS checks; the sanitiser is an allowlist behind a sandboxed iframe with CSP, but it is custom code on HtmlAgilityPack and deserves a differential test against a browser.",
]

RECOMMENDATIONS = [
    "Fix RA-001..RA-003 together: one shared 'visible recipients' abstraction used by the panel, export, mail rules and IMAP/POP3 search; add the new pentest checks to the regression set (they already are in tools/security/pentest.py).",
    "Fix RA-004 (strict CRLF.CRLF terminator) in the vendored SMTP server and add a unit test next to ParameterProcessorMapTests.",
    "Bound SMTP resources globally (RA-005, RA-006) before exposing the listener beyond a trusted network.",
    "Switch ContentSecurityPolicyMode to Enforce by default after one release of clean reports (RA-009).",
    "Narrow triage.json and add image scanning (RA-010).",
    "Run this workflow before every release; the gate now also fails on the new checks.",
]

RESULTS = {
    "unit_of_measure": "CI job logs of workflow 'security'",
    "pentest_before": "145/145 passed (master cd9d90f6)",
    "pentest_after": "165 checks: 161 passed, 4 failed (exactly RA-001, RA-002, RA-003, RA-004), 0 errors (run 49923675858)",
    "sanitiser_note": ("The sanitiser check initially flagged vectors 0 and 14. Reading the output showed vector 0 produced <p title=\"</noscript><img src=x onerror=alert(1)>\"> (the payload is inside a quoted attribute value, inert) "
                       "and vector 14 only carries text inside textarea/title. The check was a false positive (it did not decode the JSON string and did not ignore attribute values and RCDATA text) and was corrected; "
                       "no sanitiser bypass was found among the 18 vectors."),
    "other_new_checks_passed": ["XSS-SANITIZER-VECTORS", "BCC-VIEW", "BCC-SEARCH", "IDOR-RULES", "IDOR-FOLDERS", "TOKEN-SCOPE", "TOKEN-IDOR", "TOKEN-REVOKE", "SETUP-CLOSED",
                                 "SETUP-POST-CLOSED", "SWAGGER-ANON", "HOST-HEADER", "RELAY-DEFAULT-OFF", "SMTP-OPEN-RELAY-PROBE", "ERR-DISCLOSURE-AUTH"],
}


def to_markdown():
    out = []
    w = out.append
    w("# SECURITY-REAUDIT: independent security re-audit of Huherko FakeSMTP\n")
    w(f"**Final status: {STATUS}**  \nDate: {RUN['date']}  \nAudited code: {RUN['audited_commit']}  \nTests/report added on: {RUN['audit_branch']}\n")
    w("PASS would not mean a guarantee of no vulnerabilities; FAIL means at least one unacceptable vulnerability was found; INCOMPLETE would mean verification could not be completed.\n")
    w("## 1. Executive summary\n")
    w(STATUS_REASON + " Everything the first audit (SA-001..SA-012) reported as fixed was re-tested and holds, except that SA-008 (CSP) is only a Report-Only header, which is the same exposure ZAP still flags. "
      "The workflow really executed every scanner; a deliberately observed infrastructure failure (npm ECONNRESET) turned the report job red instead of being skipped silently.\n")
    w("| Severity | Count | IDs |\n|---|---|---|")
    for sev in ("CRITICAL", "HIGH", "MEDIUM", "LOW", "INFORMATIONAL"):
        ids = [f["id"] for f in FINDINGS if f["severity"] == sev]
        w(f"| {sev} | {len(ids)} | {', '.join(ids) or '-'} |")
    w("\n## 2. Scope\n")
    w("Whole repository at the audited commit: backend (ASP.NET Core controllers, identity, ACL, export, mail rules, branding, TLS, Entra), the vendored SMTP server, the IMAP/POP3 servers, the Vue client and wiki, Dockerfiles, GitHub Actions. "
      "Previous reports and the project's own security notes were read only after forming independent observations and were not trusted. "
      "No application code was modified; only tools/security/pentest.py was extended and this report added.\n")
    w("## 3. Version and commit\n")
    w(f"- {RUN['audited_commit']}\n- Baseline run: {RUN['baseline_run']}\n- Workflow: {RUN['workflow']}\n")
    w("## 4. Tools\n\n| Tool | Kind | Result |\n|---|---|---|")
    for t in TOOLS:
        w(f"| {t[0]} | {t[1]} | {t[2]} |")
    w("\n## 5. Scan results\n")
    w("All scanners ran (verified per job: no skipped steps except the C# build step in the JavaScript CodeQL matrix leg, which is by design). "
      "Semgrep/CodeQL potential findings were reviewed: log forging (F-001/002, Low), NTLM DES in dead vendored code (triaged), open-redirect and 'user-controlled-bypass' hits are false positives (see RA-011). No secret was found by Gitleaks.\n")
    w("## 6. Penetration test results\n")
    w(f"- Before: {RESULTS['pentest_before']}\n- After adding the re-audit checks: {RESULTS['pentest_after']}\n- {RESULTS['sanitiser_note']}\n"
      f"- New checks that passed: {', '.join(RESULTS['other_new_checks_passed'])}\n")
    w("## 7. Confirmed vulnerabilities and 8. Potential vulnerabilities\n")
    for f in FINDINGS:
        w(f"### {f['id']} [{f['severity']}] {f['title']}\n")
        w(f"- **Classification:** {f['classification']}\n- **Location:** `{f['location']}`\n- **CWE:** {f['cwe']}  **CVSS:** {f['cvss']}\n- **Description:** {f['description']}\n"
          f"- **Conditions:** {f['conditions']}\n- **Impact:** {f['impact']}\n- **Evidence / test result:** {f['evidence']}\n- **Recommendation:** {f['recommendation']}\n")
    w("## 9. Verification of the previous audit\n\n| ID | Title | Verdict | Evidence |\n|---|---|---|---|")
    for p in PREVIOUS:
        w(f"| {p[0]} | {p[1]} | {p[2]} | {p[3]} |")
    w("\n## 10. Not tested\n")
    for n in NOT_TESTED:
        w(f"- {n}")
    w("\n## 11. Recommendations\n")
    for r in RECOMMENDATIONS:
        w(f"- {r}")
    w(f"\n## 12. Final status: {STATUS}\n\n{STATUS_REASON}\n")
    return "\n".join(out)


def to_html(md_data):
    sev_color = {"CRITICAL": "#7f1d1d", "HIGH": "#b91c1c", "MEDIUM": "#b45309", "LOW": "#1d4ed8", "INFORMATIONAL": "#4b5563"}
    e = html.escape
    parts = ["<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>SECURITY-REAUDIT</title>"
             "<style>body{font:15px/1.5 system-ui,sans-serif;max-width:1000px;margin:2rem auto;padding:0 1rem;color:#1f2937}table{border-collapse:collapse;width:100%;margin:.5rem 0}"
             "td,th{border:1px solid #d1d5db;padding:.35rem .5rem;text-align:left;vertical-align:top}th{background:#f3f4f6}.sev{color:#fff;padding:.1rem .5rem;border-radius:4px;font-size:12px}"
             "code{background:#f3f4f6;padding:0 .2rem}.fail{color:#b91c1c;font-weight:700}</style></head><body>"]
    parts.append("<h1>SECURITY-REAUDIT: independent security re-audit of Huherko FakeSMTP</h1>")
    parts.append(f"<p><strong>Final status: <span class=\"fail\">{STATUS}</span></strong><br>Date: {e(RUN['date'])}<br>Audited code: {e(RUN['audited_commit'])}<br>Tests/report on: {e(RUN['audit_branch'])}</p>")
    parts.append("<p>PASS would not mean a guarantee of no vulnerabilities; FAIL means at least one unacceptable vulnerability was found; INCOMPLETE means verification could not be completed.</p>")
    parts.append(f"<h2>1. Executive summary</h2><p>{e(STATUS_REASON)}</p><table><tr><th>Severity</th><th>Count</th><th>IDs</th></tr>")
    for sev in ("CRITICAL", "HIGH", "MEDIUM", "LOW", "INFORMATIONAL"):
        ids = [f["id"] for f in md_data["findings"] if f["severity"] == sev]
        parts.append(f"<tr><td><span class=\"sev\" style=\"background:{sev_color[sev]}\">{sev}</span></td><td>{len(ids)}</td><td>{e(', '.join(ids) or '-')}</td></tr>")
    parts.append("</table><h2>4-5. Tools and scan results</h2><table><tr><th>Tool</th><th>Kind</th><th>Result</th></tr>")
    for t in TOOLS:
        parts.append(f"<tr><td>{e(t[0])}</td><td>{e(t[1])}</td><td>{e(t[2])}</td></tr>")
    parts.append(f"</table><h2>6. Penetration tests</h2><p>Before: {e(RESULTS['pentest_before'])}<br>After: {e(RESULTS['pentest_after'])}</p><p>{e(RESULTS['sanitiser_note'])}</p>")
    parts.append("<h2>7-8. Findings</h2>")
    for f in md_data["findings"]:
        parts.append(f"<h3 id=\"{f['id']}\">{f['id']} <span class=\"sev\" style=\"background:{sev_color[f['severity']]}\">{f['severity']}</span> {e(f['title'])}</h3><table>"
                     f"<tr><th>Classification</th><td>{e(f['classification'])}</td></tr><tr><th>Location</th><td><code>{e(f['location'])}</code></td></tr>"
                     f"<tr><th>CWE / CVSS</th><td>{e(f['cwe'])} / {e(f['cvss'])}</td></tr><tr><th>Description</th><td>{e(f['description'])}</td></tr>"
                     f"<tr><th>Conditions</th><td>{e(f['conditions'])}</td></tr><tr><th>Impact</th><td>{e(f['impact'])}</td></tr>"
                     f"<tr><th>Evidence</th><td>{e(f['evidence'])}</td></tr><tr><th>Recommendation</th><td>{e(f['recommendation'])}</td></tr></table>")
    parts.append("<h2>9. Previous audit verification</h2><table><tr><th>ID</th><th>Title</th><th>Verdict</th><th>Evidence</th></tr>")
    for p in PREVIOUS:
        parts.append("<tr>" + "".join(f"<td>{e(x)}</td>" for x in p) + "</tr>")
    parts.append("</table><h2>10. Not tested</h2><ul>" + "".join(f"<li>{e(n)}</li>" for n in NOT_TESTED) + "</ul>")
    parts.append("<h2>11. Recommendations</h2><ul>" + "".join(f"<li>{e(r)}</li>" for r in RECOMMENDATIONS) + "</ul>")
    parts.append(f"<h2>12. Final status: <span class=\"fail\">{STATUS}</span></h2><p>{e(STATUS_REASON)}</p></body></html>")
    return "".join(parts)


def main():
    out_dir = sys.argv[1] if len(sys.argv) > 1 else "docs/security"
    os.makedirs(out_dir, exist_ok=True)
    data = {"title": "Huherko FakeSMTP independent security re-audit", "status": STATUS, "status_reason": STATUS_REASON, "run": RUN, "tools": [
        {"tool": t[0], "kind": t[1], "result": t[2]} for t in TOOLS], "results": RESULTS, "findings": FINDINGS,
        "previous_audit": [{"id": p[0], "title": p[1], "verdict": p[2], "evidence": p[3]} for p in PREVIOUS], "not_tested": NOT_TESTED, "recommendations": RECOMMENDATIONS}
    with open(os.path.join(out_dir, "SECURITY-REAUDIT.json"), "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2, ensure_ascii=False)
    with open(os.path.join(out_dir, "SECURITY-REAUDIT.md"), "w", encoding="utf-8") as f:
        f.write(to_markdown())
    with open(os.path.join(out_dir, "SECURITY-REAUDIT.html"), "w", encoding="utf-8") as f:
        f.write(to_html(data))
    print("written to", out_dir)


if __name__ == "__main__":
    main()
