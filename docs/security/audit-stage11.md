# Security, function and code audit, stage 11

December 2026, based on `master` after `fork-v1.0.25`. The machine-readable findings are in [audit-stage11.json](audit-stage11.json).

**Result: 34 groups of defects confirmed and fixed (11 medium, 21 low, 2 informational, none high or critical), each with a regression test.** S11-024 to S11-033 were open points of the first version of this report; S11-034 was found by a test written to close a gap in the matrix. The open points are listed below. The audit does not show that the application is free of vulnerabilities; it shows what was looked at and what was found.

Where to find the results: the workflow `audit-stage11` waits for the other workflows of the same commit and writes one table with the real result and a link for every job. A job that is missing, skipped or unfinished is reported as NOT PROVEN and never as a pass.

## Scope

- Reading of the server, SMTP, IMAP and POP3 code and of the risky parts of the panel, guided by the chapters of OWASP ASVS 5.0 (the V numbers below).
- 378 features, including every HTTP operation. With a test that accepts, refuses and checks limits: positive 376, negative 376, boundary 376; a named regression test: 43.
- The existing scanners (CodeQL, Semgrep, Gitleaks, OSV-Scanner, npm, NuGet, Trivy, OWASP ZAP) keep running in `security.yml`; nothing was removed.
- Active tests run only against instances that the tests start themselves.

## Fixed

| Id | Severity | Area | What was wrong | Regression test |
|---|---|---|---|---|
| S11-001 | Medium | XSS (V1, V3) | The HTML sanitiser and the browser read some markup differently (`<%`, `javascript&colon;`, character references without a semicolon), so active content could pass the sanitiser. The sandboxed preview frame and the Content-Security-Policy still stood in the way. | `HtmlSanitizerParserDifferenceTests.cs`<br>`sanitizer` |
| S11-002 | Low | XSS (V1, V3) | A duplicated `http-equiv` attribute hid a refresh to another address from the sanitiser. | `HtmlSanitizerParserDifferenceTests.cs`<br>`sanitizer` |
| S11-003 | Low | Privacy, remote content (V3) | An unterminated `url(` in CSS loaded a remote image although remote content is blocked. | `HtmlSanitizerParserDifferenceTests.cs`<br>`sanitizer` |
| S11-004 | Medium | Path traversal (V5) | A mail folder named `..` or `C:` became a path in the exported archive, so unpacking it could write outside the chosen folder (Zip Slip). | `ExportSafetyTests.cs`<br>`test_ui_edges.py` |
| S11-005 | Medium | Denial of service (V12) | SMTP and POP3 waited for ever for a client that connected and stayed silent in the TLS handshake. | `ServerResilienceTests.cs`<br>`Pop3ResilienceTests.cs` |
| S11-006 | Medium | Availability | One failed accept ended the SMTP listener for good while it was still shown as running. | `ServerResilienceTests.cs`<br>`Pop3ResilienceTests.cs` |
| S11-007 | Low | Input handling (V2) | Client text with braces was used as a format string in SMTP replies and dropped the session. | `ServerResilienceTests.cs` |
| S11-008 | Low | Input handling (V2) | An empty POP3 line dropped the session; messages were sent byte by byte. | `Pop3ResilienceTests.cs` |
| S11-009 | Low | Concurrency | Code that waited for the message queue ran on the queue's own thread and could block it. | `ServerRobustnessTests.cs` |
| S11-010 | Low | Denial of service | An export that failed unexpectedly stayed "running"; a user could start any number of exports. | `ExportSafetyTests.cs` |
| S11-011 | Medium | Secrets (V13) | The stored password of a relay rule was kept when the target server changed, so it could be sent to another server. | `RelayDeliveryTests.cs` |
| S11-012 | Medium | Relay | Attachments reached only the first of several target servers, bounces got a sender, one invalid recipient stopped the others, connections stayed open, Compose and Reply accepted the server's own listener as the target. | `RelayDeliveryTests.cs` |
| S11-013 | Low | Logic | An SMTP session that was still open could be deleted, which broke the running session. | `ServerRobustnessTests.cs` |
| S11-014 | Low | Input validation (V2) | Several invalid inputs answered 500; missing server settings would have been stored as zero. | `ServerRobustnessTests.cs`<br>`ServerSettingsInputTests.cs`<br>`test_api_boundary_sweep.py` |
| S11-015 | Low | Performance | Bulk operations and every start loaded whole messages into memory. | `ServerRobustnessTests.cs` |
| S11-016 | Low | HTML injection (V1) | The From header was put into the reply as HTML: the address was lost and a remote image could be inserted. The editor does not run scripts. | `replyquote.test.ts`<br>`test_ui_forms.py` |
| S11-017 | Low | Function | The syntax check of the expression editor used `new Function`, which the enforced policy blocks, so every expression was reported as invalid. | `test_ui_forms.py` |
| S11-018 | Medium | SMTP smuggling (V1) | `<LF>.<LF>` and a stray carriage return next to the dot ended the message of a client that uses CRLF. Behind another mail server this allowed a second message with a forged sender. The earlier fix RA-004 covered only part of the cases. | `test_protocol_edges.py` |
| S11-019 | Medium | Function | Search box and field filters did nothing by themselves: the result came only when something else refreshed the list. The panel did not show that live updates had stopped, and the reconnect button had no effect. A page size over 1000 left the list with an error. | `test_ui_edges.py`<br>`componentfields.test.ts` |
| S11-020 | Low | Export | A long text or folder name that was cut in the middle of an emoji made the whole Excel (XLSX) export fail. | `WorkbookAndTerminalSettingsTests.cs` |
| S11-021 | Medium | Windows installer | A drive root or a system directory was accepted as the data directory (`DATADIR`) and as the program directory (`INSTALLDIR`). The installer then replaced the access rights of that whole directory, and the uninstaller could delete it. | `InstallerConfigTests.cs`<br>`FakeSmtpDeployment.Tests.ps1` |
| S11-022 | Low | Terminal settings | Saving settings in the terminal interface dropped the other sections of the settings file, and a damaged file was replaced by a new one without its contents. | `WorkbookAndTerminalSettingsTests.cs` |
| S11-023 | Medium | Terminal interface | Saving settings in the terminal interface switched IMAP and POP3 on when they were off (the installer's default): the empty port was shown as 143 and 110 and saved. "Delete ALL messages" emptied only the first mailbox. | `WorkbookAndTerminalSettingsTests.cs` |
| S11-024 | Medium | Settings API | `POST /api/Server` replaced all settings: a setting left out of a script's body counted as 0 or false, and a body without `isRunning` stopped the listeners. A setting that is left out now stays as it is. | `OpenPointsTests.cs`<br>`test_api_admin.py` |
| S11-025 | Low | Settings file | The settings file was not written atomically, and the settings screen, the certificate renewal and the terminal interface did not share a lock, so a crash or two writers could damage or lose settings. | `OpenPointsTests.cs` |
| S11-026 | Low | Relay | The sender address of a relay rule was used only by automatic relay, not by Compose, Send and Reply. | `RelayDeliveryTests.cs` |
| S11-027 | Low | SMTP (V2) | `STARTTLS` and `EHLO` did not end a started message, so data given before TLS stayed valid inside it (RFC 3207), and a second `STARTTLS` was accepted. | `StartTlsVerbTests.cs`<br>`test_configuration_observability.py` |
| S11-028 | Low | Export | Cancelling an export at the moment it ended could fail with an error 500. | `OpenPointsTests.cs` |
| S11-029 | Low | IMAP | A command that could not start (for example on a locked database) left its database connection open. | `OpenPointsTests.cs` |
| S11-030 | Low | Audit log | The audit entry of "delete all" could name a wrong number of messages when mail arrived at the same time. | `OpenPointsTests.cs` |
| S11-031 | Low | Relay | A relay rule that points to this server's own listener could be saved and was refused only when it was used. It is refused with a reason when it is saved; the check before sending stays, because a listener can be added later. | `OpenPointsTests.cs`<br>`E2ETests_RelayNonBlocking.cs` |
| S11-032 | Info | Secrets (V13) | `--debugsettings` printed passwords to the console. | `OpenPointsTests.cs`<br>`test_configuration_observability.py` |
| S11-033 | Info | Messages | Some server messages were still Polish (search errors, user administration, first setup). | `OpenPointsTests.cs` |
| S11-034 | Low | SMTP | When a message could not be stored, the client saw only a closed connection. It gets 451 now, so it keeps the mail and tries again. | `DataVerbTests.cs`<br>`test_recovery.py` |

### Tests and workflows

| Id | What was wrong | Now |
|---|---|---|
| S11-C01 | `test_admin_more.py` and the desktop test project were started by no workflow; the desktop test also looked for the program in a folder that does not exist. | Both run now; the `policy` job fails when a test file or project is started by no workflow. |
| S11-C02 | Seven assertions ended with `or True` and could not fail. | Made real (all of them hold); the `policy` job refuses such assertions. |
| S11-C03 | The CSP test of the settings screen opened no section. | It opens every section now; no violation was found. |
| S11-C04 | Four workflows gave write access to the whole workflow. | Given to the one job that needs it. |
| S11-C05 | The test of an unavailable relay server sent no request body and took the answer 415 for the expected failure; its stand-in server also accepted one more connection after it was closed. | The test sends a valid request to a closed port; a second test covers a server that accepts and stays silent. |

## Open points and recommendations

| Severity | Point | Recommendation |
|---|---|---|
| Low | `MAIL` before `EHLO` and loosely written addresses are accepted. | Kept on purpose: scripts and old devices depend on it. Do not use the server as a mail gateway. |
| Info | The raw source shows a `Bcc:` header that the sender put there. | Kept on purpose: the stored source has to equal the sent one. Only accounts that may see all recipients should get access to such mail. |
| Info | The installer (MSI texts, PowerShell scripts) and the descriptions of the two roles in the database are Polish. | Translate with the next change of the installer; the role descriptions need a database migration. |

## Not tested, not read

- Sign-in with a real Microsoft Entra tenant (a local identity provider is used instead). The owner tests it by hand.
- Opening PST and MSG files in Microsoft Outlook (independent parsers are used). The owner tests it by hand.
- Load, soak and long fuzz runs on a dedicated runner (it does not exist).
- The window of the desktop application (the start, refused options, two copies at once and the panel's answer are tested).
- Physical security keys (Chromium's virtual authenticator is used).
- Code taken over from other projects (`third_party/wix`, the LumiSoft mail library) and some helper functions of `FakeSmtpDeployment.psm1` were covered by tests and scanners, but not read line by line.

## The 12 test categories

| Category | Where it runs |
|---|---|
| Unit tests | `fork - Windows package (win-x64)`: unit-tests; `audit-stage6`: unit-extra |
| Integration tests | `QA - functional tests`: Integration tests; `fork - Windows package (win-x64)`: Build win-x64; `fork - Windows package (win-x64)`: Instalacja uslugi; `fork - Windows package (win-x64)`: Test MSI |
| Functional tests | `QA - functional tests`: QA api; `QA - functional tests`: QA ui; `QA - functional tests`: Panel forms; `audit-stage6`: functional-ui; `audit-stage11`: desktop |
| Security tests | `security-stage8`: integrity-resilience; `security-stage8`: ui-security; `security`: dast; `security`: container; `audit-stage11`: sanitizer |
| SMTP protocol tests | `QA - functional tests`: QA smtp; `QA - quality tests`: contract-conformance-idempotency |
| SMTP and MIME fuzzing | `security-stage8`: mime-fuzz; `QA - quality tests`: property-differential |
| API security tests (with OWASP ZAP) | `security`: dast; `security-stage8`: authz-session; `QA - functional tests`: QA api |
| ACL isolation tests | `security-stage8`: authz-session; `fork - Windows package (win-x64)`: unit-tests |
| Dependency scanning (OSV-Scanner, npm, NuGet, Trivy) | `security`: dependencies; `security`: trivy |
| Secret scanning (Gitleaks) | `security`: secrets |
| Static code analysis (CodeQL, Semgrep) | `security`: codeql (csharp); `security`: codeql (javascript-typescript); `security`: semgrep; `audit-stage11`: policy |
| Regression tests | `QA - functional tests`: QA regression-recovery; `QA - quality tests`: configuration-observability; `audit-stage6`: report |

New in this stage: `audit-stage11.yml` (rules for workflows and tests, coverage matrix, sanitiser fuzzing in Chromium, desktop start, combined table) and, in the existing workflows, boundary values and an ordinary user against every API operation, the edges of the SMTP protocol, administrator operations, passkeys, and refused and boundary input in the panel.

## Coverage matrix

`python3 tools/audit11/matrix.py --out out` lists every feature with its positive, negative, boundary and regression tests, read from the source of the tests, those of the Windows installer included. Two features have gaps: the sign-in with a live Entra tenant and opening exports in Outlook. Gaps are accepted only with a written reason in `tools/audit11/accepted-gaps.json`; `--strict` fails on any other gap. "Regression" is listed only where a defect was fixed: a feature that never had a defect has no regression test of its own.
