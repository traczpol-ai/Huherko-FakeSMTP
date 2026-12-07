# PROJECT-STATE

> Read this file at the start of every task. Update it briefly after every task and set **exactly one** next task.

## Repository

- Working branch: `feature/multi-user-access-control`
- Remote `upstream`: `https://github.com/rnwood/smtp4dev` (branch `master`)
- Base: commit `efbf4b29` (2026-11-21, "chore(deps): update dependency coverlet.collector to 8.0.1 (#2121)"), `git describe` = `3.17.0-ci20261121105-1-gefbf4b29`, last stable release `3.16.1`
- Remote `origin` (the project's own fork): **not set**, to be added by the owner (later set up: `traczpol-ai/huherko-fakesmtp`)
- Stack: .NET 10 (`net10.0`; later .NET 11, ADR-046), ASP.NET Core, EF Core 10 + SQLite, Vue 3 + Vite + Element Plus, MailKit/MimeKit 4.18 (since O4), Serilog, NSwag

## Code map (a summary for later tasks)

| Area | Files |
|---|---|
| Startup, DI, auth, pipeline | `Huherko.FakeSmtp/Startup.cs`, `Program.cs`, `UserValidationService.cs` |
| Settings | `Server/Settings/ServerOptions.cs`, `RelayOptions.cs`, `UserOptions.cs`, `MailboxOptions.cs`, `appsettings.json`, `Controllers/ServerController.cs` |
| SMTP | `Server/FakeSmtpServer.cs`, `Server/MessageConverter.cs`, `Server/MailboxRouter.cs`, `smtpserver/Rnwood.SmtpServer/` |
| Listeners | `Server/Listeners/ListenerManager.cs` (transactions, state), `ListenerValidator.cs`, `ListenerAddress.cs` (conflicts), `DefaultListeners.cs` (defaults from `ServerOptions`), `ListenerStore.cs`, `Controllers/AdminListenersController.cs`, ClientApp `listeneradmin.vue`, `ApiClient/ListenersController.ts`; hosts: `FakeSmtpServer`, `ImapServer`, `Pop3Server` |
| IMAP/POP3 shared | `Server/MailAccess/MailAccess.cs` (sign-in with a database account, the session's ACL view: `MailIdentity`, `MailView`, `MailAccessResolver`, `MailAuthenticator`) |
| IMAP | `Server/ImapServer.cs`, `Server/Imap/SessionHandler.cs`, `Server/Imap/ImapSearchTranslator.cs`, `imapserver/New.LumiSoft.Net/` |
| POP3 | `Server/Pop3/Pop3Server.cs`, `Server/Pop3/Pop3Access.cs` (maildrop, a view per command), `Server/Pop3/Pop3Security.cs`, `Server/Pop3/CommandHandlers/*.cs` |
| Data | `Data/FakeSmtpDbContext.cs`, `Data/MessagesRepository.cs`, `DbModel/*.cs`, `Migrations/` |
| API | `Controllers/MessagesController.cs`, `SessionsController.cs`, `MailboxesController.cs`, `ServerLogController.cs`, `AdminUsersController.cs`, `AdminAccessRulesController.cs`, `AdminListenersController.cs` |
| Relay | `Server/Settings/RelayOptions.cs` (`Enabled`, `IsExternalDeliveryAllowed`), `Server/Relay/ExternalDeliveryDisabledException.cs`, `FakeSmtpServer.TryRelayMessage`/`Send` |
| Message HTML | `Server/Html/MessageHtmlSanitizer.cs` (sanitization, cid → data:), `Server/Html/ContentSecurityHeaders.cs` (CSP, nosniff, inline types), `MessagesController.GetMessageHtml`/`GetPartContent`, ClientApp `messageviewhtml.vue`, `messagepartpreview.vue` |
| ACL | `Server/Acl/MessageAccessService.cs` (scope), `RecipientVisibility.cs` (hiding envelope recipients, O1), `AccessRuleValueNormalizer.cs`, `AccessRuleAdministrationService.cs` (rules API, preview), `AclAddressNormalizer.cs` |
| Realtime | `Hubs/NotificationsHub.cs` (endpoint), `Hubs/NotificationsSender.cs` (sending per user), `Hubs/ConnectedUsersRegistry.cs` |
| Search | `Server/Search/MessageSearchQuery.cs` (criteria → SQL predicate), `Server/Search/InvalidSearchQueryException.cs` (400) |
| Audit | `Server/Audit/` (`AuditEntry.cs` actions and details without secrets, `AuditLog.cs` writing, `AuditQuery.cs` reading/CSV, `SettingsAuditDiff.cs`, `MessageAudit.cs`), `DbModel/AuditEvent.cs`, `Data/AuditModelConfiguration.cs`, `Controllers/AdminAuditController.cs`, ClientApp `auditlog.vue` |
| Retention, diagnostics | `Server/Retention/Retention.cs` (`RetentionRunner`, a background task), `FakeSmtpServer.TrimMessages`, `Server/Diagnostics/DiagnosticsService.cs`, `Controllers/AdminDiagnosticsController.cs`, ClientApp `diagnostics.vue`, the Retention tab in `settingsdialog.vue` |
| UI | `Huherko.FakeSmtp/ClientApp/src/components/*.vue`, `router.ts`, `ApiClient/` |
| TLS | `Server/CertificateHelper.cs`, `Server/SSCertGenerator.cs` |
| Windows Service | `WindowsServiceManager.cs`, `Program.cs` (`--install-service`, `--service`, `--deployment-info`), `Server/Deployment/DeploymentInfo.cs`, `deploy/windows/` (scripts, module, Pester tests), `.github/workflows/fork-windows-package.yml` |
| Tests | `Huherko.FakeSmtp.Tests/` (Controllers, Data, DBMigrations, Server/Pop3, E2E/{Imap,Pop3,WebUI}), `smtpserver/Rnwood.SmtpServer.Tests/`, `imapserver/New.LumiSoft.Net.Tests/`, `Huherko.FakeSmtp.Desktop.Tests/` (Windows) |

## Stage status

| Stage | Status |
|---|---|
| 0. Analysis and documentation | ✅ Done (documents in `docs/customization/`) |
| 1. Upstream test baseline | ✅ Done 2026-12-03 (`BASELINE.md`) |
| 2. Characterization tests of the security gaps | ✅ Done 2026-12-03 (`Huherko.FakeSmtp.Tests/SecurityGaps/`) |
| 3a. `AppUser`/`Role` entities, migration, hasher | ✅ Done 2026-12-03 |
| 3b. Bootstrap of the first administrator | ✅ Done 2026-12-03 |
| 3c. Web sign-in (cookie), role policies | ✅ Done 2026-12-03 |
| 4. Users and roles: API + admin UI, `AdminOnly`, secrets out of `/api/server` | ✅ Done 2026-12-04 |
| 5a. Denormalizing message fields for the ACL (`EnvelopeFrom`, domains, `MessageRecipient`, backfill) | ✅ Done 2026-12-04 |
| 5b. `LocalEndPoint` in the SMTP library session | ✅ Done together with 5a 2026-12-04 |
| 5c. ACL rules (`AccessRuleGroup`/`AccessRule`) and `MessageAccessService` | ✅ Done 2026-12-04 |
| 6. Wiring the ACL into the message/mailbox/session controllers and SignalR | ✅ Done 2026-12-04 |
| 7. Search with the ACL (basic/advanced), counters | ✅ Done 2026-12-04 |
| 8. IMAP: sign-in from the database, a view per ACL, FETCH/SEARCH through the scope | ✅ Done 2026-12-04 |
| 9. POP3: a real PASS, ACL, deleting | ✅ Done 2026-12-04 |
| 10a. API and UI for access rules (ACL) | ✅ Done 2026-12-04 |
| 10b. Server settings panel, restricting relay/compose, secure defaults (50 MB, Web 127.0.0.1) | ✅ Done 2026-12-04 |
| 10c. Safe HTML rendering (ADR-011) | ✅ Done 2026-12-04 |
| 11a. SMTP listeners: model, validation, `ListenerManager` with rollback, admin API | ✅ Done 2026-12-04 |
| 11b. IMAP/POP3 listeners through `ListenerManager`, listener UI | ✅ Done 2026-12-04 |
| 12. PowerShell scripts, firewall, bootstrap in the installer (`deploy/windows/`), a win-x64 package from CI | ✅ Done 2026-12-04 (the Windows scripts had not been run on Windows, see below) |
| 13. Windows Certificate Store / TLS in the panel | ⏭️ Skipped (owner's decision 2026-12-04) |
| 14. Audit log in the database, retention, diagnostics | ✅ Done 2026-12-04 |
| 15. Full regression + documentation | ✅ Done 2026-12-04 (`docs/`, ADR-035) |
| 16. Branding (UI/text only) | ✅ Done later (ADR-044); this table is the stage-15 state, later work is in the sections below |

## Critical security findings (to fix in later stages)

- ~~POP3 `PASS` accepts any password~~: fixed in stage 9 (ADR-026): POP3 signs in with database accounts, a User sees only the ACL scope, DELE is off by default.
- POP3 without `Pop3TlsMode` and IMAP (no TLS until stage 11) send the account password in clear text; for POP3 TLS + `Pop3SecureConnectionRequired=true` is recommended (works since stage 9).
- ~~`GET /api/server` returns user passwords and `RelayPassword`~~: fixed in stage 4 (ADR-020).
- ~~IMAP `FETCH` fetches a message by ID without checking the mailbox~~: fixed in stage 8 (ADR-025): IMAP signs in with database accounts, a User sees only the ACL scope, FETCH checks every ID in the session's view.
- IMAP has no TLS, so `LOGIN` with the account password goes in clear text (ADR-025); until stage 11 (listeners with TLS) only on a trusted network.
- ~~Web UI/API without sign-in by default~~: fixed in stage 3c (sign-in always required, ADR-019).
- ~~SignalR sends mailbox events to `Clients.All`~~: fixed in stage 6 (ADR-023): message events only to users with the message in scope, a hub with no methods callable by the client.
- ~~No message ACL in Web/API~~: fixed in stage 6 (ADR-023): list, `{id}`, RAW/EML, parts, mailboxes, folders, marking and deleting only within the scope; another person's message = 404. IMAP with ACL since stage 8, POP3 since stage 9.
- The list's To column and the message view show all envelope recipients (also those delivered to other mailboxes, for example BCC); a User with a `RECIPIENT_EMAIL` rule sees the other addressees of the same SMTP transaction (found in stage 7, ADR-024; req. 29). **Fixed later in O1 (ADR-037).**
- Open after stage 15 (proposals O2-O8 in `docs/security-report.md`; all of them were later implemented, see below): API tokens (decision no. 4), SMTP AUTH from `ServerOptions.Users` (plain-text passwords), vulnerable upstream dependencies, default IMAP/POP3 without TLS, no verification of the scripts on a real Windows, no access recovery after losing the administrators, sign-out not invalidating the cookie on the server.
- ~~`NumberOfMessagesToKeep=100` deletes older messages by default~~: fixed in stage 14 (ADR-034): 0 = no limit by default, retention by age/size explicit in the settings and audited.
- ~~HTML `iframe` without `sandbox`; CSS `url()` may load remote resources~~: fixed in stage 10c (ADR-029): a sandbox without scripts, CSP, server-side sanitization, turning it off for the Administrator only.

## Environment / baseline

Details and commands: `BASELINE.md`. A summary (SDK 10.0.115, Node 22.23.5, code = upstream `efbf4b29`):

- Build: OK, 0 errors, 28 warnings.
- `Rnwood.SmtpServer.Tests`: 231 passed / 6 failed / 1 skipped. The 6 red ones are IPv6 and remote connection tests (`ServerTests.Start_CanConnect`, `Start_CanNotConnect`), environmental.
- `Huherko.FakeSmtp.Tests` without E2E: 174 / 1 / 1. The red `MemoryLeakStressTests...QuickCI` only without `--disableipv6`.
- `Huherko.FakeSmtp.Tests` E2E + MemoryLeak (with `FAKESMTP_E2E_ARGS=--disableipv6`): 53 / 0 / 1.
- LumiSoft (`netcoreapp3.1`) and Desktop (Windows): not run.
- `npm run lint`: 3 errors / 34 warnings (the upstream state).
- Rule: every stage must leave these numbers without new red tests and without new lint errors.

## Characterization tests of the gaps (stage 2)

The directory `Huherko.FakeSmtp.Tests/SecurityGaps/`. Every class has `[Trait("Category", "SecurityGapCharacterization")]`, `[Trait("ExpectedToChangeIn", "...")]` and `[Trait("GapRequirement", "...")]`, and every test has the prefix `SecurityGap_`. The tests **pass today on purpose**, because they describe the current, unsafe behaviour. Run: `dotnet test Huherko.FakeSmtp.Tests --filter "Category=SecurityGapCharacterization"`.

**Inversion rule:** the stage that fixes a gap inverts the assertions in the given test (a `DOCELOWO:` ("target") comment at each assertion says how), renames it to describe the target behaviour and changes `Category` to `SecurityGapFixed`. A test that starts failing without a deliberate fix signals a change of behaviour to be explained.

| Class | Gap | Invert in |
|---|---|---|
| `Pop3PassAcceptsAnyPasswordTests` (3 → 4, `SecurityGapFixed`) | POP3 `PASS` accepted a wrong password and an unknown user; after a wrong password `RETR` read the victim's mailbox; now a test on a real in-process POP3 server (a password from `ServerOptions.Users` is rejected too) | ✅ Inverted in stage 9 |
| `ImapFetchIgnoresMailboxTests` (1 → 3, `SecurityGapFixed`) | `Session_Fetch` returned a message from another mailbox by ID alone (`GetAllMessages()`), also for a session without sign-in; the test calls the private handler through reflection, because an IMAP client cannot supply a GUID | ✅ Inverted in stage 8 |
| ~~`ServerApiExposesSecretsTests` (3)~~ → `ServerApiHidesSecretsTests` (12, `SecurityGapFixed`) | `GetServer()` returned `Users[].Password` and `RelayPassword` | ✅ Inverted in stage 4 |
| ~~`SignalRBroadcastsToAllClientsTests` (2)~~ → `SignalRPerUserMessageEventsTests` (7, `SecurityGapFixed`); sessions/log in `SignalRAdministrativeEventsTests` (stage 4) | `NotificationsHub` sent `messageschanged`/`folderschanged` (with the mailbox name) to `Clients.All`, and its public sending methods could be called by any client | ✅ Inverted in stage 6 |
| `HtmlIframeWithoutSandboxTests` (2 → 4, `SecurityGapFixed`) | `<iframe>` in `messageviewhtml.vue` and `messagepartpreview.vue` without `sandbox` (a static test on the `.vue` files); now a sandbox without `allow-scripts`/`allow-same-origin`, an exception only for the PDF preview, no `contentDocument` | ✅ Inverted in stage 10c |

Result after stage 2 (2026-12-03, application code unchanged): the new tests 12/12 green; `Huherko.FakeSmtp.Tests` without E2E 186 / 1 / 1 (baseline 174 + 12 new, the same environmental red `MemoryLeak...QuickCI`); E2E + MemoryLeak with `--disableipv6` 53 / 0 / 1; lint 3 errors / 34 warnings (unchanged). `Rnwood.SmtpServer.Tests` not re-run (the project and its dependencies unchanged).

## User model (stage 3a)

- Entities: `DbModel/AppUser.cs`, `DbModel/Role.cs`, `DbModel/ApiToken.cs`; EF configuration in `Data/IdentityModelConfiguration.cs` (in `FakeSmtpDbContext` one hook-in line + the `DbSet`s: `AppUsers`, `Roles`, `ApiTokens`).
- Migration `20261203230243_AddAppUsersAndRoles`: tables `Roles` (seed `1 Administrator`, `2 User`), `AppUsers` (unique `NormalizedUserName`, FK to the role `RESTRICT`), `ApiTokens` (unique `TokenHash`, cascade with the user). Upstream has no such tables, so there is no schema collision.
- Permissions granted by the admin: `AppUser.CanMarkMessagesRead`, `AppUser.CanDeleteMessages` (default `false`). Enforced in the ACL stages.
- Hasher: `Server/Identity/AppPasswordHasher` (`IAppPasswordHasher`), `PasswordHasher<AppUser>` in the Identity v3 format (PBKDF2). Since stage 3b registered in DI as a singleton. Authentication unchanged.
- The login is normalized by `AppUser.NormalizeUserName` (trim + upper invariant).
- The owner's decisions of 2026-12-03 are recorded in `ARCHITECTURE-DECISIONS.md` ("Resolved owner questions", ADR-017).
- Tests: `Huherko.FakeSmtp.Tests/Identity/` (23: hasher, the model on SQLite after migrations, migration Down/Up).
- Result after stage 3a: build 0 errors; `Huherko.FakeSmtp.Tests` without E2E 210 / 0 / 1 (with `FAKESMTP_E2E_ARGS=--disableipv6`, so `MemoryLeak...QuickCI` is green too); E2E + MemoryLeak 53 / 0 / 1; `SecurityGaps/` unchanged, green. SmtpServer and lint not re-run (no changes in those projects). Logs: `/mnt/project-files/smtp4dev-etap3a/`.
- Note for `dotnet ef`: always build the project before `migrations add/remove --no-build`, otherwise the tool works on the old assembly.

## Administrator bootstrap (stage 3b)

Details and rationale: ADR-018. Files: `DbModel/SystemState.cs`, migration `20261203231800_AddSystemStateBootstrap`, `Server/Identity/{PasswordPolicy,BootstrapTokenStore,AdminBootstrapService,BootstrapTokenInitializer,AdminBootstrapCli}.cs`, `Controllers/SetupController.cs`, hooks in `Startup.cs` (DI + antiforgery), `Program.cs` (CLI mode), `CommandLineParser.cs`/`CommandLineOptions.cs` (`--bootstrap-admin`, `--admin-user`).

- CLI: `smtp4dev --bootstrap-admin --admin-user <login>`, the password and confirmation from stdin (interactively without echo; in a script two lines, for example `printf '%s\n%s\n' "$P" "$P" | smtp4dev --bootstrap-admin --admin-user admin`). A password in an argument is rejected. Exit codes 0/1/2/64.
- Web: `/setup` (under `BasePath`, if set). From this computer through `http://localhost:<port>/setup`; remotely you must paste the token from `<data directory>/bootstrap-token.txt` (the path is in the startup log, the token itself is not). Fields: Administrator Login, Password, Confirm Password (+ Bootstrap Token remotely).
- After the administrator is created: `SystemState.BootstrapCompleted = true`, `/setup` returns 404 for good, the token is invalidated and the file deleted, and the next CLI run ends with code 2.
- No default account and password. Password policy: at least 12 characters, a list of trivial ones, no login in the password.
- **Stage boundary:** there is no Web UI sign-in or session yet; the created administrator gives access to nothing today, and the Web UI/API work like upstream (no sign-in with `WebAuthenticationRequired=false`). Cookie sign-in, `FallbackPolicy` and SignalR/Swagger protection are stage 3c. The `install-service.ps1` from ADR-004 item 1 does not exist in the repo; service installation (`--install-service`) unchanged.
- Tests: `Huherko.FakeSmtp.Tests/Identity/` +65 (`PasswordPolicyTests`, `BootstrapTokenStoreTests`, `AdminBootstrapServiceTests`, `AdminBootstrapCliTests`, `SetupControllerTests`): closing after use and persistence after the admin is deleted, a one-time token, a remote refusal without a token and with a wrong token, a reverse proxy and a foreign `Host` treated as remote, antiforgery, parallel attempts = one admin, the password never in messages.
- Smoke test on a real process (2026-12-03): the CLI creates the admin, the second time code 2, a password in an argument rejected; web: a remote POST without a token/with a wrong token 403, local through `X-Forwarded-For` 403, local without antiforgery 400, remote with a token 200 and the token file deleted, then 404 also after a restart; the token file `0600`; neither the password nor the token appear in the log.
- Result after stage 3b: build 0 errors (no new warnings in the new files); `Huherko.FakeSmtp.Tests` without E2E 275 / 0 / 1 (210 + 65 new, with `FAKESMTP_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 53 / 0 / 1 (unchanged, bootstrap does not block the Web UI); `SecurityGaps/` unchanged, green. SmtpServer and lint not re-run (no changes in those projects and in ClientApp). Logs: `/mnt/project-files/smtp4dev-etap3b/`.

## Web sign-in (stage 3c)

Details and rationale: ADR-019. Files: `Server/Identity/{AccountService,AppAuthentication,CookieAntiforgeryFilter}.cs`, `Controllers/AccountController.cs`, hooks in `Startup.cs` (cookie, policies, CSRF filter, middleware order), `SetupController` (`[IgnoreAntiforgeryToken]`, a link to sign-in after creating the account), SPA: `ClientApp/src/{AccountState.ts,ApiClient/AccountController.ts,components/login.vue}`, `router.ts` (guard), `main.ts` (XSRF + 401), `home.vue` (the "Change password" and "Sign out" menu).

- Sign-in always required, `WebAuthenticationRequired` ignored. The upstream Basic Auth (`ServerOptions.Users`, plain text) is turned off for Web/API.
- Anonymous only: the SPA files (the sign-in page), `GET /api/account/me`, `POST /api/account/login|logout`, `/setup`. The API, Swagger (`/api`, `/api/v1/swagger.json`) and the SignalR hub without a session = 401.
- The cookie `fakesmtp.auth` (`HttpOnly`, `SameSite=Strict`, `Secure` over HTTPS, 8 h sliding); the session is checked in the database on every request (`SecurityStamp`, `IsEnabled`).
- CSRF: the `X-XSRF-TOKEN` header from the `XSRF-TOKEN` cookie for all POST/PUT/PATCH/DELETE with a cookie session and for sign-in.
- Lockout: 5 failed attempts = 15 min; one generic error message.
- Changing your own password (`POST /api/account/change-password`, the view `#/change-password`) and a forced change on `MustChangePassword` (other API = 403): done, because the cost was small. Setting the flag by the admin in stage 4.
- API tokens: **postponed** (they also need issuing/revoking and a UI); a candidate for a separate task after stage 4.
- E2E: `E2E/E2EAuthHelper.cs` creates the administrator through `/setup` (localhost) and signs in Playwright/HttpClient; `E2ETestsWebUIBase` signs in by default (`UITestOptions.SkipLogin` turns it off), `DarkModeRendering` and `MemoryLeakStressTests` too. New: `E2ETests_WebAuth` (3) and `E2ETests_WebUI_Login` (1).
- `SecurityGaps/`: no test inverted (no gap is fully closed). `SignalRBroadcastsToAllClientsTests` has a note that the gap is narrowed to signed-in users and stays until stage 6.
- Unit tests: `Identity/AccountServiceTests` (sign-in, lockout with a test clock, password change), `Identity/WebAuthorizationTests` (policies, claims, the CSRF filter, an architecture test of the `[AllowAnonymous]` list).
- Result after stage 3c: build 0 errors; `Huherko.FakeSmtp.Tests` without E2E 308 / 0 / 1 (275 + 33 new); E2E + MemoryLeak 57 / 0 / 1 (53 + 4 new); lint 3 errors / 34 warnings (unchanged); `SecurityGaps/` green. SmtpServer not re-run (unchanged). Smoke test on a process: anonymous 401 on the API/Swagger/hub negotiation, sign-in without a token 400, a wrong password 401, after sign-in 200, DELETE without the header 400 and with it 200, after sign-out 401. Logs: `/mnt/project-files/smtp4dev-etap3c/`.
- Note for deployments: after the update the Web UI and API require an account; without an administrator, `/setup` or `--bootstrap-admin` first. The Desktop app (WebView) will also show the sign-in page.

## Users and roles (stage 4)

Details and rationale: ADR-020. Files: `Server/Identity/UserAdministrationService.cs`, `Controllers/AdminUsersController.cs`, policies in `Server/Identity/AppAuthentication.cs` (`CanMarkMessagesRead`, `CanDeleteMessages`, `HasPermission`), attributes in `MessagesController`, `ServerController`, `SessionsController`, `ServerLogController`, the administrators' group in `Hubs/NotificationsHub.cs`, SPA: `ApiClient/AdminUsersController.ts`, `components/useradmin.vue`, `home.vue` (the Users tab, `#/users`), `messagelist.vue`, `messageview.vue`, `serverstatus.vue`, `settingsdialog.vue`.

- The `api/admin/users` API for the Administrator only: list, create (a temporary password, `MustChangePassword=true`), change of role/name/`IsEnabled`/`MustChangePassword`/permissions, password reset (forces a change, clears the lockout), unlock, delete. Passwords never in responses or logs.
- A change of role, state, permissions or password = a new `SecurityStamp` (the user's sessions expire from the next request).
- Protection: no self-demotion, self-disabling or self-deleting; the last active administrator cannot be demoted, disabled or deleted (409).
- User permissions (off by default): `markRead`/`markAllRead` only with `CanMarkMessagesRead`, deleting only with `CanDeleteMessages`; the administrator has everything. Without a scope for now (ACL in stage 5+).
- `AdminOnly`: `POST /api/server`, sessions, the server log, import, send/reply/relay.
- `GET /api/server` without passwords for everyone; for a User without SMTP/IMAP accounts, relay and scripts. Saving settings: an empty password = unchanged.
- SPA: the Users tab for the admin; a User does not see Sessions, Server Log, settings, Compose/Import/Relay/Reply; the delete and mark buttons follow the permissions.
- Tests: `Identity/UserAdministrationServiceTests` (17), `WebAuthorizationTests` +2 (permission policies, the `AdminOnly` map), `SecurityGaps/ServerApiHidesSecretsTests` (12), `SecurityGaps/SignalRAdministrativeEventsTests` (3); E2E `E2ETests_AdminUsers` (2: a full admin/User cycle with 403 for the User, CSRF) and `WebUI/E2ETests_WebUI_AdminUsers` (1: creating an account in the UI, a User without the admin tabs).
- Result after stage 4: build 0 errors; `Huherko.FakeSmtp.Tests` without E2E 339 / 0 / 1 (308 + 31 new) (with `FAKESMTP_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 60 / 0 / 1 (57 + 3 new); lint 3 errors / 34 warnings (unchanged); `SecurityGaps/` green. SmtpServer not re-run (unchanged). Logs: `/mnt/project-files/smtp4dev-etap4/`.
- Note for E2E: a password must not contain the login (policy), hence test passwords without account names.

## Message fields for the ACL (stage 5a)

Details and rationale: ADR-021. Files: `DbModel/{Message.Acl.cs,MessageRecipient.cs}` (`Message.cs` only `partial`), `Data/MessageAclModelConfiguration.cs`, migration `20261204070918_AddMessageAclFields`, `Server/Acl/{AclAddressNormalizer,MessageAclDataBuilder,MessageAclBackfillService}.cs`, hooks: `MessageConverter.ConvertAsync` (a new optional source parameter), the import in `MessagesController` (`Imported`), IMAP COPY/APPEND in `Server/Imap/SessionHandler.cs`, the backfill in `Startup.cs` after migrations. SMTP library: `LocalEndPoint` in `IConnectionChannel`/`ISession` (default interface members), `TcpClientConnectionChannel`, `AbstractSession`, `ServerOptions.OnCreateNewSession`.

- On every copy of a message (per mailbox): the sender from the envelope and from the From header with domains, `Message-ID`, the remote IP (text + 16 bytes for CIDR), HELO, the listener's local address and port, the SMTP AUTH login; the table `MessageRecipients` with RCPT TO (normalized address, domain, `IsDelivered` for this copy).
- `AclDataSource` says where the data came from (`Pending`/`Smtp`/`Backfilled`/`Imported`/`ImapAppend`), `AclDataGaps` explicitly marks the gaps. Messages from before the stage always lack `LocalEndpoint` and `AuthenticatedUser` after the backfill, and without a preserved session also the IP and HELO.
- Normalization: lower case, the domain in Unicode (Punycode decoded), NFC. **Stage 5c must use `AclAddressNormalizer` for rule values.**
- No rules, no enforcement and no changes in the API/UI.
- Tests: `Huherko.FakeSmtp.Tests/Acl/` (49: normalization, the converter, migration up and down on a database with old rows, a backfill with gaps, copies per mailbox, idempotence, the IP after a session is trimmed, a CIDR query in SQL, cascade), `smtpserver/Rnwood.SmtpServer.Tests/LocalEndPointTests.cs` (4).
- Result after stage 5a: build 0 errors; `Rnwood.SmtpServer.Tests` 235 / 6 / 1 (231 + 4 new, the same 6 environmental IPv6 ones); `Huherko.FakeSmtp.Tests` without E2E 388 / 0 / 1 (339 + 49 new, with `FAKESMTP_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 60 / 0 / 1 (unchanged); `SecurityGaps/` green; lint not run (no changes in ClientApp). Smoke test on a process: an SMTP send with an envelope different from the header and an IDN recipient saves all fields (`AclDataSource=Smtp`, no gaps, listener port 2526), and after manually reverting the row to `Pending` a restart fills it with the backfill with the gaps `LocalEndpoint`+`AuthenticatedUser`.
- Known limitation: old messages with an IDN domain with a hyphen in the ACE label have addresses corrupted by the upstream `PunyCodeReplacer` and the backfill will not repair them (ADR-021).
- Logs: `/mnt/project-files/smtp4dev-etap5a/`.

## ACL rules and message scope (stage 5c)

Details and rationale: ADR-022. Files: `DbModel/AccessRule.cs` (`AccessRuleGroup`, `AccessRule`, `AccessRuleType`, `AccessRuleGroupOperator`), `Data/AccessRuleModelConfiguration.cs`, `Data/AclDbFunctions.cs` (`BytesBetween` → a BLOB comparison in SQL), migration `20261204073046_AddAccessRules`, `Server/Acl/{AccessRuleValueNormalizer,AccessPrincipal,MessageAccessService}.cs`, hooks: one line in `FakeSmtpDbContext` (+2 `DbSet`s), registration of `IMessageAccessService` (scoped) in `Startup.cs`.

- Types: `RECIPIENT_EMAIL` (an envelope recipient delivered to this copy, `EXISTS` on `MessageRecipients`), `ENVELOPE_SENDER`, `HEADER_FROM`, `SENDER_DOMAIN` (envelope OR header), `SOURCE_IP`, `SOURCE_IP_SUBNET` (a range on `ClientAddressBytes`), `SMTP_LISTENER` (`port` or `address:port`). An exact match after normalization by `AclAddressNormalizer`, no wildcards.
- `IMessageAccessService`: `GetPrincipalAsync(userId)` → `AccessPrincipal` (Administrator / a User with a group tree / `None`), `GetScopePredicate`, `ApplyScope(IQueryable<Message>, principal)`. Administrator = everything; a User without rules, disabled or unknown = nothing; rules in the root group combined with OR; the model has nested groups and AND (UI v1 will show only OR).
- Data gaps: a flag in `AclDataGaps` turns off matching of rules of that type for that row; `Pending` rows are invisible to a User; an invalid rule value matches nothing.
- The predicate is translated to SQL entirely (a `ToQueryString` test + `Count`/`Skip`/`Take` on SQLite).
- **Stage boundary:** nothing calls `ApplyScope` yet; no API/UI to manage rules (the admin UI is stage 10; stage 6 tests may assume rules directly in the database). `GetAuthorizedMessageAsync` from ADR-005 arrives in stage 6.
- Tests: `Huherko.FakeSmtp.Tests/Acl/AccessRuleValueNormalizerTests.cs` (44) and `MessageAccessServiceTests.cs` (30): every rule type, OR, AND and nested groups, data gaps (import, backfill, flags), `Pending`, copies per mailbox, another user's rules, loading from the database, cascade on user deletion, the type stored as text, migration down and up.
- Result after stage 5c: build 0 errors; `Huherko.FakeSmtp.Tests` without E2E 462 / 0 / 1 (388 + 74 new, with `FAKESMTP_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 60 / 0 / 1 (unchanged); `SecurityGaps/` green (unchanged, no gap closed yet). SmtpServer and lint not run (no changes in those projects and in ClientApp).
- Logs: `/mnt/project-files/smtp4dev-etap5c/`.

## ACL in the Web API and SignalR (stage 6)

Details and rationale: ADR-023. Files: `Data/{IMessagesRepository,MessagesRepository}.cs` (the `*InScope` methods), `Server/Acl/MessageAccessService.cs` (`GetPrincipalAsync(ClaimsPrincipal)`, `GetAuthorizedMessageAsync`), `Controllers/{MessagesController,MailboxesController,SessionsController}.cs`, `Hubs/{NotificationsHub,NotificationsSender,ConnectedUsersRegistry}.cs`, hooks: `Startup.cs` (DI), `Server/FakeSmtpServer.cs` (receiving + retention), `Server/Imap/SessionHandler.cs` (notifications).

- Every read and change of a message in the Web/API goes through the scope of the principal from the cookie, loaded from the database on every request. Order: scope → mailbox/folder → search → sorting → paging; `RowCount` after the scope.
- All `{id}` endpoints (content, RAW, source, EML, plaintext, HTML, parts/attachments, `markRead`, `DELETE`): a message outside the scope = 404 identical to a nonexistent one. `markAllRead` and `DELETE /*` only within the scope. The stage 4 permissions are still required.
- `GET /api/mailboxes` and `GET /api/messages/folders` show a User only the mailboxes/folders with messages in scope.
- `ResponseCache` of content: `Client` instead of `Any` (no shared cache between users).
- SMTP sessions stay `AdminOnly`; a missing session = 404 instead of 500.
- SignalR: a hub with no public methods; `messageschanged`/`folderschanged` only to connected users with the message in scope (`Clients.Users`), recipients on deletion counted before the deletion. IMAP notifies by mailbox (a limitation until stage 8).
- Tests: `Acl/MessageAccessControllerTests.cs` (30: two users, every `{id}` endpoint for another person's vs nonexistent vs own, search, paging, mailboxes, folders, markRead/delete/markAll/deleteAll, a user without rules, disabled, anonymous, a rule change), `Acl/ControllersUseOnlyScopedAccessTests.cs` (an architecture test on the controller sources), `SecurityGaps/SignalRPerUserMessageEventsTests.cs` (7, an inverted gap test), `SignalRAdministrativeEventsTests` rewritten for `NotificationsSender`, E2E `E2ETests_MessageAcl` (a real process: rules in the database file, the API by ID/RAW/attachment, SignalR alice vs bob, an attempt to call a hub method). `E2ETestContext.DbPath` added for tests that assume rules in the database. The old controller tests get `TestAccess.Administrator`.
- Result after stage 6 (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; `Huherko.FakeSmtp.Tests` without E2E 510 / 0 / 1 (462 + 48 new); E2E + MemoryLeak 61 / 0 / 1 (60 + 1 new); `SecurityGaps/` green. SmtpServer and lint not run (no changes in those projects and in ClientApp). E2E test check: swapping the send to `Clients.All` gives a red test (bob gets alice's event).
- Logs: `/mnt/project-files/smtp4dev-etap6/`.

## Search and counters within the ACL scope (stage 7)

Details and rationale: ADR-024. Files: `Server/Search/{MessageSearchQuery,InvalidSearchQueryException}.cs`, `Controllers/MessagesController.cs` (`GetSummaries` + `[FromQuery] MessageSearchQuery`, a sort allow-list, paging validation, `GET counts`), `Data/{IMessagesRepository,MessagesRepository}.cs` (the filter in `GetMessageSummariesInScope`, `GetMessageCountsInScope`), `DbModel/Projections/MessageCountsProjection.cs`, `Server/Acl/MessageAccessService.cs` (`RulePredicate` public and shared with search), `DbModel/Message.Acl.cs` + `Server/Acl/MessageAclDataBuilder.cs` (`HeaderCc`), migration `20261204084428_AddMessageHeaderCc`, SPA: `ApiClient/{MessageSearchCriteria,MailboxCounts,MessagesController}.ts`, `components/messagelist.vue`, `css/site.css`.

- `GET /api/messages` accepts the Basic criteria (`from`, `to`, `subject`, `messageId`) and Advanced (`cc`, `receivedFrom`, `receivedTo`, `sourceIp` an address or CIDR, `listener` a port or address:port, `hasAttachments`, `mailFrom`, `rcptTo`), combined with AND, also with `searchTerms`. Order: scope → mailbox/folder → filters → sorting → paging, all in SQL.
- An invalid criterion, a `sortColumn` outside the allow-list, `page < 1`, `pageSize` outside 1-1000 → 400 with the field name. Stable sorting (a second key `Id`).
- `GET /api/messages/counts`: all and unread per mailbox and folder, only within the scope and only for mailboxes/folders visible in `GET /api/mailboxes` and `.../folders`.
- UI: a **Filters** button with a field panel, the number of active criteria, errors next to the fields; the unread count next to mailboxes and folders.
- `rcptTo` matches only recipients delivered to this copy; `mailFrom` skips an envelope marked as a data gap (import).
- Tests: `Acl/MessageSearchAclTests.cs` (49: every criterion for alice/bob/admin, a date range, AND with `searchTerms`, other mailboxes/folders, hidden recipients, data gaps, special characters, the whole filter in SQL, paging and sorting by 7 columns/directions, 400 validation, counters consistent with the visible mailboxes/folders, counters after marking a shared message, `HeaderCc` with IDN), `Acl/MessageHeaderCcMigrationTests.cs` (1: a backfill from `MimeMetadata`, down and up), E2E `E2ETests_MessageSearchAcl` (a real process, two users, criteria, counters, 400, 401) and `E2ETests_WebUI_SearchMessages.FiltersPanelSearchesBySubject`. `AclWorld.AddMessage(TestMessageSpec)` lets you set the envelope, Cc, Message-ID, IP, listener and date. The stage 5a migration tests now migrate to the latest migration (the EF model has columns from later stages). Check: counters computed without the scope give red tests.
- Result after stage 7 (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; `Huherko.FakeSmtp.Tests` without E2E 560 / 0 / 1 (510 + 50 new); E2E + MemoryLeak 63 / 0 / 1 (61 + 2 new); lint 3 errors / 34 warnings (unchanged); `SecurityGaps/` green. SmtpServer not run (no changes in the library).
- Logs: `/mnt/project-files/smtp4dev-etap9/` (earlier ones in `smtp4dev-etapN/`).

## IMAP with database accounts and the ACL (stage 8)

Details and rationale: ADR-025. Files: `Server/Imap/ImapAccess.cs` (`ImapIdentity`, `ImapView`, `ImapAccessResolver`, `ImapAuthenticator`), `Server/Imap/SessionHandler.cs` (all handlers through the session view), `Server/ImapServer.cs` (IPv4 fallback), `Server/Identity/AccountService.cs` (an overload with the channel name in the log), `Server/Settings/{ServerOptions,ServerOptionsSource}.cs` + `CommandLineParser.cs` + `appsettings.json` (`ImapAllowAnonymous`, `--imapallowanonymous`), `imapserver/New.LumiSoft.Net/IMAP/Server/IMAP_Session.cs` (APPEND after a refusal does not hang the session).

- `IMAP LOGIN` = an account from the database: the same hasher, login normalization and lockout as Web (a shared counter). An account that is disabled, has no password, or has a forced password change cannot sign in. Passwords from `ServerOptions.Users` and `AuthenticationRequired` do not apply to IMAP. Anonymous IMAP is off by default; `ImapAllowAnonymous=true` gives a read-only view of the mailbox, only to logins that are not accounts.
- The view is computed from the database on every command: disabling the account, a change of password/role/permissions (`SecurityStamp`) and a change of rules take effect from the next command.
- User: one virtual `INBOX` = the ACL scope from all mailboxes; LIST only `INBOX`, other folders as nonexistent; EXISTS/UNSEEN/STATUS/SEARCH/FETCH in SQL by the scope; FETCH checks every ID in the view. Administrator: the mailbox as in upstream (`DefaultMailbox` from `Users` for the login, or `Default`).
- `STORE \Seen` only with `CanMarkMessagesRead`, `\Deleted` only with `CanDeleteMessages` (`NO [NOPERM]`, without permissions SELECT = `READ-ONLY`, `PERMANENTFLAGS` only the allowed ones); APPEND/COPY/CREATE/DELETE/RENAME only the Administrator. `\Deleted` deletes immediately as in upstream.
- The UIDVALIDITY of the virtual INBOX depends on the user's rules (a rule change = the client clears its cache).
- SignalR notifications after IMAP: by ID (marking, deleting, COPY, APPEND); deleting a folder counts the recipients before the deletion. The stage 6 limitation is closed.
- IMAP starts without IPv6 in the system (IPv4 only, a warning in the log); `--disableipv6` is no longer needed for IMAP. A candidate for a separate upstream PR together with the APPEND fix in LumiSoft.
- The upstream IMAP E2E tests now sign in as the E2E administrator (`AuthenticateImapAsAdmin`, `ImapAdminLoginCommand` in `E2ETests`), because anonymous IMAP is off. The POP3 E2E tests since stage 9 also use the administrator account (`AuthenticatePop3AsAdmin`).
- Tests: `Acl/ImapAclTests.cs` (32 with a MailKit client and a raw IMAP session against an IMAP server in the test process: sign-in, lockout, a disabled account, a forced password change, configuration passwords rejected, two users, LIST/SELECT/SEARCH/STATUS/FETCH by the UID of another person's message, the `\Seen`/`\Deleted` permissions, implicit `\Seen`, modifying operations, the administrator, account and rule changes during a session, UIDVALIDITY, notifications, APPEND does not hang the session, anonymous after turning it on), `TestHelpers/ImapAclHarness.cs` (an in-process IMAP server + `RawImapSession`), `SecurityGaps/ImapFetchIgnoresMailboxTests` inverted (3, `SecurityGapFixed`), E2E `E2ETests_ImapAcl` (a real process: anonymous and a temporary password rejected, alice/bob with different rules and permissions, FETCH of another person's message, STORE/APPEND refused, deletion through IMAP sends `messageschanged` to bob). `AclWorld` writes messages with CRLF (the LumiSoft parser needs CRLF) and has `UpdateUser`/`SetPassword`. Check: FETCH from the whole database and a User view without a scope give 11 red tests.
- Result after stage 8 (Release): build 0 errors; `Huherko.FakeSmtp.Tests` without E2E 594 / 0 / 1 (560 + 34: 32 new in `Acl/ImapAclTests.cs`, the FETCH gap test 1 → 3); E2E + MemoryLeak (with `FAKESMTP_E2E_ARGS=--disableipv6`) 64 / 0 / 1 (63 + 1 new); without `--disableipv6` `MemoryLeak...QuickCI` and `E2ETests_ImapAcl` are green too (the former baseline red came from IMAP without IPv4). `SecurityGaps/` green. SmtpServer and lint not run (no changes in the SMTP library and in ClientApp). Smoke test on a process without `--disableipv6`: IMAP listens on `0.0.0.0` with a warning about no IPv6, `LOGIN user password` = NO, an administrator from the database signs in and sees `INBOX`/`Sent`, the password does not reach the log.
- Logs: `/mnt/project-files/smtp4dev-etap8/`.

## POP3 with database accounts and the ACL (stage 9)

Details and rationale: ADR-026. Files: `Server/MailAccess/MailAccess.cs` (the former `Server/Imap/ImapAccess.cs`, shared by IMAP and POP3, `Mail*` types, `MailProtocol`), `Server/Pop3/Pop3Access.cs` (`Pop3MaildropEntry`, `Pop3Command`, `Pop3Transaction`), `Server/Pop3/Pop3Security.cs`, `Server/Pop3/Pop3SessionContext.cs` (`Identity`, `Maildrop`, `MarkedForDeletion`), `Server/Pop3/CommandHandlers/*` (all through the view, a new `TopCommand`), `Server/Pop3/Pop3Server.cs` (no repository for the whole session, TOP registration), `Server/Settings/{ServerOptions,ServerOptionsSource}.cs` + `CommandLineParser.cs` + `appsettings.json` (`Pop3AllowAnonymous`, `Pop3DeleteEnabled`, `--pop3allowanonymous`, `--pop3deleteenabled`).

- `USER`/`PASS` = an account from the database (hasher, normalization, a lockout shared with Web and IMAP); an account that is disabled, has no password, or has a forced password change cannot sign in; passwords from `ServerOptions.Users` do not work. The error is always `-ERR [AUTH] Authentication failed`, USER does not reveal whether the account exists. Anonymous POP3 is off by default; `Pop3AllowAnonymous=true` = the upstream mailbox read-only, only for logins that are not accounts.
- User: the maildrop = the ACL scope from all mailboxes and folders (like the IMAP virtual INBOX). Administrator: the INBOX of the upstream mailbox (`DefaultMailbox` from `Users` or `Default`).
- The maildrop is fixed at PASS, numbers constant through the session (RFC 1939). The view is computed on every command: STAT/LIST/UIDL/RETR/TOP only within the view; a message that fell out of the scope or was deleted disappears, the others keep their numbers. An account that is disabled or has a changed `SecurityStamp` = `-ERR [AUTH]` and the session is closed at the next command.
- `DELE` is off by default (`Pop3DeleteEnabled=false`, `-ERR`, also for the Administrator). When on: the Administrator or a User with `CanDeleteMessages`, only within the view. DELE marks, RSET undoes, QUIT deletes (checks the setting, permission and view again); a dropped connection deletes nothing. A change from upstream: there DELE deleted immediately.
- SignalR notifications after deletion: `DeleteMessageInScope`, by ID, recipients counted before the deletion.
- Along the way: `TOP` (announced in CAPA but unsupported) works; `Pop3SecureConnectionRequired` finally works (without TLS USER/PASS are rejected, CAPA without USER); STLS only before sign-in and once; the diagnostic count of the whole database in STAT/LIST/RETR was removed.
- The upstream E2E `E2ETests_Pop3_RetrieveAnd_Delete` (3 TLS modes) signs in as the E2E administrator (`AuthenticatePop3AsAdmin`) and turns on `--pop3deleteenabled`. The handler unit tests (`Server/Pop3/CommandHandlersTests`) and the RETR integration test work on real services (`AclWorld`) and a database account.
- Tests: `Acl/Pop3AclTests.cs` (36 with MailKit and a raw POP3 session against an in-process POP3 server: sign-in, the same response for an unknown account, lockout, a disabled account, a forced password change, configuration passwords, USER/PASS outside the AUTHORIZATION state, commands before sign-in, CAPA, two users, no rules, the administrator, STAT/LIST/UIDL/RETR/TOP outside the scope, stable UIDL, TOP, DELE off, no permission, deletion at QUIT with notifications, RSET, a dropped connection, loss of permission or scope before QUIT, the administrator deletes, account/rule/message changes during a session, anonymous after turning it on, `Pop3SecureConnectionRequired`), `TestHelpers/Pop3AclHarness.cs` (an in-process POP3 server + `RawPop3Session`), `TestHelpers/AclServerServices.cs` (services shared with `ImapAclHarness`), `SecurityGaps/Pop3PassAcceptsAnyPasswordTests` inverted (4, `SecurityGapFixed`), E2E `E2ETests_Pop3Acl` (a real process: anonymous and a temporary password rejected, alice/bob with different rules, bob without the permission gets a DELE refusal, alice deletes a shared message at QUIT and bob gets `messageschanged`). Check: POP3 without narrowing (view = the whole database) gives 8 red tests.
- Result after stage 9 (Release): build 0 errors; `Huherko.FakeSmtp.Tests` without E2E 638 / 0 / 1 (594 + 44: 36 new in `Acl/Pop3AclTests.cs`, the POP3 gap test 3 → 4, POP3 handlers +7: DELE off, TOP, 5 TOP truncation cases); E2E + MemoryLeak (with `FAKESMTP_E2E_ARGS=--disableipv6`) 65 / 0 / 1 (64 + 1 new `E2ETests_Pop3Acl`, 3 upstream POP3 green on the administrator account). `SecurityGaps/` green. SmtpServer and lint not run (no changes in the SMTP library and in ClientApp).
- Logs: `/mnt/project-files/smtp4dev-etap9/`.

## API and UI for access rules (stage 10a)

Details and rationale: ADR-027. Files: `Server/Acl/AccessRuleAdministrationService.cs` (reading, replacing the tree, validation with the field name, the version, preview), `Controllers/AdminAccessRulesController.cs`, `Hubs/NotificationsSender.cs` (`OnUserScopeChanged`), `Server/Identity/UserAdministrationService.cs` (`AccessRuleCount`), `Startup.cs` (DI registration), `ClientApp/src/ApiClient/AccessRulesController.ts`, `ClientApp/src/components/useraccessrules.vue`, `useradmin.vue`.

- The API for the Administrator only: `GET/PUT api/admin/users/{id}/access-rules`, `GET/POST .../preview`, `GET api/admin/access-rule-types`. PUT replaces the whole tree; the body `{"rules":[...]}` (one OR group, model v1) or `{"groups":[...]}` (the full model with AND and nesting), optionally `expectedVersion` (409 on another person's change).
- Values normalized by `AccessRuleValueNormalizer` on save; errors `400 ValidationProblemDetails` with the field name (`rules[0].value`, `groups[0].operator`, ...), all at once, with no partial save. Limits 200 rules / 50 groups / 4 levels / 1000 characters.
- A change takes effect from the next Web request, IMAP command and POP3 command (nothing is cached), without a restart and without signing out; an open user SPA gets `mailboxeschanged` + `messageschanged("*")` and refreshes the lists.
- The "what the user sees" preview: the count, unread, mailboxes and the 10 newest messages, for saved rules or for unsaved ones from the form; the same `ApplyScope` as enforcement.
- UI: the Users tab has an "Access" column (a rule count / "No rules" / "All messages") and an "Access rules" button with an editor of one OR group, a preview and saving; a tree outside v1 is read-only. Screenshot: `/mnt/project-files/smtp4dev-etap10a/access-rules-dialog.png`.
- The stage 6-9 E2E tests set rules through the API (`E2EAuthHelper.SetRecipientRulesAsync`) instead of writing to the database file (`E2ETestContext.DbPath` stays, unused by those tests).
- Tests: `Acl/AccessRuleAdministrationTests.cs` (27), `Identity/WebAuthorizationTests` (the policy map + the new controller), E2E `E2ETests_AccessRules` (the API, 403 for a User, 400, 409, Web + an open IMAP session + POP3 right after the change, SignalR) and `WebUI/E2ETests_WebUI_AccessRules` (the administrator sets a rule in the UI, the user without a reload sees only their own).
- Result after stage 10a (Release): build 0 errors; `Huherko.FakeSmtp.Tests` with the filter `FullyQualifiedName!~E2E` (with `MemoryLeakStressTests`) 666 / 0 / 1 (+27 in `AccessRuleAdministrationTests`), E2E (`FullyQualifiedName~E2E`, `FAKESMTP_E2E_ARGS=--disableipv6`) 66 / 0 / 0 (+2 new; the stage 6-9 E2E green on the rules API). `npm run lint` 3 errors / 34 warnings (unchanged), `jest` does not start as in the baseline (`jest.config.js` as an ES module). SmtpServer not run (no changes in the library).
- Logs: `/mnt/project-files/smtp4dev-etap10a/`.

## Relay with the administrator's consent and secure defaults (stage 10b)

Details and rationale: ADR-028. Files: `Server/Settings/RelayOptions.cs`, `RelayOptionsSource.cs`, `Server/Relay/ExternalDeliveryDisabledException.cs`, `Server/RelayResult.cs`, `Server/FakeSmtpServer.cs` (the block in `TryRelayMessage` and `Send`, `serverchanged` after a `RelayOptions` change), `Startup.cs` (the `SmtpClient` factory), `Controllers/MessagesController.cs` (409), `Controllers/ServerController.cs` and `ApiModel/Server.cs` (`relayEnabled`, `relayExternalDeliveryAllowed`, `maxMessageSize`), `CommandLineParser.cs` (`--relayenabled`), `Service/HostingEnvironmentHelper.cs`, `appsettings.json`, ClientApp: `settingsdialog.vue`, `serverstatus.vue`, `messagelist.vue`, `messageview.vue`, `ApiClient/Server.ts`.

- `RelayOptions.Enabled` is `false` by default: without it nothing connects to the relay server, even with `SmtpServer`, `AutomaticEmails` and `AutomaticRelayExpression` set (the script is not even run). It covers auto-relay, Relay, Reply and Compose. A second layer in the `SmtpClient` factory.
- The Administrator with the flag off: `409 ProblemDetails` ("External relay and delivery are disabled", the hint "Settings > Message Relay"). A User: 403 on `send`/`reply`/`relay` and `POST /api/server` (unchanged since stage 4), does not see the relay configuration.
- Turning it on: a switch in Settings > Message Relay (with confirmation), `--relayenabled` or `RelayOptions__Enabled=true`. Works without a restart; the SPA gets `serverchanged`. The administrator bar shows `External relay: OFF/ON`; Compose/Relay/Reply are disabled with a hint.
- Defaults: `MaxMessageSize` 50 MB (`0` = no limit, a field in Settings > General), `Urls` `http://127.0.0.1:5000`. Changed in `appsettings.json` (a departure from ADR-015, described in ADR-028).
- A fixed upstream bug: `--baseappdatapath`/`--nousersettings` were ignored when saving settings from Web (the save went to `%APPDATA%/smtp4dev`, which the process did not read). With `--nousersettings` the settings are now locked; E2E tests that save settings use `E2ETestOptions.UserSettingsDir`.
- What remains: remote HTML/JavaScript (ADR-011: `sandbox` iframe, CSP, server-side sanitization, a sanitization switch for the Administrator only) is stage 10c; the TUI has no relay switch (keeps the current value); the audit in the DB in stage 14.
- Tests: `Relay/ExternalRelayTests.cs` (12: defaults in code and `appsettings.json`, CLI, blocking auto-relay and manual relay without a connection, "not configured", a positive check with a connection attempt, `Send`), `Relay/ExternalRelayApiTests.cs` (8: 409 on Relay/Send/Reply, 200 when allowed, the relay state in `GET /api/server`, a User without the relay configuration), `Hosting/HostingEnvironmentHelperTests.cs` (2), E2E `E2ETests_ExternalRelay` (a real process with a fake SMTP server `TestHelpers/FakeSmtpRelayServer`: auto-relay, Relay, Reply, Compose without a connection; 409; User 403; after the administrator turns it on in settings the same paths deliver 3 messages; after turning it off nothing again), `WebUI/E2ETests_WebUI_ExternalRelay` (the OFF marker, Compose disabled, an alert in the settings, an unsaved switch does not change the bar, a User without the marker/settings/Compose). Check: disabling the block in `TryRelayMessage` gives 6 red tests, E2E included.
- Result after stage 10b (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; `Huherko.FakeSmtp.Tests` with the filter `FullyQualifiedName!~E2E` 688 / 0 / 1 (666 + 22 new), E2E (`FullyQualifiedName~E2E`) 68 / 0 / 0 (66 + 2 new); after fixing the server object copy in the dialog, all `WebUI` 38 / 0 / 0 again. `npm run lint` 3 errors / 34 warnings (unchanged). SmtpServer not run (no changes in the library).
- Logs and a screenshot: `/mnt/project-files/smtp4dev-etap10b/` (`relay-settings.png`).

## Safe HTML rendering (stage 10c)

Details and rationale: ADR-029. Files: `Server/Html/MessageHtmlSanitizer.cs`, `Server/Html/ContentSecurityHeaders.cs`, `Controllers/MessagesController.cs` (`GetMessageHtml(id, sanitize)`, `GetPartContent`), `ApiModel/Message.cs` (`Content-Disposition`), `Startup.cs` (`nosniff` globally), ClientApp: `messageviewhtml.vue`, `messagepartpreview.vue`, `messagecompose.vue`, `messageclientanalysis.vue`, `messagehtmlvalidation.vue`, `ApiClient/MessagesController.ts` (`getMessageHtmlForDisplay`).

- The HTML preview: an `iframe` with `sandbox="allow-popups allow-popups-to-escape-sandbox"` (no scripts and no access to the application; popups only for clicked links), CSP injected into `srcdoc` as a `<meta>`, `<base target="_blank">` in the HTML instead of in `@load`.
- `GET /api/messages/{id}/html`: always sanitized on the server; `?sanitize=false` only the Administrator (others 403), `DisableMessageSanitisation` works only for the Administrator. Headers: CSP with `sandbox`, `nosniff`, `X-FakeSmtp-Html-Sanitized`, `X-FakeSmtp-Html-Modified`, `Cache-Control: private, no-cache`. `cid:` images embedded as `data:` (up to 5 MB per image, 20 MB per message), because a sandboxed frame does not send the `SameSite=Strict` cookie.
- The "Disable (DANGER!)" button only for the Administrator; after turning it off the sandbox and CSP without scripts/frames/forms still apply, remote images allowed.
- Parts: `nosniff` always; `download=true` = `attachment`; inline only raster images, SVG, PDF, `text/plain`, `text/html`; the rest and composite parts as `attachment`; CSP with `sandbox` except for PDF. Image preview in `iframe sandbox=""`, PDF without a sandbox (the PDF viewer requires it), `data-preview="pdf"`.
- HTML validation and client analysis get the original through `/source`; the quote in a reply is always sanitized.
- Tests: `Server/Html/MessageHtmlSanitizerTests` (60), `Controllers/MessageHtmlSecurityTests` (13), `SecurityGaps/HtmlIframeWithoutSandboxTests` inverted (4), E2E `WebUI/E2ETests_WebUI_SafeHtmlRendering` (2, a local HTTP server counts requests). `TestMessageSpec` has `HtmlBody` and `Attachments`; `AclWorld.MessagesControllerFor(user, serverOptions)`. A changed assertion in `Acl/MessageAccessControllerTests` (a `cid:` image as `data:` instead of the part address).
- Result after stage 10c (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; `Huherko.FakeSmtp.Tests` with the filter `FullyQualifiedName!~E2E` 763 / 0 / 1 (688 + 75 new); E2E (`FullyQualifiedName~E2E`) 70 / 0 / 0 (68 + 2 new). `npm run lint` 3 errors / 34 warnings (unchanged). SmtpServer not run (no changes in the library).
- Logs and a screenshot: `/mnt/project-files/smtp4dev-etap10c/` (`sanitized-html-user.png`).

## SMTP listeners (stage 11a)

Details and rationale: ADR-030. Files: `DbModel/Listener.cs`, `Data/ListenerModelConfiguration.cs`, migration `20261204151815_AddListeners`, `Server/Listeners/` (`ListenerModel.cs`, `ListenerAddress.cs`, `DefaultListeners.cs`, `LocalAddressProvider.cs`, `ListenerValidator.cs`, `ListenerStore.cs`, `ListenerManager.cs`), `Server/FakeSmtpServer.cs` (`IListenerHost`, an SMTP instance per listener), `Controllers/AdminListenersController.cs`, `Controllers/ServerController.cs` (a port conflict when saving settings), `Startup.cs` (DI).

- Stage 11 split: 11a = SMTP + model + validation + manager + API; 11b = IMAP/POP3 through the same manager + UI.
- The default listener (each protocol) comes from `ServerOptions` and has no row in the database (a departure from the ADR-010 seed, the reason in ADR-030): the CLI, environment variables, settings and `--smtpport=0` work like upstream. The database holds only the administrator's additional listeners.
- Transactional changes: validation → start the new instance → stop the old one → save; with the same port stop → start → rollback. A failed start = 409 `StartFailed` (+ `rolledBack`), the database unchanged; a save error rolls the change back in the process.
- `SMTP_LISTENER` still matches the message's `LocalPort`/`LocalAddress` (no `ListenerId`).
- API: `GET/POST /api/admin/listeners`, `GET/PUT/DELETE /api/admin/listeners/{id}`, `POST /api/admin/listeners/validate`; Administrator only; `expectedVersion` → 409.
- Tests: `Server/Listeners/` (`ListenerAddressTests`, `ListenerValidatorTests`, `ListenerManagerTests`, `SmtpListenerIntegrationTests`, `ServerSettingsListenerConflictTests`; 76 in all), E2E `E2ETests_Listeners` (1). `Server/Listeners/ListenerTestDoubles.cs`: `InMemoryListenerStore` (forcing a save error), `SocketListenerHost` (a real bind), `FakeLocalAddresses`, `ListenerTestPorts`.
- Result after stage 11a (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; `Huherko.FakeSmtp.Tests` with the filter `FullyQualifiedName!~E2E` 839 / 0 / 1 (763 + 76 new); E2E (`FullyQualifiedName~E2E`) 71 / 0 / 0 (70 + 1 new); `npm run lint` 3 errors / 34 warnings (unchanged, ClientApp unchanged). SmtpServer not run (no changes in the library).
- Logs: `/mnt/project-files/smtp4dev-etap11/`.

## IMAP/POP3 listeners and UI (stage 11b)

Details and rationale: ADR-031. Files: `Server/ImapServer.cs` and `Server/Pop3/Pop3Server.cs` (`IListenerHost`, an instance per listener), `Server/Listeners/ListenerValidator.cs` (IMAP/POP3 allowed), `Controllers/AdminListenersController.cs`, ClientApp: `components/listeneradmin.vue`, `ApiClient/ListenersController.ts`, `components/home/home.vue` (the Listeners tab), `router.ts` (`/listeners`), `components/useraccessrules.vue` (listener choice for `SMTP_LISTENER`).

- Additional IMAP and POP3 listeners through the same API and the same transaction with a rollback as SMTP. TLS per listener, also for IMAP (STARTTLS or implicit TLS on an additional port; the default IMAP without TLS as upstream) and POP3.
- `GET /api/admin/listeners` shows the default SMTP/IMAP/POP3 (read-only) and the additional ones with their state, listening endpoints and last error.
- The "Listeners" tab (Administrator only): a list, adding/editing/deleting, "Check" (validation + a trial bind), errors next to fields, a rollback message.
- Tests: `Server/Listeners/ImapPop3ListenerIntegrationTests` (6), E2E `E2ETests_Listeners` (+1: IMAP STARTTLS and POP3 TLS on additional ports), `WebUI/E2ETests_WebUI_Listeners` (1). The IMAP/POP3 harnesses have `Listeners`.
- Result after stage 11b (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; `Huherko.FakeSmtp.Tests` with the filter `FullyQualifiedName!~E2E` 845 / 0 / 1 (839 + 6 new); E2E (`FullyQualifiedName~E2E`) 73 / 0 / 0 (71 + 2 new); `npm run lint` 3 errors / 34 warnings (unchanged). SmtpServer and LumiSoft unchanged.
- Logs and screenshots: `/mnt/project-files/smtp4dev-etap11b/` (`listeners-list.png`, `listeners-rollback.png`).

## Windows deployment (stage 12)

Details and rationale: ADR-032. Files: `Server/Deployment/DeploymentInfo.cs`, `Program.cs` (`RunDeploymentInfoAsync`, logs on stderr), `CommandLineParser.cs` (`--deployment-info`), `deploy/windows/` (`FakeSmtpDeployment.psm1`, `install-service.ps1`, `update-firewall-rules.ps1`, `verify-installation.ps1`, `uninstall-service.ps1`, `README.md`, `PSScriptAnalyzerSettings.psd1`, `tests/`), `.github/workflows/fork-windows-package.yml`.

- `Huherko.FakeSmtp --deployment-info --baseappdatapath=<dir>`: JSON (default listeners + from the database, panel URLs, bootstrap state, relay) for the scripts; no secrets.
- The installer: the program to `Program Files\HuherkoFakeSMTP` (ACL without write for Users), the service `HuherkoFakeSMTP` on the virtual account `NT SERVICE\HuherkoFakeSMTP` (LocalSystem rejected), data in `ProgramData\HuherkoFakeSMTP` with an ACL without inheritance, ports only when explicitly given into the user's `appsettings.json`, the first administrator from `Read-Host -AsSecureString`/`-AdminCredential` through the stdin of `--bootstrap-admin`, the firewall (group `HuherkoFakeSMTP`, TCP, `-Program`, `LocalSubnet` by default, Any rejected), start and verification. Running it again = an update.
- After changing listeners in the panel: `update-firewall-rules.ps1` (the service does not change the firewall itself); `verify-installation.ps1` reports a discrepancy.
- PowerShell 7+ only (owner's decision 2026-12-04, Windows PowerShell 5.1 unsupported).
- CI (decision no. 5): analysis + Pester in pwsh, `dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true` (later framework-dependent, ADR-046), integration tests with the exe, zip + SHA256, a service installation smoke test on `windows-latest` (SMTP → the administrator's IMAP, restart, uninstall). **The workflow had not been run** at that time (the fork had no remote on GitHub); it was run later, see stage 12b.
- Verified in a Linux container: the .NET build and tests; a cross-publish win-x64 (`Huherko.FakeSmtp.exe` PE32+ 65 MB + `wwwroot`); PSScriptAnalyzer 1.24 with the PowerShell 7 on Windows compatibility profile (0 findings); Pester 5.9.1 in pwsh 7.7: 85 tests = 70 logic + 8 integration with the real program (bootstrap through stdin, no password in files, `--deployment-info`, SMTP 220, API 401) + 7 of the `install-service.ps1`/`update-firewall-rules.ps1` flow in pwsh with the real program (fakes only for the SCM/ACL/firewall). **Not verified** (needs Windows) at that time: the SCM (`New-Service`, `Win32_Service.Change`, `sc.exe`), NTFS ACLs, `New-NetFirewallRule`, `Get-NetTCPConnection`, `verify-installation.ps1`, `uninstall-service.ps1`. This is covered by the `smoke` job in CI or a manual installation per `deploy/windows/README.md`.
- Result after stage 12 (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; `Huherko.FakeSmtp.Tests` with the filter `FullyQualifiedName!~E2E` 864 / 0 / 1 (845 + 19 new); E2E (`FullyQualifiedName~E2E`) 73 / 0 / 0 (unchanged); Pester 85 / 0; PSScriptAnalyzer 0 findings. ClientApp unchanged (lint not run).
- Logs: `/mnt/project-files/smtp4dev-etap12/`.

## Audit, retention, diagnostics (stage 14)

Stage 13 (Store certificates) was skipped by the owner's decision 2026-12-04. Details: ADR-033 (audit) and ADR-034 (retention, diagnostics).

- The `AuditEvents` table (migration `AddAuditLog`), append-only through SQLite triggers; DELETE only through audit retention with the `AuditPurgeGate` gate. It protects against application code, not against access to the database file; no hash chain.
- Audited: sign-ins (Web/IMAP/POP3, with the IP), lockouts, sign-out, passwords (no values), bootstrap, users, ACL rules, listeners, settings (values only from an allow-list, secrets as "changed"), relay, message deletions (Web, IMAP, POP3 DELE), retention, audit export.
- Read access only for the Administrator: `api/admin/audit` (filters, details, CSV), the Audit tab. Diagnostics: `api/admin/diagnostics` (+ `integrity-check`, `retention/run`), the Diagnostics tab.
- Retention in the settings (a departure from ADR-014/015): `MessageRetentionDays`, `MessageRetentionMaxStorageMb`, `MessageRetentionOverflowAction`, `AuditRetentionDays` (365), `RetentionCheckIntervalMinutes`; `NumberOfMessagesToKeep` is 0 = no limit by default.
- Note for E2E: saving settings through `api/server` restarts the servers, and the settings reload is asynchronous; a test sends mail before saving and waits for the new values.
- Result (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; `FullyQualifiedName!~E2E` 919 / 0 / 1 (866 + 53 new); E2E 75 / 0 / 0 (73 + 2); ClientApp lint 3 errors / 34 warnings (like the upstream baseline).
- Logs and screenshots: `/mnt/project-files/smtp4dev-etap14/`.

## Full regression and documentation (stage 15)

Details: ADR-035. Files: `Huherko.FakeSmtp.Tests/Acl/CrossChannelAclMatrixTests.cs`, `Huherko.FakeSmtp.Tests/SecurityGaps/EnvelopeRecipientsVisibleToUserTests.cs`, `Huherko.FakeSmtp.Tests/TestHelpers/Pop3AclHarness.cs` (the `sharedWorld` parameter), `docs/` (originally 9 Polish documents in `docs/pl/`, now translated into English: README, installation, configuration-overview, roles-and-acl, listeners, relay, audit, windows-deployment, limitations, security-report). Application code unchanged.

- Regression (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; SmtpServer 235 / 6 / 1 (6 environmental IPv6 ones like the baseline); `FullyQualifiedName!~E2E` 941 / 0 / 1 (919 + 22 new); E2E 75 / 0 / 0; Pester 85 / 0; PSScriptAnalyzer 0 findings; lint 3 / 34 (the upstream baseline). LumiSoft and Desktop not run (like the baseline).
- Container environment: pwsh from `packages.microsoft.com` (apt), Pester 5.9.1 as a nupkg from `api.nuget.org/v3-flatcontainer` unpacked and imported from `tools/Pester.psd1` (PSGallery and `globalcdn.nuget.org` blocked), PSScriptAnalyzer from a GitHub releases nupkg as a local PSResource repository.
- The cross-cutting test: one world, every rule type; Web/IMAP/POP3/SignalR give the same scope; IDOR on 8 endpoints for every pair; a `SENDER_DOMAIN` mutation detected.
- Logs: `/mnt/project-files/smtp4dev-etap15/`.

## Open security items after stage 15

The owner's decision 2026-12-04: first O1-O8 from `docs/security-report.md`, then stage 16. Order: O1+O4, O8, O7, O3, O5, O2, O6 (documentation). Each sub-stage = a separate local commit, an ADR, tests; logs in `/mnt/project-files/smtp4dev-etap15b/`.

### O1 + O4: hiding BCC and vulnerable dependencies (ADR-037)

- `AppUser.CanViewAllRecipients` (off by default, audited, invalidates sessions), `Message.HeaderRecipients` (`,a,b,` from To/Cc), migration `AddRecipientVisibility`, `HeaderRecipientsBackfill` at startup, `AccessPrincipal.CanViewAllRecipients`/`OwnRecipientAddresses`, `Server/Acl/RecipientVisibility.cs`, the filter in `MessagesController` (list, `/new`, view, search, sorting), a checkbox in `useradmin.vue`.
- MailKit/MimeKit 4.18.2, AngleSharp 1.11.0 (directly), Pkcs 10.0.13 transitively; no vulnerable packages.
- Result (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 errors; SmtpServer 235 / 6 / 1 (like the baseline); `FullyQualifiedName!~E2E` 953 / 0 / 1 (941 + 12 new); E2E 75 / 0 / 0; lint 3 / 34 (baseline).

### O8: sign-out invalidates the session (ADR-038)

- `DbModel/WebSession`, migration `AddWebSessions`, `Server/Identity/WebSessionService.cs`, the claim `fakesmtp:sid`, validation in `AppCookieEvents`, `Login`/`Logout` in `AccountController`. An old cookie without `sid` = signing in again after the update.
- Result (Release): `FullyQualifiedName!~E2E` 957 / 0 / 1 (953 + 4); E2E 75 / 0 / 0 (the sign-out test extended with a cookie copy and a second session).

### O7: recovering administrator access (ADR-039)

- `--reset-admin-password --admin-user <login>` (password from stdin), `Server/Identity/AdminRecoveryService.cs`, `AdminRecoveryCli.cs`, `Program.RunAdminCliAsync` (shared with bootstrap), the audit `user.admin_recovered`.
- Result (Release): `FullyQualifiedName!~E2E` 965 / 0 / 1 (957 + 8); E2E 75 / 0 / 0; a CLI smoke test on the built program.

### O3: SMTP AUTH with database accounts (ADR-040)

- `Server/SmtpAuth/SmtpPasswordAuthenticator.cs` (the database account decides alone; `Users` only for logins outside the database, a warning in diagnostics), a fix of a double validation in `smtpserver/Rnwood.SmtpServer/ServerOptions.cs`.
- Result (Release): SmtpServer 237 / 6 / 1 (+2); `FullyQualifiedName!~E2E` 973 / 0 / 1 (965 + 8); E2E 74 / 1 / 0, the only error is a UI timeout of `E2ETests_WebUI_SearchMessages.SearchResetsPagination`, green on a repeat (unrelated to the change).

### O5: a warning about IMAP/POP3 without TLS (ADR-041)

- `Server/Listeners/PlaintextMailListenerCheck.cs`, a warning in `DiagnosticsService` (listener state) and in the startup log of `ImapServer`/`Pop3Server`. Default settings unchanged.
- Tests: `Server/Listeners/PlaintextMailListenerCheckTests` (13).
- Result (Release): `FullyQualifiedName!~E2E` 986 / 0 / 1 (973 + 13); E2E 75 / 0 / 0.

### O2: API tokens (ADR-042)

- `Server/Identity/ApiTokenService.cs` (format, SHA-256, validity, limit, audit), `ApiTokenAuthenticationHandler.cs`, the default scheme `fakesmtp` (a policy scheme: Bearer → token, otherwise cookie), the policies `InteractiveUser`/`InteractiveAdmin`, `Controllers/ApiTokensController.cs` (`api/account/tokens`, `api/admin/users/{id}/tokens`), the audit channel `API`, UI `apitokens.vue` (the menu and Users).
- `AdminUsersController` and `AdminAccessRulesController` only from a browser session (`InteractiveAdmin`).
- Result (Release): `FullyQualifiedName!~E2E` 1000 / 0 / 1 (986 + 14); E2E 77 / 0 / 0 (+2); lint 3 / 34.

### O6: verification on Windows, documentation only (ADR-043)

- `docs/windows-manual-test.md` (the manual test checklist), references in `windows-deployment.md`, `README.md` and the report. No changes in code and scripts. O6 stays open until stage 12b is merged and `smoke` is green, or the checklist is run manually (later closed in CI).

## Windows service installation fix (stage 12b)

Details: ADR-036. The first CI run on a real Windows (run 47401590902) failed in `smoke`: `Win32_Service.Change = 22` when setting the account `NT SERVICE\HuherkoFakeSMTP` (WMI passes an empty password instead of NULL, which the SCM requires for virtual accounts and gMSAs).

- Changes only in `deploy/windows/` (the module, `install-service.ps1`, `uninstall-service.ps1`, `verify-installation.ps1`, tests) and in the diagnostic step of the workflow: a virtual account/gMSA through `sc.exe config obj=` without a password, an account check after the change, registration of the event log source `smtp4dev` (later renamed), waiting for the process to end on stop/uninstall and for the SCM entry to be removed, `verify-installation.ps1` waits for the ports to open after the start (`-StartupTimeoutSeconds`, 60 by default).
- Verified in a container: Pester 99 / 0 (85 + 14: an SCM fake consistent with the documentation and the CI log), PSScriptAnalyzer 0 findings, a replay of the smoke test's application steps with the real program (bootstrap stdin, SMTP → the administrator's IMAP EXISTS=1, 3 firewall rules, API 401). **Not verified without Windows:** the SCM, `sc.exe`, NTFS ACLs, the firewall, the event log; this will be confirmed by running the workflow again on GitHub.
- 2026-12-05: CIM through helper functions (tests work on Windows too); the owner's decision: IMAP and POP3 off by default in the installer (`-EnableImap`/`-EnablePop3`). Pester 107 / 0, PSScriptAnalyzer 0 findings.
- 2026-12-05 (the run on 84aac549): the service, account and bootstrap passed on Windows; the firewall synchronization failed, because an empty rule list from a function turned into `$null` (`-Existing` is mandatory). A fix `@(...)` + Pester tests (110). Along the way file ACLs in the data directory are set only in the DACL section (database files created by the service are owned by `NT SERVICE\HuherkoFakeSMTP`, and `Set-Acl` also writes the owner).
- **2026-12-05: the `smoke` job on a real Windows Server 2025 is green** (run 47498374961, commit 98bd2d1): the default installation (SMTP only), an update with `-EnableImap`, SMTP → the administrator's IMAP, restart, `update-firewall-rules.ps1`, uninstall with `-RemoveData`. The `Get-FakeSmtpSid` test (the `sc.exe showsid` fallback) is no longer skipped on Windows: the LSA translation was extracted into `ConvertTo-FakeSmtpSidFromAccountName`, which the test replaces.
- Logs: `/mnt/project-files/smtp4dev-etap12b/`.

## Stage 16: Huherko FakeSMTP branding (ADR-044)

- The owner's decision 2026-12-05: the name "Huherko FakeSMTP", a new SVG logo, colours unchanged.
- `ClientApp/src/branding.ts`, `Server/ProductBranding.cs`, `ClientApp/public/logo.svg`, `logo-dark.svg`, `favicon.svg` (the smtp4dev PNG logo removed), `components/aboutdialog.vue` (an About window with the full `LICENSE.md`), an attribution footer on the sign-in page, a note on `/setup`, `LICENSE.md` in the build/publish output, the package `huherko-fakesmtp-win-x64-<version>.zip`, a `LICENSE.md` check in `smoke`.
- Technical names (service, Event Log, data directory, cookie, exe, namespace) unchanged at that time.
- Result (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): `FullyQualifiedName!~E2E` 1006 / 0 / 1; E2E 79 / 0 / 0 (77 + 2 new); lint 3 / 34 (baseline). Logs and screenshots: `/mnt/project-files/smtp4dev-etap16/`.

## Renaming technical names to Huherko FakeSMTP (ADR-045)

- The owner's command 2026-12-05: remove smtp4dev from file, service, directory and code names, keep only what the license requires; the README describes our version.
- Projects and namespaces `Huherko.FakeSmtp*`, the solution `HuherkoFakeSmtp.sln`, the service and directories `HuherkoFakeSMTP`, the module `FakeSmtpDeployment.psm1`, the variables `FAKESMTP_*`, the cookie/claims/tokens `fakesmtp`. Upstream infrastructure removed (Azure Pipelines, CLA, WinGet, FUNDING, the OAuth2 example, English documents about upstream distribution). README and CONTRIBUTING were in Polish at that time (since 2026-12-06 all documentation is English).
- Results and logs: `/mnt/project-files/smtp4dev-etap17/`.

## .NET 11 and the MSI installer (ADR-046)

- The owner's decisions 2026-12-05: a move to framework-dependent .NET 11; the MSI installs no components, it only checks them and blocks the wizard; the administrator password is typed by the administrator (a masked field / `ADMIN_PASSWORD`).
- `deploy/windows/msi/`: `Package.wxs`, `Ui.wxs`, DTF actions `CustomActions/` (+ `CustomActions.Tests`, xUnit), `build-msi.ps1`, the Windows test `tests/Invoke-MsiSmokeTest.ps1`. CI: the jobs `msi` and `msi-test`, the MSI + `.sha256` in the release.
- Scripts: exit codes 10/11/12, `-AdminPasswordFromStdin`, parameters from the previous installation. Documentation: `docs/msi-installer.md`.

## TLS certificate in the administrator panel (ADR-047)

- The owner's command 2026-12-06: an easy change of the PFX file from the administration panel.
- `Server/Tls/` (`ManagedTlsCertificateService`, models), `Controllers/AdminTlsCertificateController.cs`, `ServerOptions:TlsManagedCertificate` (precedence in `CertificateHelper`), the `tlscertificate.vue` tab, the audit `settings.tls_certificate.*`; the installer clears the setting on a new PFX (`Get-FakeSmtpTlsSetting`); a CI smoke test: upload through the API, STARTTLS with the new certificate, replacement by the installer.
- Tests: `Server/Tls/*Tests.cs` (38), `E2E/E2ETests_TlsCertificate.cs` (2), `E2E/WebUI/E2ETests_WebUI_TlsCertificate.cs` (1), Pester 163. Documentation `docs/tls-certificate.md`. Logs and screenshots: `/mnt/project-files/tls-certyfikat-panel/`.

## Administrator relay rules (ADR-048)

- The owner's command 2026-12-06: after turning relay on, the administrator defines forwarding rules in the panel; without rules nothing leaves; conditions: the sender's and recipient's address/domain, the IP and name of the sending server, an intermediate server; clarification: the target address (a server, IP or DNS) is also set by the administrator.
- `DbModel/RelayRule.cs` (`RelayRules`, `RelayRuleConditions`, migration `AddRelayRules`), `Server/Relay/` (`RelayRuleValueNormalizer`, `RelayMessageFacts` with a `Received` parser, `RelayRuleEngine`, `EfRelayRuleProvider`, `RelayRuleAdministrationService`), `Controllers/AdminRelayRulesController.cs` (`api/admin/relay-rules`, `InteractiveAdmin`), `FakeSmtpServer.TryRelayMessage`/`Send` through rules and the rule's server, the `relayrules.vue` tab (`#/relay-rules`), the audit `settings.relay.rules_replaced`. `AutomaticEmails`/`AutomaticRelayExpression` ignored (a warning at startup), removed from the settings in the UI.
- Tests: `Relay/RelayRuleEngineTests.cs`, `Relay/RelayRuleAdministrationServiceTests.cs`, an extended `Relay/ExternalRelayTests.cs`, `E2E/E2ETests_RelayRules.cs`, `E2E/E2ETests_ExternalRelay.cs` (without rules nothing leaves), `E2E/WebUI/E2ETests_WebUI_RelayRules.cs`. Documentation `docs/relay.md`. Logs and screenshots: `/mnt/project-files/relay-reguly/`.

## Features taken from upstream smtp4dev (ADR-049)

- The owner's command 2026-12-06 ("let's introduce it") for the upstream review report: five items in the order Reply-To (issue #2158), multi-select with bulk delete and relay (PR #2114), turning off colour inversion in dark mode (#2156), custom headers and raw EML in the API (PR #2103), import into a folder (PR #2104). Own code.
- `ClientApp/src/components/utils/replyAddressing.ts`, `messagelist.vue` (a selection column, `Delete (N)`, `Relay (N)...`, import into the current folder), `messageview.vue` + `main.ts` + `site.css` (the colour switch), `ApiModel/BulkMessageOperations.cs`, `MessagesController` (`bulk/delete`, `bulk/relay`, `send/raw`, `header=`, `folderName`), `Server/Sending/OutgoingHeaderPolicy.cs`, `FakeSmtpServer.SendRaw`/`PlanManualSend`, `ClientOptions.InvertPreviewInDarkMode`, the audit `message.imported`.
- Tests: `Sending/RawSendAndCustomHeadersTests.cs`, `Controllers/BulkMessageOperationsTests.cs`, `Controllers/ImportToFolderTests.cs`, E2E `E2ETests_SendImportBulk.cs`, `WebUI/E2ETests_WebUI_UpstreamPorts.cs`. Documentation `docs/api-send-import-bulk.md`. Logs and screenshots: `/mnt/project-files/upstream-funkcje/`.

## Documentation language (owner's decision 2026-12-06)

- All documentation, the README and CONTRIBUTING are in English only; the former Polish `docs/pl/` was translated into `docs/` with English file names (`installation.md`, `configuration-overview.md`, `roles-and-acl.md`, `listeners.md`, `tls-certificate.md`, `relay.md`, `api-send-import-bulk.md`, `audit.md`, `windows-deployment.md`, `msi-installer.md`, `windows-manual-test.md`, `limitations.md`, `security-report.md`). The documents in `docs/customization/` (ADRs, this file) were translated too. Communication with the owner stays in Polish.
- User-visible texts in the program, installer and scripts (the wizard, script messages such as `BŁĄD (10)`, log lines `Wymagania:`/`Konfiguracja:`) are still partly Polish; translating them is a separate task.

## MSI wizard: error 2856 on "Check again" (2026-12-07)

- The owner's report on fork-v1.0.1 (Windows 10): "Sprawdź ponownie" on the "Wymagane komponenty" page showed Windows Installer error 2856 ("Creating a second copy of the dialog"), because the button did `NewDialog` to the dialog already on screen.
- `Ui.wxs` now builds two identical copies of the page with `<?foreach?>` (`PrereqDlg`, `PrereqDlg2`); "Check again" runs the check and switches to the other copy, so the new results are shown.
- Tests: Pester `Kreator MSI: przycisk nie otwiera ponownie dialogu...` (static check of `Ui.wxs` with the preprocessor loop expanded) and a check in `build-msi.ps1` that reads the `ControlEvent` table of the built MSI and fails when any dialog opens itself.

## Next task (exactly one)

**Final regression and release** (the owner's decision): all stages 0-16 done (13 skipped). To settle with the owner: pushing the English-documentation change, and optionally translating the remaining Polish texts in the installer UI and scripts; a manual test on Windows per `docs/windows-manual-test.md`.
