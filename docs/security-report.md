# Security report (stage 15)

Date: 2026-12-04, with later updates. Branch `feature/multi-user-access-control`, upstream base `efbf4b29`. Scope: the fork's changes
from stages 0-14 (stage 13 skipped by the owner's decision). The report is based on the code, automated tests
and ADR-001...035; it was not an external penetration test.

> **Security audit 2026-12:** a code review plus the automated pipeline described in [security-testing.md](security-testing.md). Findings SA-001...SA-009
> (3 fixed Medium/Low issues, 1 fixed Low, open: SMTP connection caps, no CSP on the panel, container user, HSTS, one npm advisory without upstream fix) are kept in
> `tools/security/audit-findings.json` and shown in every generated `security-report.html`.

## Threat model

| Actor | Attack goal | Main safeguards |
|---|---|---|
| Anonymous on the network | panel, API, SignalR, IMAP/POP3 | sign-in always required, panel on 127.0.0.1, `LocalSubnet` firewall, anonymous IMAP/POP3 off |
| User | other people's messages (IDOR, search, counters, IMAP/POP3, SignalR) | `MessageAccessService` as the first SQL filter in every channel; 404 as for a missing one |
| User | escalation (settings, relay, users, rules, sessions, log) | the `AdminOnly` policy, an architecture test of the endpoint map |
| Mail sender | XSS / tracking through message HTML | server-side sanitization, `iframe sandbox` without scripts, CSP, `nosniff`, attachments served as `attachment` |
| Sender / script | using Huherko FakeSMTP as a relay | relay OFF by default, three layers of blocking; with relay on, only what matches the administrator's rules leaves, no default rules (ADR-048); conditions from headers (`From`, `Received`, EHLO) can be forged, only `SOURCE_IP` is trusted |
| A page in the administrator's browser | CSRF, DNS rebinding on `/setup` | antiforgery, `SameSite=Strict`, `Host` and proxy header checks |
| Local Windows user | replacing the program, reading the database, the bootstrap token | ACLs on the program and data directories, the service's virtual account, a token with an ACL |

## Upstream gaps and their state

| # | Upstream gap (GAP-ANALYSIS / stage 2) | State | Where / test |
|---|---|---|---|
| 1 | Web UI and API without sign-in | ✅ fixed (stage 3c) | ADR-019, `WebAuthorizationTests` |
| 2 | `GET /api/server` returns user and relay passwords | ✅ fixed (stage 4) | `SecurityGaps/ServerApiHidesSecretsTests` |
| 3 | No message ACL in Web/API | ✅ fixed (stage 6) | `MessageAccessControllerTests`, `CrossChannelAclMatrixTests` |
| 4 | SignalR to `Clients.All`, a hub with sending methods | ✅ fixed (stage 6) | `SignalRPerUserMessageEventsTests`, `SignalRAdministrativeEventsTests` |
| 5 | IMAP `FETCH` by ID without checking the mailbox | ✅ fixed (stage 8) | `ImapFetchIgnoresMailboxTests` |
| 6 | POP3 `PASS` accepts any password | ✅ fixed (stage 9) | `Pop3PassAcceptsAnyPasswordTests` |
| 7 | Anyone can change settings, relay, scripts | ✅ fixed (stages 4, 10b) | `WebAuthorizationTests`, `ExternalRelayTests` |
| 8 | Relay works as soon as a server is entered | ✅ fixed (stage 10b) | ADR-028, `Relay/*` |
| 9 | HTML `iframe` without `sandbox`, remote resources through CSS | ✅ fixed (stage 10c) | `HtmlIframeWithoutSandboxTests`, `MessageHtmlSanitizerTests`, `MessageHtmlSecurityTests` |
| 10 | `sortColumn` without checks into Dynamic LINQ | ✅ fixed (stage 7) | ADR-024, `MessageSearchAclTests` |
| 11 | `NumberOfMessagesToKeep=100` silently deletes | ✅ fixed (stage 14) | ADR-034, `RetentionAndDiagnosticsTests` |
| 12 | `--nousersettings`/`--baseappdatapath` ignored | ✅ fixed (stage 10b) | `HostingEnvironmentHelperTests` |
| 13 | No audit | ✅ added (stage 14) | ADR-033, `AuditLogTests` |
| 14 | IMAP/POP3 passwords in clear text | ✅ encrypted by default (ADR-098); an administrator who accepts the risk can turn it off, with a warning in the log and diagnostics | ADR-031, ADR-041, ADR-098, `PlaintextMailListenerCheckTests` |
| 15 | Envelope recipients (BCC) visible in the list and view | ✅ fixed (O1) | ADR-037, `RecipientVisibilityTests`, `EnvelopeRecipientsVisibleToUserTests` |

## Controls worth knowing

- **Passwords:** PBKDF2-HMAC-SHA512 (Identity v3), a 12+ character policy, a 5 attempts / 5 min lockout shared by Web, IMAP,
  POP3; one message for every reason for refusal; a dummy hash for an unknown login (similar timing).
- **Sessions:** HttpOnly cookie, SameSite=Strict, validated against the database on every request (`SecurityStamp` and the server
  session `WebSessions`; signing out invalidates the session, 8 h of inactivity ends it).
- **Bootstrap:** one-time, CLI from stdin or `/setup` locally/with a token; closes for good.
- **ACL:** one SQL filter for Web, IMAP, POP3, SignalR, search, counters and rule preview; a rule does not
  match a value marked as missing data; a disabled account or one without rules sees nothing.
- **Architecture test** forbids controllers from calling repository methods without a principal and from using `DbContext.Messages` directly.
- **Responses:** `nosniff` globally, CSP on HTML content, `private` cache for content, `no-store` for the rules API.
- **Audit:** no secrets (enforced in code), append-only through triggers.
- **TLS certificate from the panel (ADR-047):** Administrator only, the PFX password is neither stored nor logged, the file has no
  password in a data directory protected by an ACL (Linux `0600`), a 256 KB limit, validation of the key, dates and purpose,
  changes and rejected attempts are audited.
- **CSRF on sending (ADR-086):** covered by the global cookie antiforgery filter; regression tests added.
- **Features from upstream (ADR-049):** bulk delete with the same permission and ACL scope as a single one (limit
  500), bulk relay and raw EML only for the Administrator and through the relay rules; with raw EML every sender
  (envelope, From, Sender) must pass the rules, and `Received` from the file does not open intermediate-server rules; custom
  headers exclude sender, recipient, MIME and transport-trail headers, and CR/LF (header injection).
  Risk: an administrator's API token can send an arbitrarily built message wherever the rules allow.
- **Windows:** the service's virtual account, LocalSystem rejected, ACLs without inheritance, a firewall without Any, the administrator
  password only through stdin.

## Test results (stage 15)

Environment: an Ubuntu 24.04 container, .NET SDK 10.0.115, Node 22, pwsh 7.7.0, Pester 5.9.1, PSScriptAnalyzer 1.24.0,
Chromium attached to Playwright 1.57, no IPv6 (`FAKESMTP_E2E_ARGS=--disableipv6`). Release configuration.

| Suite | Upstream baseline (stage 1) | After stage 14 | Stage 15 |
|---|---|---|---|
| `Rnwood.SmtpServer.Tests` | 231 / 6 / 1 | 235 / 6 / 1 (stage 5a) | **235 / 6 / 1** (6 = IPv6/second interface, environmental) |
| `Huherko.FakeSmtp.Tests` without E2E | 174 / 1 / 1 | 919 / 0 / 1 | **941 / 0 / 1** (+22 new) |
| `Huherko.FakeSmtp.Tests` E2E (Playwright, processes) | 53 / 0 / 1 | 75 / 0 / 0 | **75 / 0 / 0** |
| Pester (`deploy/windows/tests`) | n/a | 85 / 0 | **85 / 0** |
| PSScriptAnalyzer | n/a | 0 findings | **0 findings** |
| `npm run lint` | 3 errors / 34 warnings | 3 / 34 | **3 / 34** (errors in upstream configuration files) |
| Build | 0 errors | 0 errors | **0 errors** (NU1902/NU1903 warnings, see O4) |

Format: passed / failed / skipped. New stage 15 tests: `Acl/CrossChannelAclMatrixTests` (21: every rule type,
OR rules, an account without rules, disabled and administrator through Web/IMAP/POP3/SignalR; IDOR on 8 endpoints for every
user and other-person's-message pair; IMAP `UID FETCH` and POP3 `RETR`/`TOP` outside the view) and
`SecurityGaps/EnvelopeRecipientsVisibleToUserTests` (1, described the open gap O1). Check: deliberately breaking the
`SENDER_DOMAIN` match by header gives 2 red matrix tests.

## Open items

Proposals for the owner's decision; as listed at stage 15, with the later outcomes.

| # | Item | Risk | Proposal / outcome |
|---|---|---|---|
| O1 | Envelope recipients (To/BCC) visible to a User | ✅ **fixed** (ADR-037) | A User sees from the envelope only the addresses from the To/Cc headers and their own; the `CanViewAllRecipients` permission is granted by an administrator (off by default, audited); search and sorting do not reveal hidden addresses |
| O2 | API tokens for automation (decision no. 4) | ✅ **done** (ADR-042) | As proposed, plus: accounts, ACL rules, tokens and the password only from a browser session; validity 1-365 days (default 90), at most 20 active; a denial is audited only for a known token and at most once an hour (no log flooding). The proposal was: the scheme `Authorization: Bearer fakesmtp_<prefix>_<secret>`, a token shown once, SHA-256 in the database, acting as the user with their role and ACL, validity and revocation, `LastUsedAt`, audit of issuing/revoking/denied use, an "API tokens" UI in the profile and for the administrator, no CSRF (no cookie). The data model already existed (stage 3a) |
| O3 | SMTP AUTH from `ServerOptions.Users` (plain-text passwords in a file) | ✅ **fixed** (ADR-040) | SMTP AUTH with accounts from the database (PLAIN/LOGIN, shared lockout); `Users` deprecated, only for logins outside the database, a warning in diagnostics; fixed a double validation call in the SMTP library |
| O4 | Vulnerable dependencies (AngleSharp 1.4.0, MailKit 4.15.1, System.Security.Cryptography.Pkcs 10.0.0) | ✅ **fixed** (ADR-037) | MailKit/MimeKit 4.18.2 (Pkcs 10.0.13 transitively), AngleSharp 1.11.0 pinned directly; `dotnet list package --vulnerable` = none |
| O5 | Default IMAP/POP3 without TLS | ✅ **solved** (ADR-098): STARTTLS by default, turning it off needs the acceptance of an administrator | a warning in the startup log and in diagnostics for every IMAP/POP3 listener outside loopback without enforced TLS; since ADR-098 the default is STARTTLS; instructions in `listeners.md`. The Windows installer has IMAP/POP3 off by default (owner's decision 2026-12-05) |
| O6 | Verification on a real Windows | ✅ **closed in CI**: the `smoke` job passes on Windows Server 2025 (stage 12b, ADR-036); the manual checklist is [`windows-manual-test.md`](windows-manual-test.md) (ADR-043) | the checklist (package, installation, ACLs, firewall, verify, fork functions, access recovery, update, uninstall) is for a once-off run on the owner's own machine |
| O7 | Recovering access after losing all administrators | ✅ **fixed** (ADR-039) | `--reset-admin-password --admin-user <login>`: CLI on the server only, password from stdin, unlock and the Administrator role, session invalidation, audit `user.admin_recovered` |
| O8 | Invalidating sessions on sign-out | ✅ **fixed** (ADR-038) | the `WebSessions` table, a session identifier in the cookie, "Sign out" invalidates only the current session (other devices stay), a copy of the cookie after sign-out = 401 |

## Residual risks (accepted)

- Huherko FakeSMTP accepts SMTP mail from anyone who can reach the port (that is its function); protection = the firewall.
- Someone with access to the database file can read messages and change the audit log.
- Someone with access to the data directory (the service account, Administrators, backups) has the private key of a certificate
  uploaded in the panel; an administrator (an administrator API token too) can replace the server's TLS certificate.
- No MFA/SSO; the panel should be reachable only locally or through a reverse proxy with TLS.
