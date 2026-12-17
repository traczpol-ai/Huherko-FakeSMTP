# HUHERKO-FAKESMTP-SECURITY-AUDIT-04

Date: 2026-12-17 · Base: origin/master f09cc223 (ADR-089 sharing, import EML/MSG, API Browser, preview ADR-087 on top of rounds 1-3) · Audit branch: claude/project-thread-fsur1h (fix + tests + workflow hardening; NOT merged)

All dynamic tests ran on a loopback instance with a temporary database and synthetic users in GitHub Actions. Nothing touched production, nothing was deployed.

## 1. Summary

**Verdict: No Critical or High vulnerability is open. One Medium vulnerability that rounds 1-3 and all scanners missed was confirmed on a running instance and fixed (R4-001: a user a message was shared with could delete the owner's copy); Schemathesis then found one Low (R4-002, HTTP 500 for a malformed form field name), also fixed. The CI/CD review found one Medium and three Low weaknesses in the workflows, all fixed. Result of the automated gate on the final commit: PASSED (209 of 209 checks). This is a statement about the tests that ran, not a guarantee of security: see 'Not tested'.**

| ID | Severity | Title | Status |
|---|---|---|---|
| R4-001 | Medium | A user a message was shared with could physically delete the owner's copy | FIXED (on the audit branch, not merged) |
| R4-002 | Low | A form field name with unbalanced brackets made POST api/messages/import answer HTTP 500 | FIXED (on the audit branch, not merged) |
| R4-CI-001 | Medium | rebase.yml ran an archived, unpinned third-party action with a repository token on any '/rebase' comment | FIXED (on the audit branch) |
| R4-CI-002 | Low | 41 action references pinned to mutable tags | FIXED |
| R4-CI-003 | Low | Workflow contexts expanded into script text | FIXED |
| R4-CI-004 | Low | Caches used in jobs that build release artifacts | ACCEPTED (owner to confirm) |
| R4-P01 | Low | Entra first sign-in link falls back from preferred_username/upn to the email claim | OPEN (potential) |
| R4-P02 | Low | Entra redirect URI built from the Host header when none is configured | OPEN (potential) |

## 2. Scope of the tests

- **Authentication / authorization bypass, privilege escalation, IDOR/BOLA**: Pentest (208 checks incl. foreign ids on view, raw, download, attachments, list, search, delete, bulk, shares, exports, rules, folders, tokens), R4-006/007; no bypass found.
- **User isolation (Admin, User A, User B, anonymous)**: Done with synthetic users in pentest (alice, bob, r4owner, r4guest, anonymous, admin). User A cannot read, download, export or change User B's data; the only isolation break was R4-001 (integrity, not confidentiality).
- **API Browser parity**: R4-006: 14 endpoints compared with cookie and with the API token that the API Browser sends: same results, admin APIs refused for both (401 for a token, 403 for a cookie; both are a refusal). The API Browser is a static page that calls the same API; no server-side proxying exists, so no SSRF path through it.
- **Business logic**: Access after permission/ACL/group change (R3 + R4-002), after account disable (R3) and after account deletion plus re-creation of the same name (R4-003), parallel operations (R3-RACE), export after revocation (R3-001), delete by recipient (R4-001), sharing by non-owner (SHARE-*).
- **SMTP protocol and parser**: Fuzzer (sequences, bad commands, MIME mutations, long headers, bare LF, bad encodings), SMTP smuggling, size limits, 100+ connections, recipient limit; pentest SMTP-* and R3-MIME-* corpus.
- **Import parsers (.eml, .msg)**: New in round 4: 106 .msg mutants, Bcc/header/depth bombs, 25 MB and 100 file limits, anonymous import; no 5xx.
- **Injection / XSS / CSRF / traversal / deserialization**: SQL/Dynamic-LINQ payloads, XSS corpus in HTML mail with sandbox CSP, CSRF with and without Sec-Fetch-Site, traversal in file names and job ids, CodeQL and Semgrep. No System.Text.Json polymorphic or BinaryFormatter use found.
- **SSRF / outbound requests**: The only HttpClient in the server is the Entra OIDC client, which calls the fixed host login.microsoftonline.com with a GUID tenant id (validated on save); relay targets are administrator rules. The API Browser does not proxy requests.
- **CI/CD (stage 8)**: zizmor over all workflows plus manual review: token permissions, pinning, triggers, contexts, secrets (no secrets used by security workflows), artifacts (30-90 days retention, no secrets in them).

## 3. Tools that actually ran

| Tool | Kind | Status | Result |
|---|---|---|---|
| CodeQL security-extended (csharp, javascript-typescript) | SAST | RAN, PASSED | 13 results, reviewed in the security report (0 new High) |
| Semgrep 1.189.0 (p/security-audit, p/csharp, p/typescript) | SAST | RAN, PASSED | 12 results, 0 scanner errors |
| OSV-Scanner | SCA | RAN, PASSED | 3 advisories, all in vendored WiX test data (not shipped), triaged |
| npm audit (ClientApp, root), dotnet list package --vulnerable | SCA | RAN, PASSED | 0 vulnerable packages |
| Gitleaks (full history) | Secrets | RAN, PASSED | 0 findings |
| Trivy config (Dockerfiles) | Container | RAN, PASSED | 3 misconfigurations, already triaged; the image is not scanned for OS CVEs |
| Container smoke test (non-root, ports, data volume) | Container | RAN, PASSED |  |
| OWASP ZAP baseline (passive) and API scan (active, plain user with API token) | DAST | RAN, PASSED | 10 and 12 alerts, none High; CSP-not-set stays (Report-Only decision RA-009) |
| tools/security/pentest.py | API/SMTP/IMAP/POP3/export | RAN, PASSED | 209 checks, 209 passed, 0 failed, 0 errors; 12 of them are new round 4 checks |
| tools/security/fuzz_smtp.py (mutational SMTP/MIME fuzzer, deterministic seed) | Fuzzing | RAN, PASSED | 300 s run: 405 SMTP sequences, 368 MIME messages (361 accepted), 0 crashes, alive at the end. Earlier 600 s run (50021130433): 820 SMTP sequences, 874 MIME messages, 0 crashes; final commit (50027625947): 353 sequences, 311 MIME messages, 0 crashes, alive at the end. |
| Schemathesis 4.36.2 against the OpenAPI document (plain user token) | API fuzzing | RAN, PASSED | Final commit: 3587 cases, 3587 passed (no 5xx); it found R4-002 in two earlier runs (1 unique failure, ST101); some admin-only operations return only 401/403 and 42 operations mostly rejected generated data (schema mismatch warning) |
| CycloneDX SBOM (NuGet, npm) | SCA | RAN, PASSED | generated; not analysed further |
| Mutated .msg containers through the import path (pentest R4-004) | Parser fuzzing | RAN, PASSED | 106 deterministic mutants of a valid OLE file; no 5xx, stack trace or stall over 30 s |
| zizmor 1.33.1 (workflow static analysis, offline, run locally in the sandbox) | CI/CD | RAN | before: 41 unpinned-uses, 2 template-injection, 1 dangerous-triggers, 1 archived-uses, 1 excessive-permissions, 5 cache-poisoning. After: 0 errors except 5 cache-poisoning (accepted, R4-CI-004) and 2 artipacked warnings (jobs that push) |
| Unit tests (unit-tests job of 'fork - Windows package', ~1560 tests), PowerShell/Pester, MSI install test | Regression | RAN, PASSED | run 50018218642 green |
| Manual review: sharing, import, MSG converter, delete paths, SignalR audience, Entra flow, workflows | Review | DONE | see Findings |

Runs: baseline demo 50018083609 on branch claude/r4-baseline-demo (same tests, R4-001 fix reverted); final 50027615491 and 50027626001 (final commit, security workflow, 209/209 checks); earlier 50018218566 (208/208; one transient ZAP image pull failure re-run with rerun-failed-jobs); package 50027615324 (fork - Windows package: unit-tests incl. the new R4-002 test, PowerShell, WiX, MSI install test); fuzz 50015511083 (security-audit-round-3 workflow, 300 s) and 50021130433 (final commit, 600 s, all jobs green).

## 4. Findings

### R4-001 [MEDIUM] A user a message was shared with could physically delete the owner's copy
- Risk: Medium, CVSS 4.3 (AV:N/AC:L/PR:L/UI:N/S:U/C:N/I:L/A:L, my estimate) (CWE-285, OWASP A01:2021)
- Location: Huherko.FakeSmtp/Data/MessagesRepository.cs: DeleteMessageInScope, DeleteAllMessagesInScope (used by DELETE api/messages/{id}, POST bulk/delete, DELETE api/messages/*, IMAP and POP3 delete)
- Cause: Delete used the caller's read scope. ADR-089 added explicit grants to that scope, so every recipient with the delete permission could remove the database row for everyone.
- Impact: Integrity and availability of another user's data: the owner (and all other recipients) lost an imported message that someone else had shared. Needs an account with access to the share and the delete permission (granted to users by default in the test setup).
- Evidence: Baseline branch claude/r4-baseline-demo, run 50018083609: FAIL R4-001-SHARED-DELETE -> guest saw it=True; DELETE=200, bulk=200, delete-all=200; owner still sees it=False.
- Fix: Physical removal of a message that carries explicit grants is limited to the owner (self-grant) and administrators; recipients use bulk/trash to remove it from their own view. SMTP mail (no grants) is unchanged.
- Regression test: pentest R4-001-SHARED-DELETE and R4-001-SHARED-TRASH: FAIL on the baseline, PASS on the fix branch (run 50018218566).
- Status: **FIXED (on the audit branch, not merged)**
- Note: On the baseline the follow-on checks R4-002, R4-003 and R4-004 also failed; that is only a consequence of the deleted test message.

### R4-002 [LOW] A form field name with unbalanced brackets made POST api/messages/import answer HTTP 500
- Risk: Low, CVSS 3.1 (AV:N/AC:L/PR:L/UI:N/S:U/C:N/I:N/A:L, my estimate) (CWE-20, OWASP A03:2021)
- Location: Huherko.FakeSmtp/Server/Html/BaselineResponsePolicy.cs WriteGenericErrorAsync (exception raised by ASP.NET form binding of MessageTransferController.Import)
- Cause: A multipart field named "[" makes the form value provider throw ArgumentException (invalid JQuery syntax); the generic handler mapped every unhandled exception to 500.
- Impact: A signed-in user gets a wrong status code and a logged exception; no data disclosed, the server stays up.
- Evidence: Found by Schemathesis (ST101), reproduced in runs 50024327354 and 50025739367; replay: multipart field name "[" with value null on POST /api/messages/import.
- Fix: The exception handler answers 400 (generic body) for this exception class.
- Regression test: pentest R4-008-FORM-KEY (PASS), unit test BaselineResponsePolicyTests.MalformedFormFieldName_Gives400_R4_002 (PASS), Schemathesis 3587/3587 on the fixed code (run 50027625947).
- Status: **FIXED (on the audit branch, not merged)**

### R4-CI-001 [MEDIUM] rebase.yml ran an archived, unpinned third-party action with a repository token on any '/rebase' comment
- Risk: Medium (CWE-829, OWASP A08:2021)
- Location: .github/workflows/rebase.yml
- Cause: issue_comment trigger, no permissions block, cirrus-actions/rebase@1.8 (mutable tag, archived repository), full-history checkout with GITHUB_TOKEN.
- Impact: A re-tagged or compromised action would run with the repository's default token (push rights).
- Evidence: zizmor: dangerous-triggers, archived-uses, excessive-permissions, unpinned-uses.
- Fix: Workflow removed (upstream leftover). Can be re-added with a SHA-pinned action, `permissions: contents: write` and an `author_association` check if wanted.
- Regression test: zizmor re-run: these audits no longer fire.
- Status: **FIXED (on the audit branch)**

### R4-CI-002 [LOW] 41 action references pinned to mutable tags
- Risk: Low (CWE-829, OWASP A08:2021)
- Location: fork-windows-package.yml, pr-title-check.yml, wiki-screenshots.yml, wix-update.yml
- Cause: Only security.yml was pinned to commit SHAs.
- Impact: A moved tag in an action repository changes what runs in the release build.
- Evidence: zizmor unpinned-uses: 41.
- Fix: All pinned to commit SHAs (version in a comment); build-only checkouts set persist-credentials: false.
- Regression test: zizmor unpinned-uses: 0; the unit-tests, PowerShell, WiX, build, smoke and MSI jobs ran green with the pinned actions.
- Status: **FIXED**

### R4-CI-003 [LOW] Workflow contexts expanded into script text
- Risk: Low (CWE-94, OWASP A03:2021)
- Location: fork-windows-package.yml (version step: github.ref_name, run_number, sha), wix-update.yml (dispatch input tag)
- Cause: ${{ }} inside run: blocks.
- Impact: A branch name or dispatch input with a quote could run commands; only users with write access can set them.
- Evidence: zizmor template-injection (error).
- Fix: Values are passed through env.
- Regression test: zizmor: 0 errors; version step produced the same artifact names in the green run.
- Status: **FIXED**

### R4-CI-004 [LOW] Caches used in jobs that build release artifacts
- Risk: Low (CWE-345, OWASP A08:2021)
- Location: fork-windows-package.yml (npm cache, WiX feed cache)
- Cause: actions/cache and setup-node cache restore data in release jobs.
- Impact: Only a person with write access could poison a cache that a tag build restores (no fork or pull_request triggers; branch caches are not readable from the default branch or tags).
- Evidence: zizmor cache-poisoning (5).
- Fix: None. ACCEPTED RISK, the owner should confirm (option: disable caches for tag builds).
- Regression test: n/a
- Status: **ACCEPTED (owner to confirm)**

### R4-P01 [LOW] Entra first sign-in link falls back from preferred_username/upn to the email claim
- Risk: Low (CWE-290, OWASP A07:2021)
- Location: Server/Entra/EntraOidcClient.cs (Upn = preferred_username ?? upn ?? email); EntraSignInService.ResolveUserAsync
- Cause: A pending link is completed by the first token of the pinned tenant whose claim equals the expected UPN.
- Impact: The email claim is weaker than the UPN (guest accounts); theoretical, needs the pending link and a token from the same tenant.
- Evidence: Code review only.
- Fix: Not changed. Recommendation: match on preferred_username/upn only, or enter the object id when linking.
- Regression test: NOT TESTED (no real tenant)
- Status: **OPEN (potential)**

### R4-P02 [LOW] Entra redirect URI built from the Host header when none is configured
- Risk: Low (CWE-601, OWASP A05:2021)
- Location: Controllers/EntraAuthController.cs ResolveRedirectUri
- Cause: Fallback to Request.Host.
- Impact: Microsoft rejects unregistered redirect URIs and the flow cookie is bound to the browser; not exploitable for code theft. Same as R3-P2.
- Evidence: Code review only.
- Fix: Not changed. Configure RedirectUri in production.
- Regression test: NOT TESTED (no real tenant)
- Status: **OPEN (potential)**

## 5. Comparison with earlier audits

| Audit | Result then | Round 4 verification |
|---|---|---|
| Round 1 (SA-001..SA-012) | all fixed | Re-exercised by the pentest checks of the final run (error disclosure, headers, limits, non-root image, attachment names, export names): PASSED. |
| Round 2 re-audit (RA-001..RA-009) | RA-001..RA-008 fixed, RA-009 (CSP Report-Only) accepted by the owner | BCC oracles, SMTP smuggling, XOAUTH2/passkey checks re-exercised: PASSED. RA-005/RA-006 still not load-tested. |
| Round 3 (R3-001, R3-002) | fixed | R3-001-EXPORT-REVOKE/DISABLED, R3-MIME-* re-exercised: PASSED. R3-P1 resolved by ADR-089; that feature is where R4-001 was found. |
| Round 4 (this report) | R4-001 Medium fixed; 4 CI/CD findings fixed or accepted; 2 potential Low open | The fix for R3-P1 (sharing) introduced R4-001: a fix of an earlier audit created a new problem, now closed. |

## 6. Not tested

- NOT TESTED: Microsoft Entra ID sign-in against a real tenant (including R4-P01 and R4-P02)
- NOT TESTED: Load/memory behaviour under many concurrent large SMTP sessions (RA-005, RA-006) on a dedicated runner
- NOT TESTED: Opening exported .msg/.pst files in Outlook; Windows installer paths beyond the CI MSI test
- NOT TESTED: Browser-level XSS of the SPA with a real browser against hostile mail (ZAP passive + sandbox/CSP checks only)
- NOT TESTED: IMAP/POP3/SMTP TLS modes (covered by unit/E2E tests only)
- NOT TESTED: OS package CVEs of the container image (Trivy ran in config mode only)
- NOT TESTED: Authenticated ZAP active scan as administrator (deliberately avoided: destructive operations)
- NOT TESTED dynamically: SignalR hub: message events are sent only to users in scope (code review, no live hub test)
- NOT TESTED: OSV-Scanner/CodeQL GitHub Security tab alerts were not opened in the GitHub UI

INCOMPLETE events during this audit: the first CI run did not execute the new checks (my test script called them after its main guard), and one later run had a ZAP image pull fail; it passed after `rerun-failed-jobs`. The final run has no INCOMPLETE part. One run of the security report failed on a recurring ZAP "PII Disclosure" alert (a Luhn match inside a 400 error body's trace id, now triaged for /api/messages/*, same as in round 3). One intermediate run failed on R4-006 because a token gets 401 where a cookie gets 403; both are refusals, the check was corrected to compare refusal, not the code.

## 7. Recommendations

- Merge the audit branch after review (PR); the change to MessagesRepository is small and covered by the pentest.
- Decide R4-CI-004: disable the npm/WiX cache for tag builds, or accept the risk in writing.
- Turn ContentSecurityPolicyMode to Enforce after one clean release (RA-009); it is also the only recurring ZAP Medium.
- Set Entra RedirectUri explicitly and link accounts by object id (R4-P01/P02); test once against a real tenant.
- Consider branch protection on master and required reviews for .github/workflows (this removes the 'who can change a workflow' risk); enable Dependabot alerts or keep Renovate.
- Add a dedicated-runner load test for SMTP memory and slow connections (RA-005/006) before exposing the SMTP port beyond a trusted network.
- Add a C# unit test for PhysicallyDeletable (no dotnet in the audit sandbox, so only the CI pentest guards it today).
- Decide whether SMTP mail visible to several users through ACL rules should also be delete-per-user only (today one user with the delete permission removes it for everyone; by design since the first ACL stages).

## 8. Limits of this statement

The result describes what the listed tools and checks found on the stated commit. Absence of findings is not a guarantee of security.
