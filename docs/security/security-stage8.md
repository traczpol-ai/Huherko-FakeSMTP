# Huherko-FakeSMTP security stage 8 - verdict: PASS WITH WARNINGS

Commit `1fb4dd1059f60f362262abbfb5116ef02dc8991e`, event `pull_request`, workflow run 50301803220.

## A. Summary
- Tests run by this workflow: 28; PASS 28, FAIL 0, SKIPPED 0, INCOMPLETE 0.
- Open findings: Critical 0, High 0, Medium 0, Low 1, Informational 1. Fixed in this stage: 4.
- Job results: tests=success, siblings=success.

## B. Tested modules
| Module | Tests | Status |
|---|---|---|
| Web API: messages, attachments, exports (isolation) | 4 | PASS |
| Web API: admin surface, server settings | 2 | PASS |
| Authentication, sessions, tokens | 7 | PASS |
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
| S8-005 | Low | open | api | No per-request rate limit on the API: 600 authenticated requests in a row were all answered (no HTTP 429); the only throttle is the account lock after failed sign-ins |
| S8-006 | Informational | open | imap | BODYSTRUCTURE of a message whose Content-Type cannot be parsed (for example 'Content-Type: tain') is answered with a tagged NO |

**S8-001**: Found by test_session_stress_concurrent_login_logout (8 threads x 25 cycles): 5 of 400 login requests failed with HTTP 500. Cause: PruneAsync loaded the stale session rows and deleted them with SaveChanges; two requests deleted the same rows and the second got 0 affected rows. Fix: set-based ExecuteDelete in PruneAsync, DbUpdateConcurrencyException handled in Validate/Revoke/RevokeAll. Regression: WebSessionTests.Create_PrunesRevokedAndIdleSessions_SetBased_KeepsLiveOnes and the stress test (400/400 OK after the fix). Availability only: no data exposure, no authorization bypass.

**S8-002**: Found by the hostile MIME corpus read through IMAP: the MIME parser threw ArgumentException, the exception escaped the FETCH event and the client waited until its own timeout (the connection stays open and occupies a session slot). Any mail can be sent by anybody who can reach the SMTP port, so one message makes the mailbox unreadable over IMAP for that message and hangs clients that fetch it. Fix: a multipart without boundary is kept as an opaque body (MIME_b_Provider), a parse failure in FETCH falls back to a plain text body, and an exception while processing a command now ends with a tagged NO (IMAP_Session.ProcessCmd). Regression: MimeParsingRobustnessTests (4 cases red before the fix, green after), corpus test with IMAP and POP3 read paths.

**S8-003**: Found by the seeded mutation fuzz with IMAP FETCH as an oracle (imaplib reported 'unexpected response'): header values such as a folded charset parameter put CR LF inside a quoted string, a value like "a" NIL "b" was passed through TextUtils.QuoteString unescaped because it starts and ends with a quote, and the generic error line echoed the exception text (which contains header values) as '* BAD Internal server error: ...'. A message author could therefore break or shape the FETCH response of the reader's IMAP client. Fix: all values in BODYSTRUCTURE go through QuoteString, QuoteString removes CR/LF and only passes through a value that really is one quoted string, status response text is single-line, the error text is no longer sent to the client. Regression: QuoteStringTests, ImapResponseInjectionTests, corpus entries ct-param-folded and ct-quote-injection, two fuzz seeds x 150 s clean after the fix (3 reproducing samples before it).

**S8-004**: Fingerprinting aid only. Fix: Kestrel AddServerHeader=false. Checked by test_security_headers_on_panel_pages.

**S8-005**: Owner decision RA-007 (round 4): lock after 5 failed attempts for 5 minutes, no per-IP limit; the panel is meant for a closed test network. 600 sequential requests produced 0 errors and no 5xx, so the server stays up; nothing was changed. Recommendation: reverse proxy rate limiting when the panel is exposed beyond a trusted network.

**S8-006**: The message stays readable through the web panel, BODY[] and POP3; only the structure items of that message are refused. Chosen over silently inventing a structure.

## D. Results by area
| Area | PASS | FAIL | SKIPPED | INCOMPLETE | Seconds |
|---|---|---|---|---|---|
| authz | 6 | 0 | 0 | 0 | 24.4 |
| fuzz | 3 | 0 | 0 | 0 | 117.2 |
| integrity | 2 | 0 | 0 | 0 | 11.3 |
| ratelimit | 1 | 0 | 0 | 0 | 1.9 |
| resilience | 6 | 0 | 0 | 0 | 58.5 |
| session | 3 | 0 | 0 | 0 | 7.1 |
| smtp | 1 | 0 | 0 | 0 | 3.9 |
| ui | 6 | 0 | 0 | 0 | 19.4 |

## E. Measured facts (load, fuzz, integrity, failure injection)
- concurrent_authz: 6 users x 20 s, 8694 authorised requests, 0 cross-user leaks, 0 HTTP 5xx
- corpus: cases=41 accepted=39 rejected=['long-header-1MB', 'encoded-word-bomb'] imap_fetched=41
- diskfull: limit=682480 acked=4 refused=56 process_died=False
- fuzz: seed=20261218 seconds=90 cases=520 accepted=476
- memory: heap_limit=320MiB parallel=12x8MB ok=6 results=['ok', 'ok', 'SMTPDataError', 'ok', 'SMTPServerDisconnected', 'SMTPServerDisconnected', 'SMTPServerDisconnected', 'ok', 'SMTPServerDisconnected', 'ok', 'SMTPDataError', 'ok']
- ratelimit: requests=600 http429=0 fails=[401, 401, 401, 401, 401, 401, 401, 401, 401, 401, 401, 401] correct_pw_after_lock=401

Heavy fuzz job (isolated runner, several seeds, 15+ minutes each): not part of this run (manual/weekly, needs the `perf` runner) - INCOMPLETE for long-duration fuzzing; the bounded 90 s run per pull request is reported above.

## F. Regression and other workflows for the same commit (GitHub Actions run ids)
| Workflow | Run id | Status | Conclusion | Link |
|---|---|---|---|---|
| security (attempt 2; attempt 1 failed only at the ZAP start-up step "ZAP produced no result file", the known flake, all 1fb4dd10 pentest checks passed) | 50301803200 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50301803200 |
| security-audit-round-5 | 50301803337 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50301803337 |
| QA - functional tests | 50301803294 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50301803294 |
| audit-stage6 | 50301803287 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50301803287 |
| fork - Windows package (win-x64) (run on the push of the same SHA) | 50301794957 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50301794957 |
| security-stage8 (this run) | 50301803220 | completed | success | https://github.com/traczpol-ai/Huherko-FakeSMTP/actions/runs/50301803220 |

## G. Unresolved issues and what was NOT tested
- Windows service, MSI installer and Desktop application (Windows-only; covered by the Windows workflow and Pester, not runnable on Linux runners).
- A real Entra ID tenant, a WebAuthn authenticator and opening PST/MSG in Outlook (need external systems or a person).
- Full disk was simulated with a per-process file size limit (RLIMIT_FSIZE) because a real full device needs root and a loop mount; the effect on the application (failed writes, SIGXFSZ) is the same, device-level behaviour is not covered.
- Loss of the database connection was simulated by locking the file (stage 7 test_recovery) and by moving the data directory away; an external database server is not used by the product.
- Memory limit was set with the .NET heap hard limit (320 MiB), not with a cgroup; the cgroup case is covered by the round 5 workflow (768 MiB container).
- Long soak (hours) and k6 load phases are in qa-performance.yml (dedicated runner, manual/weekly); this stage did not repeat them. The heavy fuzz job of this workflow needs the dedicated `perf` runner and was not run by this change.
- Distributed denial of service and network-level attacks are out of scope for a single-process test.
- Open finding S8-005 (Low): No per-request rate limit on the API: 600 authenticated requests in a row were all answered (no HTTP 429); the only throttle is the account lock after failed sign-ins
- Open finding S8-006 (Informational): BODYSTRUCTURE of a message whose Content-Type cannot be parsed (for example 'Content-Type: tain') is answered with a tagged NO

## H. Residual risk and verdict: PASS WITH WARNINGS
PASS = nothing open; PASS WITH WARNINGS = no failed test and no open Critical/High, but open Medium/Low/Informational items or sibling workflows that did not succeed; FAIL = a failed test or an open Critical/High finding; INCOMPLETE = a required result is missing or a test did not run.
Residual risk: no open Critical or High finding (0/0); open Medium 0, Low 1, Informational 1. The remaining risk is concentrated in the areas listed in G (Windows-only parts, external identity providers, distributed attacks, no API rate limit).

## All tests
| Result | Area | Test | Seconds | Detail |
|---|---|---|---|---|
| PASS | authz | test_user_isolation_all_read_paths | 2.63 |  |
| PASS | authz | test_concurrent_authorization_many_users_no_cross_leak | 21.36 |  |
| PASS | authz | test_permission_change_takes_effect_during_active_session | 0.18 |  |
| PASS | authz | test_admin_surface_closed_for_user_and_anonymous | 0.09 |  |
| PASS | authz | test_server_settings_view_hides_secrets_from_plain_user | 0.03 |  |
| PASS | authz | test_invalid_expired_and_revoked_tokens | 0.12 |  |
| PASS | session | test_session_stress_concurrent_login_logout | 6.33 |  |
| PASS | session | test_idle_session_expiry_and_revocation_in_database | 0.38 |  |
| PASS | session | test_token_renewal_and_parallel_token_use | 0.43 |  |
| PASS | ratelimit | test_api_request_series_and_login_throttle | 1.85 |  |
| PASS | integrity | test_concurrent_delivery_bytes_and_hashes_survive_storage_api_and_exports | 8.67 |  |
| PASS | integrity | test_concurrent_delete_deliver_read_loses_nothing_and_deletion_is_real | 2.57 |  |
| PASS | smtp | test_smtp_resource_protection_many_connections_sizes_and_limits | 3.91 |  |
| PASS | resilience | test_restart_keeps_permissions_tokens_and_disabled_state | 4.75 |  |
| PASS | resilience | test_disk_full_simulated_with_file_size_limit_then_recovery | 12.29 |  |
| PASS | resilience | test_data_directory_unavailable_then_restored | 4.15 |  |
| PASS | resilience | test_memory_limited_instance_survives_parallel_large_messages | 11.55 |  |
| PASS | resilience | test_export_interrupted_by_kill_then_clean_restart_and_no_foreign_access | 7.6 |  |
| PASS | resilience | test_smtp_connections_dropped_mid_transfer_leave_no_partial_messages_and_no_leak | 18.11 |  |
| PASS | fuzz | test_hostile_mime_corpus_every_read_path | 17.21 |  |
| PASS | fuzz | test_seeded_mutation_fuzz_time_limited | 95.93 |  |
| PASS | fuzz | test_smtp_command_sequences_and_limits | 4.09 |  |
| PASS | ui | test_hostile_message_never_executes_script_and_never_leaves_origin | 10.22 |  |
| PASS | ui | test_attachment_and_raw_endpoints_cannot_run_script_in_panel_origin | 0.1 |  |
| PASS | ui | test_session_expiry_in_browser_returns_to_login_without_data | 1.07 |  |
| PASS | ui | test_plain_user_cannot_reach_admin_screens_or_foreign_data_by_url | 5.23 |  |
| PASS | ui | test_form_errors_are_shown_without_leaking_internals | 2.8 |  |
| PASS | ui | test_security_headers_on_panel_pages | 0.01 |  |
