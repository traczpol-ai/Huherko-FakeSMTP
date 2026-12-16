# Automated security testing

Workflow: `.github/workflows/security.yml` (name `security`). It runs on every pull request, every push to `master` (and `claude/**` branches),
every day at 03:17 UTC and on demand (**Actions > security > Run workflow**). It does not touch the existing CI workflows.

## What runs

| Job | Tool | What it checks |
|---|---|---|
| `codeql` | CodeQL (`security-extended`), C# and JavaScript/TypeScript | static analysis; results also go to the repository's **Security > Code scanning** tab |
| `semgrep` | Semgrep 1.189.0 (`p/security-audit`, `p/csharp`, `p/typescript`, metrics off) | static analysis; rules are downloaded, the source never leaves the runner |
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

## Limits

- The ZAP baseline is passive and unauthenticated; there is no active scan. Authenticated coverage comes only from `pentest.py`.
- IMAP and POP3 listeners are covered by the unit tests (`CrossChannelAclMatrixTests` and others), not by the live pentest.
- PST/PDF/XLSX files are not fuzzed in the live test.
- CodeQL results need Code scanning to be available for the repository (it is for public repositories); if the SARIF upload is refused the `codeql` job fails and the report shows INCOMPLETE.
