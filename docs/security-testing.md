# Automated security testing

Workflow: `.github/workflows/security.yml` (name `security`). It runs on every pull request, every push to `master` (and `claude/**` branches),
every day at 03:17 UTC and on demand (**Actions > security > Run workflow**). It does not touch the existing CI workflows.

## What runs

| Job | Tool | What it checks |
|---|---|---|
| `codeql` | CodeQL (`security-extended`), C# and JavaScript/TypeScript | static analysis; results also go to the repository's **Security > Code scanning** tab |
| `semgrep` | Semgrep 1.190.0 (`p/security-audit`, `p/csharp`, `p/typescript`, metrics off) | static analysis; rules are downloaded, the source never leaves the runner |
| `dependencies` | OSV-Scanner, `npm audit`, `dotnet list package --vulnerable` | known vulnerabilities in NuGet and npm packages |
| `secrets` | Gitleaks (full history, values redacted) | committed secrets; configuration in `.gitleaks.toml` |
| `trivy` | Trivy `config` | Dockerfile misconfiguration (the image itself is not built) |
| `dast` | OWASP ZAP baseline + `tools/security/pentest.py` | a published build runs on loopback with a temporary database and synthetic users; ZAP crawls the unauthenticated surface passively, `pentest.py` does the authenticated checks |
| `report` | `tools/security/report.py` | merges everything into `security-report.html`, `.json`, `.md` (artifact `security-report`, 90 days) and the job summary |

The Python tools use only the standard library. Dependabot is not configured because Renovate (`renovate.json`) already updates dependencies;
enable *Dependabot alerts* in the repository settings if you also want GitHub's advisories as alerts.

## What `pentest.py` covers (all against the local instance, synthetic data only)

Anonymous access to 11 endpoints; IDOR/BOLA (read, raw, source, download, attachments, list, search, bulk delete, single delete) between two users;
non-admin calls to admin endpoints and a check that the user view of `/api/server` is redacted; invalid, forged and signed-out sessions and bearer tokens;
cookie sessions without the browser same-site header (ADR-083); CSRF; session cookie flags; malformed ids and parameters (SQL/Dynamic-LINQ payloads in
`sortColumn`, huge paging values, traversal in `folderName`) with a check that no stack trace is returned; XSS payloads in HTML mail (sanitizing, sandbox CSP, `nosniff`);
attachment download headers and path-like attachment names; path traversal against static files; security headers, CORS, error disclosure, user enumeration, brute-force lockout;
SMTP: command smuggling in one packet, bare LF, 70 KB line, many bad commands, broken and 300-level nested MIME, declared and actual size over the limit, liveness afterwards.

CSV/Excel formula injection, export path handling and export isolation are covered by the unit tests in `Huherko.FakeSmtp.Tests` (`ExportTests`, `ControllersUseOnlyScopedAccessTests`), which run in the `unit-tests` job of the other workflow.

## Result rules

- Critical or High finding that is neither fixed nor triaged: the `report` job fails.
- Medium: warning in the report. Low and Informational: information.
- A scanner that did not run, or whose output cannot be read, is **INCOMPLETE** and fails the `report` job too. Re-run the workflow; never read INCOMPLETE as passed.
- Findings are classified as *confirmed* (verified by a test or an advisory database), *potential* (static analysis, not dynamically verified), *accepted risk* (documented, the owner must confirm) or *false positive* (triaged).
- CVE, CVSS, CWE and OWASP values are copied only when a tool provides them.

## Triage

`tools/security/triage.json` hides a finding from the gate only with a written reason; it still appears in the report under *False positives* or *Accepted risks*.
Manual review findings live in `tools/security/audit-findings.json` (status `fixed` shows in the report with the test that guards the fix).
Do not triage a finding to make a run green: fix it, or document why it is not exploitable.

## Workflow rules

Minimal `GITHUB_TOKEN` permissions (`contents: read`; only CodeQL has `security-events: write`), all third-party actions pinned to full commit SHAs,
downloaded binaries verified against a SHA-256, the ZAP image pinned by digest, no secrets used (the test administrator's password is generated per run and masked),
no `pull_request_target`, timeouts on every job, 30-90 day artifact retention, no upload of code or reports to any external service.
When updating a pinned action or tool, change the SHA/digest and the comment next to it together.

## Running the pentest locally

Start a throw-away instance (never a real one) with `--baseappdatapath`, `--db`, `--urls=http://127.0.0.1:5099 --smtpport=2525 --imapport=0 --pop3port=0 --maxmessagesize=2097152`,
create the first administrator with `--bootstrap-admin --admin-user secadmin` (password on stdin), then
`python3 tools/security/pentest.py --base http://127.0.0.1:5099 --smtp-port 2525 --max-message-size 2097152 --admin secadmin --admin-password ... --out pentest.json`.
The script refuses any target that is not loopback. Exit code 0 = all passed, 1 = a check failed, 2 = the checks could not run.

## Also in the live tests

- **IMAP and POP3** (`imap_checks`, `pop3_checks`): commands before login, wrong password, own mail visible, no other user's mail in any header/body over the whole UID range / message numbers, foreign or path-like mailbox names, message numbers beyond the maildrop, DELE off by default, long lines, shared lockout, connection cap, liveness.
- **Exports** (`export_checks`): no permission, other format than granted, `targetUserId` without EXPORT_OTHER_USERS, bad input (path-like formats, folders, columns, options), foreign message ids, CSV content and formula neutralising, server-generated download names, other users' jobs (404), anonymous download, traversal in the job id, and EML/MSG/PST/PDF/XLSX with all permissions (completes, no foreign content, safe archive entry names).
- **ZAP API scan, authenticated and active** (`zap_prepare.py`, `zap_hook.py`): the OpenAPI document is fetched as a plain user, an API token of that user is sent with every request, and ZAP attacks the operations for at most 12 minutes. It runs only against the throw-away instance on loopback; the admin account is deliberately not used, because an active scan would call destructive admin operations. The hook also reads the answer behind every alert of ZAP's PII rule: 13 to 16 digits that pass the Luhn check can occur by chance in the random `traceId` of an error. Only an alert whose digits appear nowhere else in the answer is listed as a false positive; any other one fails the report.
- **Container** job: builds `Dockerfile.linux`, runs it, checks that it is not root and that web, SMTP and the data directory work.

- **Round 4** (`round4_checks`): a recipient cannot physically delete a shared message (single, bulk, delete-all) but can trash it for themselves; group-shared access ends when the member is removed or the group is disabled or deleted; a deleted account loses session and token and a re-created account with the same name inherits nothing; 100+ deterministic mutants of a valid `.msg` (OLE header fields, FAT/DIFAT words, truncation, random flips) and odd `.eml` imports (Bcc bomb, header bomb, NUL, depth bomb, over 25 MB, over 100 files) give no 5xx, stack trace or stall; cookie and API-token calls (what the API Browser sends) agree on 14 endpoints and neither reaches admin or foreign data; a foreign and a non-existent message id are indistinguishable.
- **Workflow analysis**: run `zizmor --offline .github/workflows` (pip install zizmor); the audit 4 result is in the report.

## Limits

- The authenticated ZAP scan uses a plain user's token, so admin-only operations are scanned only for their refusal (they are covered functionally by `pentest.py`).
- PST/PDF/XLSX/MSG files are checked for foreign content and archive entry names, not fuzzed or opened in Outlook/Excel.
- IMAP and POP3 are tested in plain text on loopback; their TLS modes are covered by the unit/E2E tests only.
- CodeQL results need Code scanning to be available for the repository (it is for public repositories); if the SARIF upload is refused the `codeql` job fails and the report shows INCOMPLETE.

## Round 5 workflow

`.github/workflows/security-audit-round-5.yml` (manual, on pull requests and on pushes to `claude/**`) runs `security.yml` and adds: IMAP/POP3 TLS checks (`tools/security/tls_mail_checks.py`, two instances with a throw-away certificate), a Trivy scan of the built Linux image (gate: fixable HIGH/CRITICAL), and an SMTP memory/slow-client load test (`tools/security/smtp_load.py`) in a container limited to 768 MiB and 1.5 CPU. `round5_summary.py` produces the verdict. Report: [security/security-audit-stage5.md](security/security-audit-stage5.md).
