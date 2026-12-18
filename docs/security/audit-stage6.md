# Huherko-FakeSMTP audit, stage 6 - verdict: PASS WITH WARNINGS

Commit `684cdee36aadbc74d442bdc788248e089bd367da`, event `push`, run 50197643568.

## A. Summary
- Tests executed by this workflow: 73; passed 73, failed 0, did not run (ERROR) 0.
- Open findings: Critical 0, High 0, Medium 0, Low 1, Informational 3.
- Job results: inventory=success, unit-extra=success, functional-ui=success, siblings=success.

## B. Inventory
- 178 HTTP endpoints in 38 controllers (12 anonymous by design); 42 server modules; 54 Vue components.
- Automated tests in the repository: 1126 xUnit methods in 189 files, 43 SMTP-library test files, 12 node test files.

## B. Functional coverage by module
| Module | Pass | Fail | Not run | Seconds |
|---|---|---|---|---|
| acl | 1 | 0 | 0 | 0.02 |
| api | 6 | 0 | 0 | 3.14 |
| audit | 1 | 0 | 0 | 0.08 |
| auth | 4 | 0 | 0 | 0.59 |
| authz | 2 | 0 | 0 | 0.88 |
| database | 5 | 0 | 0 | 2.22 |
| export | 1 | 0 | 0 | 1.09 |
| folders | 1 | 0 | 0 | 0.14 |
| imap | 1 | 0 | 0 | 0.66 |
| imapserver | 1 | 0 | 0 | 0.0 |
| import | 1 | 0 | 0 | 0.02 |
| mail-rules | 1 | 0 | 0 | 1.87 |
| messages | 7 | 0 | 0 | 0.58 |
| performance | 5 | 0 | 0 | 98.58 |
| pop3 | 1 | 0 | 0 | 0.46 |
| smtp | 18 | 0 | 0 | 16.71 |
| smtpserver | 1 | 0 | 0 | 0.0 |
| ui-admin | 2 | 0 | 0 | 9.78 |
| ui-auth | 5 | 0 | 0 | 3.39 |
| ui-authz | 2 | 0 | 0 | 8.96 |
| ui-health | 1 | 0 | 0 | 0.0 |
| ui-messages | 3 | 0 | 0 | 7.73 |
| ui-responsive | 3 | 0 | 0 | 4.46 |

## C. Security findings (open and closed)
| ID | Severity | Status | Title |
|---|---|---|---|
| F6-001 | Low | open | Content-Security-Policy is Report-Only; the panel's inline scripts would be blocked if it were enforced |
| F6-002 | Informational | open | A damaged database file stops start-up with a raw exception trace and no operator hint |
| F6-003 | Informational | open | srcdoc-polyfill logs a console error for every message view |
| F6-004 | Informational | open | The IMAP library has a single automated test |

**F6-001** (web/headers): Observed in the browser console during the UI tests ('Executing inline script violates ... script-src self blob: ... The policy is report-only'). Known open item from rounds 4 and 5 (RA-009); enforcing needs hashes/nonces for the two inline scripts in index.html. No exploit; defence in depth only.

**F6-002** (database): DB-CORRUPT: on a truncated copy the process exits (no hang, original untouched) and logs 'Hosting failed to start ... SQLite Error 11: database disk image is malformed' followed by a stack trace. Behaviour is safe; a one-line message naming the file and the restore-from-backup step would help operators.

**F6-003** (web/client): '[srcdoc-polyfill] Polyfill may not function in the presence of the sandbox attribute'. Library noise in modern browsers; no functional effect. Filtered in the UI test.

**F6-004** (imap): imapserver/New.LumiSoft.Net.Tests runs 1 test. IMAP behaviour is covered end to end by the application's xUnit tests, pentest.py (isolation, search oracle, TLS) and the new IMAP-FLOW check, but protocol-level unit coverage is thin.

## D. Performance (measured on a GitHub-hosted runner, bounded load)
- api_latency_ms: {"list": {"p50": 11, "p95": 16, "max": 16}, "list_sorted": {"p50": 11, "p95": 15, "max": 15}, "search": {"p50": 14, "p95": 16, "max": 19}, "counts": {"p50": 19, "p95": 21, "max": 23}, "server": {"p50": 1, "p95": 3, "max": 7}, "me": {"p50": 1, "p95": 1, "max": 2}}
- api_parallel_list_ms_p95: 126
- messages_in_inbox_at_end: 1465
- panel_index_ms: 5
- server_cpu_seconds_start: 20.89
- server_cpu_seconds_total: 53.5
- server_rss_mib_end: 388.6
- server_rss_mib_start: 403.7
- smtp_latency_ms_p50: 32
- smtp_latency_ms_p95: 347
- smtp_messages: 400
- smtp_stored: 400
- smtp_throughput_msg_s: 68.5
- soak_iterations: 986
- soak_rss_mib_samples: [427.2, 432.2, 433.7, 426.7, 432.0, 435.2, 406.4, 402.4, 393.9, 403.8, 388.0, 392.0, 390.6, 389.6, 391.5, 390.6, 388.6, 387.1, 385.1, 384.4, 387.5, 387.5, 391.4, 390.3, 388.8, 392.9, 388.4, 387.1, 387.4, 387.2, 388.7, 390.8, 387.3, 390.9, 389.2, 390.7, 390.8, 390.8, 390.2, 388.6, 387.1, 390.9, 390.6, 394.0, 391.5, 394.2, 392.6, 391.6, 392.5]

## E. Regression of earlier findings (audits 1-5)
Pentest checks of the `security` workflow read for this commit: 220.

| Finding | Severity | Fix status | Regression result | Evidence |
|---|---|---|---|---|
| SA-001 | Medium | fixed | PASS | ERR-DISCLOSURE=PASS (x1), ID-TAMPER=PASS (x7), MALFORMED-JSON=PASS (x1) |
| SA-002 | Medium | fixed | PASS | HDR-FRAME=PASS (x1), HDR-REFERRER=PASS (x1) |
| SA-003 | Low | fixed | xUnit only | BaselineResponsePolicyTests |
| SA-004 | Medium | fixed | PASS | SMTP-CONN-LIMIT=PASS (x1), SMTP-RCPT-LIMIT=PASS (x1) |
| SA-005 | Low | fixed | xUnit only | BaselineResponsePolicyTests |
| SA-006 | Low | fixed | no automated retest | - |
| SA-007 | Low | fixed | PASS | ATTACH-DISPOSITION=PASS (x1) |
| SA-008 | Medium | fixed (report-only) | xUnit only | PanelContentSecurityPolicyTests |
| SA-009 | Medium | fixed | no automated retest | - |
| SA-010 | Medium | fixed | PASS | SMTP-SIZE-DECLARED=PASS (x1) |
| SA-011 | Medium | fixed | PASS | IMAP-CONN-LIMIT=PASS (x1), POP3-CONN-LIMIT=PASS (x1), POP3-LONG-LINE=PASS (x1) |
| SA-012 | Low | fixed | PASS | EXPORT-EML=PASS (x1), EXPORT-MSG=PASS (x1) |
| RA-001 | Medium | fixed | PASS | BCC-RULE-DRAFT=PASS (x1) |
| RA-002 | Medium | fixed | PASS | BCC-RULE-ORACLE=PASS (x1) |
| RA-003 | Medium | fixed | PASS | BCC-IMAP-SEARCH=PASS (x1) |
| RA-004 | Low | fixed | PASS | SMTP-SMUGGLING=PASS (x1) |
| RA-005 | Medium | fixed | no automated retest | - |
| RA-006 | Low | fixed | no automated retest | - |
| RA-007 | Low | accepted by the owner 2026-12-17 (lock kept for all accounts | PASS | BRUTE-FORCE=PASS (x1) |
| RA-008 | Low | fixed (passkey requirement and SSO-only switch both apply to | xUnit only | MailPasskeyOAuth2Tests |
| R3-001 | High | fixed | PASS | R3-001-EXPORT-DISABLED=PASS (x1), R3-001-EXPORT-REVOKE=PASS (x1) |
| R3-002 | Medium | fixed | PASS | R3-MIME-NO-5XX=PASS (x1) |
| R4-001 | Medium | fixed | PASS | R4-001-SHARED-DELETE=PASS (x1), R4-001-SHARED-TRASH=PASS (x1) |
| R4-CI-001 | Medium | fixed | no automated retest | - |
| R4-CI-002 | Low | fixed | no automated retest | - |
| R4-CI-003 | Low | fixed | no automated retest | - |
| R4-CI-004 | Low | accepted | no automated retest | - |
| R4-P01 | Low | open | no automated retest | - |
| R4-P02 | Low | open | no automated retest | - |
| R4-002 | Low | fixed | PASS | R4-008-FORM-KEY=PASS (x1) |
| R5-001 | Medium | fixed | PASS | R5-001-HUB-VALID-STAYS=PASS (x1) |
| R5-002 | Medium | fixed | PASS | R5-002-HUB-ORIGIN=PASS (x1) |
| R5-006 | Low | fixed (default on since owner decision; administrator can sw | no automated retest | - |
| R5-007 | High | fixed | no automated retest | - |
| R5-008 | Low | fixed | no automated retest | - |
| R5-009 | Medium | fixed | no automated retest | - |

## F. Other workflows for the same commit
| Workflow | Status | Conclusion | Link |
|---|---|---|---|
| security | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50197643641 |
| security-audit-round-5 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50197643774 |
| fork - Windows package (win-x64) | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50197643495 |

## G. Unresolved issues and what was NOT tested
- Microsoft Entra ID sign-in against a real tenant (R4-P01/R4-P02 remain open): needs a tenant, not reachable in CI.
- Outlook opening of exported PST/MSG files: libpff reads the PST in CI, but Outlook itself is not available.
- Windows service, MSI installer and Windows-only behaviour: verified only by the 'fork - Windows package' workflow (success on this commit), not re-tested by this stage's Linux job.
- SMTP relay to an external server (needs a real target); relay rule logic is covered by xUnit tests in the unit-tests job.
- SignalR real-time notifications are covered only by security checks (origin, revalidation); there is no functional UI test of a live new-message push.
- Findings without a pentest check id (SA-006, SA-009, RA-005, RA-006, R4-CI-*, R5-006..R5-009) were not re-run individually by this stage; their dedicated jobs (container smoke test, memory load, TLS mail, image scan in security-audit-round-5) concluded success on this commit, but a per-finding mapping is not machine-verified.
- Load was deliberately small (400 messages, 8 parallel clients, 90 s soak, 768 MiB heap cap) to protect shared runners; it is not a capacity test and a long-duration (hours) soak was not run.
- Only Chromium was used for browser tests; Firefox, WebKit and real mobile devices were not tested.
- The IMAP library test project contains one test; the application's own IMAP behaviour is covered by xUnit tests, pentest checks and the IMAP-FLOW / TLS checks.
- No production data was touched: all tests used throw-away instances with synthetic data.
- Open finding F6-001 (Low): Content-Security-Policy is Report-Only; the panel's inline scripts would be blocked if it were enforced
- Open finding F6-002 (Informational): A damaged database file stops start-up with a raw exception trace and no operator hint
- Open finding F6-003 (Informational): srcdoc-polyfill logs a console error for every message view
- Open finding F6-004 (Informational): The IMAP library has a single automated test

## H. Final verdict: PASS WITH WARNINGS
PASS = nothing open; PASS WITH WARNINGS = no failed test and no open Critical/High/Medium, but open Low/Informational items or untested areas listed in G; FAIL = a failed test or open Critical/High; INCOMPLETE = a test did not run.

## All tests
| Result | ID | Module | Name | Seconds | Evidence |
|---|---|---|---|---|---|
| PASS | SMTP-BASIC | smtp | Plain text message is received and listed | 0.783 | 1 message(s) |
| PASS | SMTP-UTF8 | smtp | Polish characters (UTF-8) survive storage, search, HTML and plain-text view | 0.222 | subject='Zażółć gęślą jaźń ĄĆĘŁŃÓŚŹŻ' html=200 plain=200 |
| PASS | SMTP-MULTI-RCPT | smtp | Message with several recipients (incl. BCC) is stored | 0.125 | 1 stored entr(ies), to=['u6@test.local', 'other1@test.local', 'other2@test.local', 'bcc@test.local'] |
| PASS | SMTP-ATTACH | smtp | Attachments (also non-ASCII file name) round-trip byte-for-byte | 0.143 | download HTTP 200, 300000 bytes, filename='rapor-żółć.bin' |
| PASS | MSG-DOWNLOAD | messages | Original .eml download | 0.014 | HTTP 200, 411294 bytes |
| PASS | SMTP-HTML | smtp | HTML-only message is shown and sanitised | 0.021 | HTTP 200 |
| PASS | SMTP-LARGE-OK | smtp | Message within the size limit (~1.4 MB) is accepted | 0.23 | 1 MB attachment stored |
| PASS | SMTP-TOO-LARGE | smtp | Message above MaxMessageSize is refused and not stored | 2.105 | refused: SMTPSenderRefused(552, b'Message exceeds fixes size limit', 'sender@test.local') |
| PASS | SMTP-BAD-CMD | smtp | Invalid / out-of-order commands answered with 5xx; session ends with 221 or a server-side close | 0.968 | codes=['220', '250', '250', '250', '250', '250', '250', '500', '501', '503', '503'], closed_by_server=True |
| PASS | SMTP-LONG-LINE | smtp | Over-long command line does not crash the session | 0.337 | codes=['220', '250', '250', '250', '250', '250', '250'], server alive HTTP 200 |
| PASS | SMTP-ABORT | smtp | Connection dropped in the middle of DATA leaves no message and does not harm the server | 2.919 | server still answers: HTTP 200; partial message not stored |
| PASS | SMTP-CONCURRENT | smtp | 60 messages over 20 parallel connections are all stored, none duplicated or lost | 2.388 | sent 60, stored 60 |
| PASS | SMTP-IDLE | smtp | Idle connections do not block new clients | 0.063 | 10 idle connections open, new message still accepted |
| PASS | SMTP-MIME-NESTED | smtp | 300-level nested multipart: handled (stored and viewable, or refused), server stays healthy | 0.102 | accepted; views=[200, 404, 200, 200, 200, 200, 200]; server HTTP 200 |
| PASS | SMTP-MIME-BAD-CHARSET | smtp | Unknown charset / broken base64 / bad encoded-word: no crash, no 5xx on any view | 0.026 | accepted; views=[200, 404, 200, 200, 200, 200, 200] |
| PASS | SMTP-8BIT | smtp | Undeclared 8-bit / invalid UTF-8 body: stored and viewable or refused, never 5xx | 0.094 | accepted; views=[200, 404, 200, 200, 200, 200, 200] |
| PASS | SMTP-MIME-ODD-HEADERS | smtp | Duplicate / 9 kB / invalid headers, multipart without boundary: no crash, no 5xx | 0.022 | accepted; views=[200, 404, 404, 200, 200, 200, 200] |
| PASS | SMTP-EMPTY | smtp | Empty message body (no headers) does not break listing | 0.015 | accepted; list HTTP 200 |
| PASS | SMTP-RCPT-LIMIT | smtp | 600 RCPT TO in one transaction is limited (MaxRecipientsPerMessage) instead of accepted without bound | 6.155 | 610 replies, limiting reply seen=True, server HTTP 200 |
| PASS | AUTHZ-NO-PERMISSION | authz | A user without delete/mark-read permission is refused on every destructive message operation (403) and nothing is deleted | 0.018 | statuses={'delete': 403, 'deleteAll': 403, 'bulkDelete': 403, 'markRead': 403, 'bulkMarkRead': 403, 'markAllRead': 403}, message still present=True |
| PASS | AUTHZ-DELETE-ALL-SCOPE | authz | 'Delete all' by a permitted user removes only messages inside the user's own ACL scope | 0.856 | delete-all as scoped user: HTTP 200; own 3->0; total 75->72 (only own scope removed) |
| PASS | MSG-SORT-PAGE | messages | Sorting and paging are consistent (no overlap, correct order, correct counts) | 0.011 | rows=72 pages=15 |
| PASS | MSG-BOUNDS | messages | Boundary / invalid list parameters give 200 or 400 and never 5xx or a stack trace | 0.023 | [('pageSize=0', 400), ('pageSize=-1', 400), ('pageSize=100000', 400), ('page=0', 400), ('page=-3', 400), ('page=99999999', 200), ('sortColumn=nope', 400), ('sor |
| PASS | MSG-SEARCH-INJECT | messages | Search input with SQL / wildcard / template metacharacters is handled safely | 0.024 | bad=[]; table intact rows=72 |
| PASS | MSG-MARKREAD | messages | Mark as read and counters answer consistently | 0.106 | markRead=200, counts=200 |
| PASS | MSG-DELETE | messages | Delete removes the message (404 afterwards); repeated delete does not fail with 5xx | 0.404 | delete=200, then get=404, repeated delete=404 |
| PASS | MSG-BAD-ID | messages | Malformed / unknown message ids -> 400/404 | 0.007 | [('/api/messages/not-a-guid', 400), ('/api/messages/00000000-0000-0000-0000-000000000000', 404), ('/api/messages/00000000-0000-0000-0000-000000000000/html', 404 |
| PASS | MSG-USER-SCOPE | acl | A plain user sees only messages matching own ACL rule (and does see those) | 0.019 | user sees 72 messages (rule u6@test.local), CONC=60 |
| PASS | MSG-IMPORT | import | Import of an .eml via PUT /api/messages | 0.024 | HTTP 200 |
| PASS | EXPORT-CSV-E2E | export | CSV export completes and contains stored messages incl. Polish subject | 1.091 | status=Completed download=200 14988 bytes |
| PASS | FOLDERS-CRUD | folders | User folders: create nested (Polish name), move a message in, rename, delete; another account cannot touch them | 0.14 | create=200/200, tree=['Inbox', 'Drafts', 'Sent Items', 'Deleted Items', 'Junk Email', 'Archive', 'Projekty żółć', 'Projekty żółć/Alfa'], move=200, in folder=1,  |
| PASS | RULES-APPLY | mail-rules | A user mail rule moves a matching incoming message into the folder; invalid rule refused; foreign account cannot delete it | 1.867 | rule create=200, invalid rule=400, delivered into RuleBox=True, foreign delete=404 |
| PASS | AUDIT-LOG | audit | Audit log records administrative actions, can be exported, and never contains a password | 0.079 | audit total=22, export HTTP 200 (6309 bytes), user password in audit text=False |
| PASS | IMAP-FLOW | imap | IMAP: login as user, SELECT, SEARCH by subject, FETCH RFC822 (own scope) | 0.661 | login=OK, select=OK ([b'71']), ascii search=OK [b'67'], utf8 search=OK [b'1'], fetch 683 bytes |
| PASS | POP3-FLOW | pop3 | POP3: login as user, STAT, RETR (own scope) | 0.46 | STAT=71 messages / 1820802 bytes, RETR 1 -> 681 octets |
| PASS | AUTH-BAD-LOGIN | auth | Invalid / malformed login bodies never succeed and never 5xx | 0.408 | statuses=[400, 401, 401, 401, 400, 400] |
| PASS | AUTH-SESSION | auth | Login -> reload (me) -> logout -> access refused -> login again | 0.12 | login=200, me=200, after logout=401, relogin=200/200 |
| PASS | AUTH-FIXATION | auth | Session fixation: auth cookie is issued only after login | 0.046 | auth cookie issued fresh on login |
| PASS | AUTH-SESSIONS-LIST | auth | SMTP session list: administrator allowed, plain user refused | 0.012 | SMTP session list: admin HTTP 200, plain user HTTP 403 |
| PASS | API-SWEEP-ANON | api | Every non-anonymous endpoint in the inventory refuses an anonymous caller | 0.069 | 159 protected endpoints probed anonymously; unexpected: [] |
| PASS | API-SWEEP-USER | api | Every /api/admin/* endpoint refuses a plain user (403/401) | 0.058 | 69 admin endpoints probed as plain user; not refused: [] |
| PASS | API-SWEEP-ADMIN-MALFORMED | api | Malformed bodies / ids on every endpoint (as admin) never yield 5xx or stack traces | 2.436 | 574 malformed requests as admin; 5xx/stack traces: [] |
| PASS | API-TOKEN | api | API token of a plain user reads own scope; admin API and token self-service refused | 0.181 | read=200, admin=401, token-creates-token=401 |
| PASS | API-HEADERS | api | Security headers present (nosniff, CSP / report-only) | 0.004 | api headers missing=[]; ui status=200, csp=True |
| PASS | API-BRUTEFORCE | api | Repeated bad logins lock the account: the correct password is refused afterwards (no 5xx) | 0.394 | 25 bad attempts -> last statuses [401, 401, 401]; correct password while locked -> HTTP 401 |
| PASS | DB-INTEGRITY | database | SQLite integrity_check, foreign keys, orphan rows, API/DB message count, migrations applied | 0.008 | integrity=[('ok',)], fk_violations=0, orphan rows=0 {}, messages(db)=74, inbox(api)=74, indexes=80, migrations=47 |
| PASS | DB-CONCURRENCY | database | Parallel SMTP writes, searches and deletes: no 5xx, server healthy | 1.21 | 5xx during parallel write/read/delete: [] |
| PASS | PERF-SMTP | performance | SMTP intake: stepwise parallelism 4 then 8, all stored, p95 < 3 s | 5.853 | 400 msgs in 5.8s = 68.5/s, p95=347 ms, stored=400 |
| PASS | PERF-API | performance | API latency (30 sequential calls each; p95 < 2 s) with the stored data | 1.792 | {"list": {"p50": 11, "p95": 16, "max": 16}, "list_sorted": {"p50": 11, "p95": 15, "max": 15}, "search": {"p50": 14, "p95": 16, "max": 19}, "counts": {"p50": 19, |
| PASS | PERF-API-PARALLEL | performance | 16 parallel clients listing messages: all 200 | 0.889 | 160 list calls over 16 threads: p95=126 ms, statuses={200} |
| PASS | PERF-PANEL-LOAD | performance | Panel entry page and branding load | 0.005 | index+branding in 5 ms |
| PASS | PERF-SOAK | performance | Soak 90 s (SMTP + API in a loop): no errors, bounded memory growth | 90.044 | 986 iterations in 90s, 5xx=0, RSS first/last=[427.2]/[392.5] MiB |
| PASS | DB-RESTART | database | Messages and accounts persist across a restart (same count) | 0.0 | login=200, before=1465, after=1465 |
| PASS | DB-RESTART-SEARCH | database | Search works after restart (Polish term) | 0.0 | rows=1 |
| PASS | DB-CORRUPT | database | Damaged (truncated) database copy: start-up fails or runs, never hangs, and the log names the problem | 1 | state=exited; explained_in_log=True; last log: 'IEnumerable`1 args, Boolean isDesktopApp, Action`1 fixedOptions) in /home/runner/work/Huherko-FakeSMTP/Huherko-F |
| PASS | UI-LOGIN-BAD | ui-auth | Wrong password shows an error and stays on the login page | 0.283 | http://127.0.0.1:5098/#/login |
| PASS | UI-LOGIN | ui-auth | Administrator signs in and sees the message list | 0.694 | 60 rows |
| PASS | UI-RELOAD | ui-auth | Reload keeps the session (still signed in, list shown) | 0.482 | http://127.0.0.1:5098/#/ |
| PASS | UI-SEARCH | ui-messages | Search narrows the list (Polish term) and clearing restores it | 3.031 | filtered=31, all=60 |
| PASS | UI-SORT | ui-messages | Clicking the Subject header sorts the list | 2.555 | first=	
12/18/2026, 1:03:54 AM
	
odd@test.local
	
u6@test.local
	
	
	//	
12/18/2026, 1 second=	
12/18/2026, 1:03:45 AM
	
sender@test.local
	
u6@test.local
	
	
Z |
| PASS | UI-OPEN-MESSAGE | ui-messages | Opening a message shows its content pane | 2.152 | http://127.0.0.1:5098/#/messages/mailbox/Default/folder/Inbox/message/470338d6-d866-4bb2-bf80-e7a38be024c0 |
| PASS | UI-ADMIN-VIEWS | ui-admin | All 19 administrator views render (no blank page, no 5xx, no uncaught error) | 9.707 | ok |
| PASS | UI-API-BROWSER | ui-admin | API Browser page loads and lists operations | 0.069 | Version: 3.3.0-dev+684cdee36aadbc74d442bdc788248e089bd367da SMTP server listening on port 2526 External relay: OFF Set |
| PASS | UI-LOGOUT | ui-auth | Logout ends the session (protected route redirects to login) | 1.529 | logout HTTP 200, now at http://127.0.0.1:5098/#/login?redirect=%2Fusers |
| PASS | UI-USER-LOGIN | ui-auth | Plain user signs in | 0.409 | http://127.0.0.1:5098/#/ |
| PASS | UI-USER-NO-ADMIN | ui-authz | Plain user gets no administrator content on admin routes and no admin API data | 8.499 | leaks=, /api/admin/users=403 |
| PASS | UI-USER-API-BROWSER | ui-authz | Operations offered by the API Browser are refused by the server for a user without permissions (read-only account) | 0.463 | GET /api/admin/users=403, GET /api/admin/audit=403, GET /api/admin/listeners=403, DELETE /api/messages/*=403, POST /api/messages/markAllRead=403 |
| PASS | UI-RESPONSIVE-PHONE | ui-responsive | phone 375x667: no horizontal page overflow on login and message list | 1.471 | overflow px: login=0, list=0 |
| PASS | UI-RESPONSIVE-TABLET | ui-responsive | tablet 768x1024: no horizontal page overflow on login and message list | 1.482 | overflow px: login=0, list=0 |
| PASS | UI-RESPONSIVE-LAPTOP | ui-responsive | laptop 1280x720: no horizontal page overflow on login and message list | 1.507 | overflow px: login=0, list=0 |
| PASS | UI-NO-5XX | ui-health | No HTTP 5xx and no uncaught browser errors seen during all UI tests | 0 | {"serverErrors":[],"consoleErrors":[]} |
| PASS | UNIT-IMAPSERVER | imapserver | xUnit suite imapserver.trx | 0 | total=1 executed=1 passed=1 failed=0 |
| PASS | UNIT-SMTPSERVER | smtpserver | xUnit suite smtpserver.trx | 0 | total=249 executed=248 passed=248 failed=0 |
