# Huherko-FakeSMTP security stage 8 - verdict: PASS WITH WARNINGS

Commit `f5399590f430bc7e0077e315f3501420e6608519`, event `pull_request`, workflow run 50338035972.

## A. Summary
- Tests run by this workflow: 29; PASS 29, FAIL 0, SKIPPED 0, INCOMPLETE 0.
- Open findings: Critical 0, High 0, Medium 0, Low 0, Informational 1. Fixed in this stage: 5.
- Job results: tests=success, siblings=success.

## B. Tested modules
| Module | Tests | Status |
|---|---|---|
| Web API: messages, attachments, exports (isolation) | 4 | PASS |
| Web API: admin surface, server settings | 2 | PASS |
| Authentication, sessions, tokens | 6 | PASS |
| SMTP server (protocol, limits, abuse) | 3 | PASS |
| MIME parsing and message storage | 3 | PASS |
| IMAP / POP3 read paths | 2 | PASS |
| Database and persistence | 5 | PASS |
| Resilience (memory, disk, restart, kill) | 6 | PASS |
| Web UI (browser) | 6 | PASS |

## C. Findings (classification Critical / High / Medium / Low)
| ID | Severity | Status | Module | Title |
|---|---|---|---|---|
| S8-001 | Medium | fixed | web/sessions | Concurrent logins/logouts of the same account answered HTTP 500 (DbUpdateConcurrencyException in WebSessionService) |
| S8-002 | Medium | fixed | imap | IMAP FETCH of a message with a multipart Content-Type without usable boundary (boundary="") never got an answer; any exception in a command left it without a tagged response |
| S8-003 | Medium | fixed | imap | IMAP responses were built from message-controlled text without escaping: BODYSTRUCTURE parameters, content id/description, quoted strings and error texts could contain quotes or line breaks |
| S8-004 | Low | fixed | web/headers | HTTP responses carried 'Server: Kestrel' |
| S8-005 | Low | fixed | api | No per-request rate limit on the API (600 sequential authenticated requests were all answered; the only throttle was the account lock after failed sign-ins) |
| S8-006 | Informational | open | imap | BODYSTRUCTURE of a message whose Content-Type cannot be parsed (for example 'Content-Type: tain') is answered with a tagged NO |

**S8-001**: Found by test_session_stress_concurrent_login_logout (8 threads x 25 cycles): 5 of 400 login requests failed with HTTP 500. Cause: PruneAsync loaded the stale session rows and deleted them with SaveChanges; two requests deleted the same rows and the second got 0 affected rows. Fix: set-based ExecuteDelete in PruneAsync, DbUpdateConcurrencyException handled in Validate/Revoke/RevokeAll. Regression: WebSessionTests.Create_PrunesRevokedAndIdleSessions_SetBased_KeepsLiveOnes and the stress test (400/400 OK after the fix). Availability only: no data exposure, no authorization bypass.

**S8-002**: Found by the hostile MIME corpus read through IMAP: the MIME parser threw ArgumentException, the exception escaped the FETCH event and the client waited until its own timeout (the connection stays open and occupies a session slot). Any mail can be sent by anybody who can reach the SMTP port, so one message makes the mailbox unreadable over IMAP for that message and hangs clients that fetch it. Fix: a multipart without boundary is kept as an opaque body (MIME_b_Provider), a parse failure in FETCH falls back to a plain text body, and an exception while processing a command now ends with a tagged NO (IMAP_Session.ProcessCmd). Regression: MimeParsingRobustnessTests (4 cases red before the fix, green after), corpus test with IMAP and POP3 read paths.

**S8-003**: Found by the seeded mutation fuzz with IMAP FETCH as an oracle (imaplib reported 'unexpected response'): header values such as a folded charset parameter put CR LF inside a quoted string, a value like "a" NIL "b" was passed through TextUtils.QuoteString unescaped because it starts and ends with a quote, and the generic error line echoed the exception text (which contains header values) as '* BAD Internal server error: ...'. A message author could therefore break or shape the FETCH response of the reader's IMAP client. Fix: all values in BODYSTRUCTURE go through QuoteString, QuoteString removes CR/LF and only passes through a value that really is one quoted string, status response text is single-line, the error text is no longer sent to the client. Regression: QuoteStringTests, ImapResponseInjectionTests, corpus entries ct-param-folded and ct-quote-injection, two fuzz seeds x 150 s clean after the fix (3 reproducing samples before it).

**S8-004**: Fingerprinting aid only. Fix: Kestrel AddServerHeader=false. Checked by test_security_headers_on_panel_pages.

**S8-005**: Owner asked for an API limit. Fix: sliding-window limit (1 minute) in ApiRateLimitMiddleware: ApiRateLimitPerMinute per signed-in account (default 1200) and ApiAnonymousRateLimitPerMinute per client address for requests without an identity (default 600), 0 = off, HTTP 429 with Retry-After, other accounts keep their own budget, static files and the hub are not counted, counters live in memory. Tests: ApiRateLimiterTests (5, xUnit) and test_api_rate_limit_429_per_account_per_address_and_recovery (black box, includes recovery after the window). The scanner and load workflows (security, round 3/5, audit-stage6, qa-performance) switch the limit off with SERVEROPTIONS__APIRATELIMITPERMINUTE=0 because they drive the instance far above normal use.

**S8-006**: The message stays readable through the web panel, BODY[] and POP3; only the structure items of that message are refused. Chosen over silently inventing a structure.

## D. Results by area
| Area | PASS | FAIL | SKIPPED | INCOMPLETE | Seconds |
|---|---|---|---|---|---|
| authz | 6 | 0 | 0 | 0 | 24.6 |
| fuzz | 3 | 0 | 0 | 0 | 116.6 |
| integrity | 2 | 0 | 0 | 0 | 10.3 |
| ratelimit | 2 | 0 | 0 | 0 | 137.6 |
| resilience | 6 | 0 | 0 | 0 | 56.1 |
| session | 3 | 0 | 0 | 0 | 8.4 |
| smtp | 1 | 0 | 0 | 0 | 3.5 |
| ui | 6 | 0 | 0 | 0 | 21.1 |

## E. Measured facts (load, fuzz, integrity, failure injection)
- concurrent_authz: 6 users x 20 s, 7217 authorised requests, 0 cross-user leaks, 0 HTTP 5xx
- corpus: cases=41 accepted=39 rejected=['long-header-1MB', 'encoded-word-bomb'] imap_fetched=41
- default_limit: 600 sequential API requests: all HTTP 200 (default 1200/min per account); 12 failed sign-ins then correct password -> HTTP 401
- diskfull: limit=682480 acked=4 refused=56 process_died=False
- fuzz: seed=20261218 seconds=90 cases=560 accepted=513
- memory: heap_limit=320MiB parallel=12x8MB ok=7 results=['ok', 'SMTPDataError', 'ok', 'SMTPServerDisconnected', 'ok', 'ok', 'ok', 'SMTPDataError', 'ok', 'SMTPServerDisconnected', 'ok', 'SMTPDataError']
- rate_limit: limit 60/min per account: 59 x 200 then 21 x 429 (Retry-After present); other account 200; anonymous limit 20/min per address: 20 x 429; recovered after the window

Long fuzz runs (3 seeds x 900 s, run locally on the isolated test container with API rate limits off, NOT on the dedicated runner; 10 720 cases, no crash, hang or leak): [{"fuzz": "seed=20261218 seconds=900 cases=3600 accepted=3297", "failed": 0}, {"fuzz": "seed=31337 seconds=900 cases=3560 accepted=3289", "failed": 0}, {"fuzz": "seed=8675309 seconds=900 cases=3560 accepted=3297", "failed": 0}]

## F. Regression and other workflows for the same commit (GitHub Actions run ids)
| Workflow | Run id | Status | Conclusion | Link |
|---|---|---|---|---|
| security | 50338035943 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50338035943 |
| security-audit-round-5 | 50338035922 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50338035922 |
| QA - functional tests | 50338035971 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50338035971 |
| audit-stage6 | 50338035889 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50338035889 |
| fork - Windows package (win-x64) | 50338025532 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50338025532 |

## G. Unresolved issues and what was NOT tested
- Windows service, MSI installer and Desktop application (Windows-only; covered by the Windows workflow and Pester, not runnable on Linux runners).
- A real Entra ID tenant, a WebAuthn authenticator and opening PST/MSG in Outlook (need external systems or a person).
- Full disk was simulated with a per-process file size limit (RLIMIT_FSIZE) because a real full device needs root and a loop mount; the effect on the application (failed writes, SIGXFSZ) is the same, device-level behaviour is not covered.
- Loss of the database connection was simulated by locking the file (stage 7 test_recovery) and by moving the data directory away; an external database server is not used by the product.
- Memory limit was set with the .NET heap hard limit (320 MiB), not with a cgroup; the cgroup case is covered by the round 5 workflow (768 MiB container).
- Long soak (hours) and k6 load phases are in qa-performance.yml (dedicated runner, manual/weekly); this stage did not repeat them. The heavy fuzz job of this workflow needs the dedicated `perf` runner and was not run there; the same long fuzz (3 seeds x 900 s) was run once locally instead (see the long fuzz line above).
- Distributed denial of service and network-level attacks are out of scope for a single-process test.
- Open finding S8-006 (Informational): BODYSTRUCTURE of a message whose Content-Type cannot be parsed (for example 'Content-Type: tain') is answered with a tagged NO

## H. Residual risk and verdict: PASS WITH WARNINGS
PASS = nothing open; PASS WITH WARNINGS = no failed test and no open Critical/High, but open Medium/Low/Informational items or sibling workflows that did not succeed; FAIL = a failed test or an open Critical/High finding; INCOMPLETE = a required result is missing or a test did not run.
Residual risk: no open Critical or High finding (0/0); open Medium 0, Low 0, Informational 1. The remaining risk is concentrated in the areas listed in G (Windows-only parts, external identity providers, distributed attacks, no API rate limit).

## All tests
| Result | Area | Test | Seconds | Detail |
|---|---|---|---|---|
| PASS | authz | test_user_isolation_all_read_paths | 2.47 |  |
| PASS | authz | test_concurrent_authorization_many_users_no_cross_leak | 21.57 |  |
| PASS | authz | test_permission_change_takes_effect_during_active_session | 0.29 |  |
| PASS | authz | test_admin_surface_closed_for_user_and_anonymous | 0.1 |  |
| PASS | authz | test_server_settings_view_hides_secrets_from_plain_user | 0.03 |  |
| PASS | authz | test_invalid_expired_and_revoked_tokens | 0.11 |  |
| PASS | session | test_session_stress_concurrent_login_logout | 7.44 |  |
| PASS | session | test_idle_session_expiry_and_revocation_in_database | 0.48 |  |
| PASS | session | test_token_renewal_and_parallel_token_use | 0.46 |  |
| PASS | ratelimit | test_default_limit_does_not_disturb_normal_use_and_lockout_still_works | 8.69 |  |
| PASS | ratelimit | test_api_rate_limit_429_per_account_per_address_and_recovery | 128.94 |  |
| PASS | integrity | test_concurrent_delivery_bytes_and_hashes_survive_storage_api_and_exports | 7.96 |  |
| PASS | integrity | test_concurrent_delete_deliver_read_loses_nothing_and_deletion_is_real | 2.35 |  |
| PASS | smtp | test_smtp_resource_protection_many_connections_sizes_and_limits | 3.46 |  |
| PASS | resilience | test_restart_keeps_permissions_tokens_and_disabled_state | 4.72 |  |
| PASS | resilience | test_disk_full_simulated_with_file_size_limit_then_recovery | 12.57 |  |
| PASS | resilience | test_data_directory_unavailable_then_restored | 4.07 |  |
| PASS | resilience | test_memory_limited_instance_survives_parallel_large_messages | 11.51 |  |
| PASS | resilience | test_export_interrupted_by_kill_then_clean_restart_and_no_foreign_access | 6.03 |  |
| PASS | resilience | test_smtp_connections_dropped_mid_transfer_leave_no_partial_messages_and_no_leak | 17.2 |  |
| PASS | fuzz | test_hostile_mime_corpus_every_read_path | 18.18 |  |
| PASS | fuzz | test_seeded_mutation_fuzz_time_limited | 94.25 |  |
| PASS | fuzz | test_smtp_command_sequences_and_limits | 4.08 |  |
| PASS | ui | test_hostile_message_never_executes_script_and_never_leaves_origin | 10.93 |  |
| PASS | ui | test_attachment_and_raw_endpoints_cannot_run_script_in_panel_origin | 0.12 |  |
| PASS | ui | test_session_expiry_in_browser_returns_to_login_without_data | 1.33 |  |
| PASS | ui | test_plain_user_cannot_reach_admin_screens_or_foreign_data_by_url | 5.91 |  |
| PASS | ui | test_form_errors_are_shown_without_leaking_internals | 2.87 |  |
| PASS | ui | test_security_headers_on_panel_pages | 0.01 |  |
